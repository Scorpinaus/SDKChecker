using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Text;
using SDKChecker.Core;
using SDKChecker.Infrastructure;
using SDKChecker.Infrastructure.DotNet;
using SDKChecker.Infrastructure.Maven;
using SDKChecker.Infrastructure.Storage;
using Xunit;

namespace SDKChecker.Tests;

public sealed class MavenTests : IDisposable
{
    private const string Current = "3.9.6";
    private const string CacheHome = @"profile\.m2\wrapper\dists\apache-maven-3.9.6\sample\apache-maven-3.9.6";
    private const string Wrapper = "distributionUrl=https://repo.maven.apache.org/maven2/org/apache/maven/apache-maven/3.9.6/apache-maven-3.9.6-bin.zip";
    private const string ToolchainPlugin = """
        <plugin><artifactId>maven-toolchains-plugin</artifactId><executions><execution><goals><goal>toolchain</goal></goals></execution></executions>
        <configuration><toolchains><jdk><version>17</version><vendor>temurin</vendor></jdk></toolchains></configuration></plugin>
        """;
    // Binary links recorded from the Apache download page, followed by synthetic rejects.
    private const string Recorded = """
        <a href="https://dlcdn.apache.org/maven/maven-3/3.10.3/binaries/apache-maven-3.10.3-bin.zip">Binary zip archive</a>
        <a href="https://dlcdn.apache.org/maven/maven-3/3.9.16/binaries/apache-maven-3.9.16-bin.zip">Binary zip archive</a>
        <a href="https://dlcdn.apache.org/maven/maven-4/4.0.0-rc-7/binaries/apache-maven-4.0.0-rc-7-bin.zip">Preview</a>
        <a href="https://dlcdn.apache.org/maven/maven-3/3.99.0/binaries/apache-maven-3.99.0-src.zip">Source</a>
        <a href="https://dlcdn.apache.org/maven/maven-3/3.98.0/binaries/apache-maven-3.97.0-bin.zip">Mismatched</a>
        <a href="https://example.invalid/maven/maven-3/3.96.0/binaries/apache-maven-3.96.0-bin.zip">Other host</a>
        <a href="https://dlcdn.apache.org/maven/maven-3/3.95.0/binaries/apache-maven-3.95.0-bin.zip.sha512">Checksum</a>
        """;
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("SDKChecker-maven-");
    private readonly Progress<string> progress = new();
    private string At(string relative) => Path.Combine(root.FullName, relative);
    public void Dispose() => root.Delete(true);

    private string Write(string relative, string content)
    {
        var path = At(relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }

    private string Home(string relative, string version = Current, string? metadataVersion = null)
    {
        Write(Path.Combine(relative, "bin", "mvn.cmd"), "@exit /b 109");
        var lib = Directory.CreateDirectory(Path.Combine(At(relative), "lib")).FullName;
        using var stream = File.Create(Path.Combine(lib, $"maven-core-{version}.jar"));
        using var archive = new ZipArchive(stream, ZipArchiveMode.Create);
        using var properties = new StreamWriter(archive.CreateEntry("META-INF/maven/org.apache.maven/maven-core/pom.properties").Open());
        properties.Write($"groupId=org.apache.maven\nartifactId=maven-core\nversion={metadataVersion ?? version}\n");
        return At(relative);
    }

    private MavenDetector Detector(string? path = null, string? configured = null, string? legacy = null) =>
        new(k => k switch { "PATH" => path, "MAVEN_HOME" => configured, "M2_HOME" => legacy, _ => null }, At("profile"));

    private static string Enforcer(string rule) => $"""
        <plugin><artifactId>maven-enforcer-plugin</artifactId><executions><execution><goals><goal>enforce</goal></goals>
        <configuration><rules><requireMavenVersion><version>{rule}</version></requireMavenVersion></rules></configuration>
        </execution></executions></plugin>
        """;

    private static InstallationObservation Jdk(string home, string version, string source) =>
        new(new("windows", "java", home), version, home, source) { Java = new(true, "Eclipse Temurin", "hotspot") };

    private ProjectDiscovery Discovery() => new(() => throw new InvalidOperationException("Fixed drives requested"), d => d.EnumerateFileSystemInfos());

    [Fact]
    public async Task InventoryRetainsPathsAndEnvironmentsAndIgnoresProcessTranscripts()
    {
        var ordinary = Home("ordinary");
        var equal = Home("equal");
        var cache = Home(CacheHome);
        var currentWrapperLayout = Home(@"profile\.m2\wrapper\dists\apache-maven-3.9.8\1611db9ae374fd54369e292f7145c1b7", "3.9.8");
        var preview = Home("preview", "4.0.0-rc-7");
        var corrupt = Home("conflicting", "3.8.9", "9.9.9");
        var malformed = Home("malformed", "3.x.1");
        var shadow = Write(@"shadow\mvn.cmd", "@exit /b 1");
        var alias = At("alias");
        CreateJunction(alias, ordinary);
        try
        {
            var path = $"{alias}\\bin;{ordinary}\\bin;{equal}\\bin;{preview}\\bin;{corrupt}\\bin;{malformed}\\bin";
            Write(@"ordinary\bin\stdout.txt", "Apache Maven 3.9.6\nJava version: 21\nMaven home: C:\\secret\\home");
            Write(@"shadow\stdout.txt", "Apache Maven 99.9.9\nJava version: 33\nExit code: 1");
            Write(@"shadow\timeout.txt", "Timed out after partial output: Apache Maven 77.7.7");
            Write(@"shadow\malformed.txt", "Maven 91 version unknown");
            var detector = Detector(path, ordinary, equal);
            var spy = new RejectingProcess();
            var entry = DotNetDiscovery.CreateRegistry(() => [], spy, p => p, maven: detector).Find("MVN")!;
            Assert.Equal(MavenVersion.TechnologyId, entry.Id);
            Assert.Contains("pom.xml", entry.ProjectMarkers);
            var scan = new DesktopScan(new([entry]), Discovery(), new SqliteScanStore(At("inventory.db")));
            var snapshot = await scan.RefreshAsync(ScanSettings.InventoryOnly, progress, default);
            Assert.Equal(0, spy.Calls);
            var observations = snapshot.Observations;
            Assert.Equal(5, Inventory.FromObservations(observations).Count);
            Assert.Equal(3, Inventory.FromObservations(observations).Count(i => i.Evidence[0].Version == Current));
            var first = Assert.Single(observations, o => o.Source == MavenVersion.FirstPath);
            Assert.Equal(ordinary, first.Id.CanonicalLocation);
            Assert.Equal(Path.Combine(alias, "bin", "mvn.cmd"), first.ObservedLocation);
            Assert.Contains(observations, o => o.Id.CanonicalLocation == ordinary && o.Source == "Configured MAVEN_HOME");
            Assert.Contains(observations, o => o.Id.CanonicalLocation == equal && o.Source == "Configured M2_HOME");
            Assert.Contains(observations, o => o.Id.CanonicalLocation == cache && o.Source == MavenVersion.WrapperCache);
            Assert.Contains(observations, o => o.Id.CanonicalLocation == currentWrapperLayout && o.Source == MavenVersion.WrapperCache);
            Assert.Contains(observations, o => o.Id.CanonicalLocation == preview && o.Version == "4.0.0-rc-7");
            Assert.DoesNotContain(observations, o => o.Id.TechnologyId == "java" || o.Source.Contains("secret") || o.Version is "99.9.9" or "77.7.7");
            Assert.Equal(10, Inventory.FromObservations(observations.Concat(await detector.DetectAsync("other", default))).Count);
            var warnings = new List<string>();
            var shadowed = await Detector($"{Path.GetDirectoryName(shadow)};{path}").DetectAsync("windows", default, warnings.Add);
            Assert.DoesNotContain(shadowed, o => o.Source == MavenVersion.FirstPath);
            Assert.Contains(warnings, w => w.Contains("First PATH Maven command"));
            Assert.DoesNotContain(shadowed, o => o.Source.StartsWith("Configured"));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Task.Run(() => detector.DetectAsync("windows", new(true))));
        }
        finally { Directory.Delete(alias); }
    }

    [Fact]
    public async Task ParentModulesWrapperAndApprovedToolchainRemainDistinctAfterReloadAndCacheRemoval()
    {
        var cache = Home(CacheHome);
        var cli = Home("cli");
        var parent = Write(@"projects\pom.xml", $"""
            <project xmlns="http://maven.apache.org/POM/4.0.0" xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance"
              xsi:schemaLocation="http://maven.apache.org/POM/4.0.0 https://invalid.example/schema.xsd">
              <modules><module>app</module><module>lib</module></modules>
              <properties><maven.compiler.release>11</maven.compiler.release></properties>
              <build><plugins>{Enforcer("[3.9,4)")}{ToolchainPlugin}</plugins></build>
              <dependencyManagement><dependencies><dependency><groupId>example</groupId><artifactId>managed</artifactId><version>2.0.0</version></dependency></dependencies></dependencyManagement>
            </project>
            """);
        var app = Write(@"projects\app\pom.xml", """
            <project><parent><relativePath>../pom.xml</relativePath></parent>
              <dependencies><dependency><groupId>example</groupId><artifactId>direct</artifactId><version>${unset.version}</version><scope>test</scope></dependency></dependencies>
            </project>
            """);
        var lib = Write(@"projects\lib\pom.xml", "<project/>");
        Write(@"projects\.mvn\wrapper\maven-wrapper.properties", Wrapper);
        Write(@"profile\.m2\repository\example\direct\5.0.0\direct-5.0.0.jar", "fixture");
        var toolchains = Write(@"profile\.m2\toolchains.xml", $"""
            <toolchains xmlns="http://maven.apache.org/TOOLCHAINS/1.1.0"><toolchain><type>jdk</type>
              <provides><version>17</version><vendor>temurin</vendor></provides><configuration><jdkHome>{At("jdk17")}</jdkHome></configuration>
            </toolchain></toolchains>
            """);
        var java21 = Jdk(At("jdk21"), "21.0.2", "JAVA_HOME · configured home");
        var java17 = Jdk(At("jdk17"), "17.0.9", "fixture JDK");
        var maven = TechnologyRegistry.BuiltIn.Find("maven")! with { Detector = Detector(Path.Combine(cli, "bin")) };
        var java = TechnologyRegistry.BuiltIn.Find("java")! with { Detector = new FixtureDetector([java21, java17]) };
        var database = At("snapshot.db");
        DesktopScan Open() => new(new([maven, java]), Discovery(), new SqliteScanStore(database));
        var scan = Open();
        var scope = new ScanSettings(false, [At("projects"), At(@"projects\app")], [], []);
        var withoutApproval = await scan.RefreshAsync(scope, progress, default);
        Assert.Null(withoutApproval.Desktop!.Projects.Single(p => p.Project.ProjectPath == parent).MavenJdkMatch!.Link);
        scope = scope with { MavenToolchainsPath = toolchains };
        await new SqliteScanStore(database).SaveSettingsAsync(scope, default);
        Assert.Equal(toolchains, (await new SqliteScanStore(database).LoadSettingsAsync(default))!.MavenToolchainsPath);
        await scan.RefreshAsync(scope, progress, default);
        var restored = (await Open().RestoreAsync(default))!;
        Assert.Equal(3, restored.Desktop!.Projects.Count);
        var owner = restored.Desktop.Projects.Single(p => p.Project.ProjectPath == parent);
        var details = owner.Project.Maven!;
        Assert.Equal(new[] { app, lib }.Order(), details.Modules.Order());
        Assert.Equal("11", Assert.Single(details.CompilerReleases));
        Assert.Equal("17", Assert.Single(details.JdkRequests).Version);
        Assert.Equal("3.9.6", details.WrapperVersion);
        Assert.Equal("[3.9,4)", Assert.Single(details.EnforcerRules));
        Assert.True(details.Allows(Current));
        Assert.False(details.Allows("3.9.7"));
        Assert.False(details.Allows("4.0.0"));
        Assert.Equal(SdkMatchStatus.Inferred, owner.Match.Status);
        Assert.Equal(cache, owner.Match.Link!.InstallationId.CanonicalLocation);
        Assert.Equal(SdkMatchStatus.Confirmed, owner.MavenJdkMatch!.Status);
        Assert.Equal(java17.Id, owner.MavenJdkMatch.Link!.InstallationId);
        Assert.Contains(restored.Observations, o => o.Id == java21.Id && o.Source.StartsWith("JAVA_HOME"));
        Assert.Single(restored.ProjectLinks, l => l.InstallationId.TechnologyId == "maven");
        Assert.Single(restored.ProjectLinks, l => l.InstallationId.TechnologyId == "java");
        Assert.Empty(UpdateImpact.Reverse(restored.Desktop.Projects)[java21.Id]);
        Assert.Equal(new MavenDependency("example", "managed", "2.0.0", null, true), Assert.Single(details.Dependencies));
        var child = restored.Desktop.Projects.Single(p => p.Project.ProjectPath == app).Project;
        Assert.Equal(parent, Assert.Single(child.Maven!.Aggregators));
        Assert.Null(child.Maven.WrapperVersion);
        Assert.Equal(new MavenDependency("example", "direct", "${unset.version}", "test", false), Assert.Single(child.Maven.Dependencies));
        Assert.Null(child.Dependencies);

        // Remove the extracted JAR from this fixture. A same-version PATH home still exists.
        File.Delete(Path.Combine(cache, "lib", "maven-core-3.9.6.jar"));
        var withoutCache = await scan.RefreshAsync(scope, progress, default);
        var request = withoutCache.Desktop!.Projects.Single(p => p.Project.ProjectPath == parent);
        Assert.Equal(Current, request.Project.Maven!.WrapperVersion);
        Assert.Equal(SdkMatchStatus.Unavailable, request.Match.Status);
        Assert.Empty(request.Match.Candidates);
        Assert.DoesNotContain(withoutCache.ProjectLinks, l => l.InstallationId.TechnologyId == "maven");
        Assert.Equal(java17.Id, Assert.Single(withoutCache.ProjectLinks).InstallationId);
    }

    [Fact]
    public async Task MixedDiscoveryRejectsExternalEntitiesAndBlockedPathsWhilePreservingDotNetAndGradle()
    {
        var parent = Write("pom.xml", "<project/>");
        var fixture = Write(@"scope\pom.xml", """
            <project><parent><relativePath>../pom.xml</relativePath></parent>
              <modules><module>good</module><module>blocked</module><module>linked</module><module>target/build</module>
              <module>../escape</module><module>\\server\share</module><module>${generated}</module></modules>
              <profiles><profile><id>unknown</id></profile></profiles>
            </project>
            """);
        var good = Write(@"scope\good\pom.xml", "<project/>");
        Write(@"scope\blocked\pom.xml", "<project/>");
        Write(@"scope\target\build\pom.xml", "<project/>");
        Write(@"scope\large\pom.xml", "<project>" + new string(' ', 1024 * 1024) + "</project>");
        Write(@"scope\malformed\pom.xml", "<project>");
        Write(@"scope\xxe\pom.xml", $"""
            <!DOCTYPE project [<!ENTITY external SYSTEM "{new Uri(parent).AbsoluteUri}">]>
            <project><properties><maven.compiler.release>&external;</maven.compiler.release></properties></project>
            """);
        var gradle = Write(@"scope\gradle\build.gradle", "throw new AssertionError('unread')");
        Write(@"scope\gradle\.sdkmanrc", "java=17-tem");
        Write(@"scope\gradle\src\main\java\module-info.java", "module fixture { requires java.sql; }");
        var dotnet = Write(@"scope\Demo.csproj", "<Project><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>");
        var pin = Write(@"pinned\pom.xml", "<project/>");
        Write(".sdkmanrc", "maven=3.8.9");
        Write(@"scope\private\.mvn\wrapper\maven-wrapper.properties", "distributionUrl=https://user:password@example.invalid/apache-maven-3.9.6-bin.zip?token=secret");
        var credentials = Write(@"scope\private\pom.xml", "<project/>");
        var locked = Write(@"scope\locked\pom.xml", "<project/>");
        using var lockFile = new FileStream(locked, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        // Hold the out-of-root parent exclusively so successful parsing cannot depend on opening it.
        using var parentLock = new FileStream(parent, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        var linked = At(@"scope\linked");
        CreateJunction(linked, At("pinned"));
        try
        {
            var scope = new ScanSettings(false, [At("scope"), At(@"scope\good")], [At(@"scope\blocked")], [pin]);
            var results = await Discovery().DiscoverAsync(scope, [], progress, default);
            Assert.Equal(10, results.Projects.Count);
            Assert.DoesNotContain(results.Projects, p => p.ProjectPath == parent || p.ProjectPath.Contains("target") || p.ProjectPath.Contains("blocked"));
            Assert.Contains(results.Skipped, s => s.Contains(linked));
            Assert.All(results.Projects.Where(p => p.ProjectPath.Contains("xxe") || p.ProjectPath.Contains("large") ||
                p.ProjectPath.Contains("malformed") || p.ProjectPath == locked), p => Assert.NotNull(p.ReadError));
            var maven = results.Projects.Single(p => p.ProjectPath == fixture).Maven!;
            Assert.Equal(good, Assert.Single(maven.Modules));
            Assert.True(maven.UncertainVersionRules);
            Assert.Null(maven.SdkmanVersion);
            Assert.Null(results.Projects.Single(p => p.ProjectPath == pin).Maven!.SdkmanVersion);
            Assert.Equal("net10.0", Assert.Single(results.Projects.Single(p => p.ProjectPath == dotnet).TargetFrameworks));
            var gradleJava = results.Projects.Single(p => p.ProjectPath == gradle);
            Assert.Equal("17-tem", gradleJava.Java!.SupportedPin!.Literal);
            Assert.Equal(SdkMatchStatus.Inferred, JavaMatcher.Match(gradleJava, "windows", [Jdk(At("jdk"), "17.0.9", "fixture")], default).Status);
            var blockedUrl = results.Projects.Single(p => p.ProjectPath == credentials).Maven!;
            Assert.True(blockedUrl.UncertainSelection);
            Assert.Null(blockedUrl.WrapperVersion);
            Assert.DoesNotContain("password", System.Text.Json.JsonSerializer.Serialize(blockedUrl));
        }
        finally { Directory.Delete(linked); }
    }

    [Fact]
    public async Task ReleaseChecksUseOnlyOneOfficialRequestAndPreservePerOwnerImpactAndCache()
    {
        var cli = Home("cli");
        Home(CacheHome);
        Home(@"profile\.m2\wrapper\dists\apache-maven-4.0.0-rc-7\other", "4.0.0-rc-7");
        var pinned = Write(@"projects\pinned\pom.xml", $"<project><build><plugins>{Enforcer("[3.9,4)")}</plugins></build></project>");
        Write(@"projects\pinned\.mvn\wrapper\maven-wrapper.properties", Wrapper);
        var allowed = Write(@"projects\allowed\pom.xml", $"<project><build><plugins>{Enforcer("[3.9,4)")}</plugins></build></project>");
        var unknown = Write(@"projects\unknown\pom.xml", $"<project><profiles/><build><plugins>{Enforcer("[3.9,4)")}{Enforcer("[3.0-rc1,4)")}</plugins></build></project>");
        var excluded = Write(@"projects\excluded\pom.xml", $"<project><build><plugins>{Enforcer("[3.9,3.10)")}</plugins></build></project>");
        var missing = Write(@"projects\missing\pom.xml", "<project/>");
        Write(@"projects\missing\.mvn\wrapper\maven-wrapper.properties", Wrapper.Replace(Current, "3.8.9"));
        var conflicted = Write(@"projects\conflicted\pom.xml", $"<project><build><plugins>{Enforcer("[4,5)")}</plugins></build></project>");
        Write(@"projects\conflicted\.mvn\wrapper\maven-wrapper.properties", Wrapper);
        var sdkmanConflict = Write(@"projects\sdkman-conflict\pom.xml", "<project/>");
        Write(@"projects\sdkman-conflict\.mvn\wrapper\maven-wrapper.properties", Wrapper);
        Write(@"projects\sdkman-conflict\.sdkmanrc", "maven=3.9.7");
        var duplicate = Write(@"projects\duplicate\pom.xml", "<project/>");
        Write(@"projects\duplicate\.sdkmanrc", "maven=3.9.7\nmaven=3.9.6");
        var portable = Write(@"projects\portable\pom.xml", "<project/>");
        Write(@"projects\portable\.sdkmanrc", "maven=3.9.6");
        var entry = TechnologyRegistry.BuiltIn.Find("maven")! with { Detector = Detector(Path.Combine(cli, "bin")) };
        using var handler = new RecordedHandler();
        using var client = new HttpClient(handler);
        var source = new ReleaseSource(client);
        var store = new SqliteScanStore(At("versions.db"));
        var scan = new DesktopScan(new([entry]), Discovery(), store, new(source));
        var scope = ScanSettings.ForFolder(At("projects"));
        await scan.RefreshAsync(scope, progress, default);
        Assert.Empty(handler.Requests);
        Assert.Empty(await source.FetchAsync(new(MavenVersion.ReleaseSource, "maven-4"), default));
        Assert.Empty(await source.FetchAsync(MavenVersion.Stable3 with { Channel = "preview" }, default));
        Assert.Empty(handler.Requests);
        await scan.RefreshAsync(scope with { OnlineChecks = true }, progress, default);
        var restored = (await store.LoadLatestDesktopAsync(default))!.Desktop!;
        Assert.Equal("https://maven.apache.org/download.cgi", Assert.Single(handler.Requests).AbsoluteUri);
        var cache = Assert.Single(restored.Releases!.Cache);
        Assert.Equal(MavenVersion.Stable3, cache.Key);
        Assert.Equal(new[] { "3.10.3", "3.9.16" }, cache.Versions);
        var rows = restored.Releases.Rows;
        var cliTarget = new InstallationId("windows", "maven", cli);
        Assert.Equal("3.10.3", Assert.Single(rows, r => r.Target == cliTarget && r.ProjectPath == allowed).Verdict.Compatible);
        Assert.StartsWith("Allowed by rule", Assert.Single(rows, r => r.ProjectPath == allowed).Impact);
        Assert.StartsWith("Unknown", Assert.Single(rows, r => r.ProjectPath == unknown).Impact);
        Assert.StartsWith("Incompatible", Assert.Single(rows, r => r.ProjectPath == excluded).Impact);
        Assert.Equal("3.9.16", Assert.Single(rows, r => r.ProjectPath == excluded).Verdict.Compatible);
        var wrapper = Assert.Single(rows, r => r.ProjectPath == pinned);
        Assert.StartsWith("Incompatible", wrapper.Impact);
        Assert.Null(wrapper.Verdict.Compatible);
        Assert.Null(Assert.Single(rows, r => r.ProjectPath == missing).Installed);
        Assert.StartsWith("Incompatible", Assert.Single(rows, r => r.ProjectPath == missing).Impact);
        Assert.Contains("conflicts", restored.Projects.Single(p => p.Project.ProjectPath == conflicted).Match.Evidence);
        Assert.Contains("conflicts", restored.Projects.Single(p => p.Project.ProjectPath == sdkmanConflict).Match.Evidence);
        Assert.Equal(SdkMatchStatus.Unsupported, restored.Projects.Single(p => p.Project.ProjectPath == duplicate).Match.Status);
        Assert.Equal(SdkMatchStatus.Ambiguous, restored.Projects.Single(p => p.Project.ProjectPath == portable).Match.Status);
        Assert.Contains(rows, r => r.Origin == "Unsupported Maven release channel" && r.Installed == "4.0.0-rc-7");

        handler.Offline = true;
        await scan.RefreshAsync(ScanSettings.ForFolder(Path.GetDirectoryName(allowed)!) with { OnlineChecks = true }, progress, default);
        var partial = (await scan.RestoreAsync(default))!;
        Assert.Equal(8, partial.Desktop!.Projects.Count(p => p.Stale));
        Assert.Equal(allowed, Assert.Single(partial.ProjectLinks).ProjectPath);
        Assert.Equal(allowed, Assert.Single(UpdateImpact.Reverse(partial.Desktop.Projects)[cliTarget]).Path);
        Assert.Equal(cache.CheckedAt, Assert.Single(partial.Desktop.Releases!.Cache).CheckedAt);
        Assert.Contains(partial.Desktop.Releases.Rows, r => r.Origin == "Offline · cached" && r.CheckedAt == cache.CheckedAt);
        using var cancellation = new CancellationTokenSource();
        handler.Cancel = cancellation;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => scan.RefreshAsync(scope with { OnlineChecks = true }, progress, cancellation.Token));
        Assert.Equal(partial.CompletedAt, (await scan.RestoreAsync(default))!.CompletedAt);
    }

    [Theory]
    [InlineData("[3.9,4)", "4.0.0", false)]
    [InlineData("(,3.9.6]", "3.9.6", true)]
    [InlineData("(3.9.6,)", "3.9.6", false)]
    [InlineData("[3.9.6]", "3.9.6", true)]
    [InlineData("3.10", "3.9.16", false)]
    [InlineData("[3.9,4.0.0-rc-1)", "3.9.6", null)]
    [InlineData("(,3.8],[3.9,)", "3.9.6", null)]
    [InlineData("[3.9,4)", "4.0.0-rc-7", null)]
    public void EnforcerSupportsOnlySimpleNumericRules(string rule, string version, bool? expected)
    {
        var project = new MavenProject(null, null, [rule], false, false, [], [], [], [], [], []);
        Assert.Equal(expected, project.Allows(version));
    }

    private static void CreateJunction(string path, string target)
    {
        var start = new ProcessStartInfo("powershell.exe")
        {
            UseShellExecute = false, CreateNoWindow = true,
            ArgumentList = { "-NoProfile", "-NonInteractive", "-Command",
                "$ErrorActionPreference='Stop'; $null=New-Item -ItemType Junction -Path $env:TEST_LINK -Target $env:TEST_ROOT" }
        };
        start.Environment["TEST_LINK"] = path;
        start.Environment["TEST_ROOT"] = target;
        using var process = Process.Start(start)!;
        process.WaitForExit();
        Assert.Equal(0, process.ExitCode);
    }

    private sealed class RejectingProcess : IDotNetProcess
    {
        public int Calls;
        public Task<ListingResult> ListAsync(string executable, string argument, CancellationToken token)
        {
            Calls++;
            throw new InvalidOperationException("A Maven scan must not launch inspected tools.");
        }
    }

    private sealed class FixtureDetector(IReadOnlyList<InstallationObservation> observations) : IInstallationDetector
    {
        public Task<IReadOnlyList<InstallationObservation>> DetectAsync(string environmentId, CancellationToken cancellationToken) => Task.FromResult(observations);
    }

    private sealed class RecordedHandler : HttpMessageHandler
    {
        public List<Uri> Requests { get; } = [];
        public bool Offline { get; set; }
        public CancellationTokenSource? Cancel { get; set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request.RequestUri!);
            Cancel?.Cancel();
            cancellationToken.ThrowIfCancellationRequested();
            if (Offline) throw new HttpRequestException("offline");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Recorded, Encoding.UTF8) });
        }
    }
}
