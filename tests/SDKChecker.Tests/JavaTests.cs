using System.Net;
using System.Text;
using SDKChecker.Core;
using SDKChecker.Infrastructure;
using SDKChecker.Infrastructure.DotNet;
using SDKChecker.Infrastructure.Java;
using SDKChecker.Infrastructure.Storage;
using Xunit;

namespace SDKChecker.Tests;

public sealed class JavaTests : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory();
    private const string Current = "21.0.2+13";
    private static readonly ReleaseKey Channel = new("adoptium", "temurin-21-x64-hotspot-jdk");

    // Selected fields recorded from the Adoptium Windows x64 GA response, plus synthetic counterexamples.
    internal const string Recorded = """
        [
          {"vendor":"eclipse","release_type":"ga","version_data":{"openjdk_version":"21.0.13.1+2-LTS"},
           "binaries":[{"architecture":"x64","image_type":"jdk","jvm_impl":"hotspot","os":"windows","project":"jdk"}]},
          {"vendor":"eclipse","release_type":"ga","version_data":{"openjdk_version":"21.0.13+9-LTS"},
           "binaries":[{"architecture":"x64","image_type":"jdk","jvm_impl":"hotspot","os":"windows","project":"jdk"}]},
          {"vendor":"eclipse","release_type":"ga","version_data":{"openjdk_version":"21.0.2+13"},
           "binaries":[{"architecture":"x64","image_type":"jdk","jvm_impl":"hotspot","os":"windows","project":"jdk"}]},
          {"vendor":"eclipse","release_type":"ea","version_data":{"openjdk_version":"21.0.99-ea+4"},
           "binaries":[{"architecture":"x64","image_type":"jdk","jvm_impl":"hotspot","os":"windows","project":"jdk"}]},
          {"vendor":"eclipse","release_type":"ga","version_data":{"openjdk_version":"22+9"},
           "binaries":[{"architecture":"x64","image_type":"jdk","jvm_impl":"hotspot","os":"windows","project":"jdk"}]},
          {"vendor":"eclipse","release_type":"ga","version_data":{"openjdk_version":"21.0.99+2"},
           "binaries":[{"architecture":"aarch64","image_type":"jdk","jvm_impl":"hotspot","os":"windows","project":"jdk"}]},
          {"vendor":"eclipse","release_type":"ga","version_data":{"openjdk_version":"21.0.98+2"},
           "binaries":[{"architecture":"x64","image_type":"jdk","jvm_impl":"openj9","os":"windows","project":"jdk"}]}
        ]
        """;

    public void Dispose() => root.Delete(true);
    private string PathOf(string relative) => Path.Combine(root.FullName, relative);

    private string Write(string relative, string content)
    {
        var file = PathOf(relative);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, content, Encoding.UTF8);
        return file;
    }

    private string Home(string relative, string vendor, string version = Current, bool compiler = true, string arch = "amd64")
    {
        Write($@"{relative}\release", $"JAVA_VERSION=\"{version.Split('+')[0]}\"\nJAVA_RUNTIME_VERSION=\"{version}\"\nIMPLEMENTOR=\"{vendor}\"\nOS_ARCH=\"{arch}\"\nOS_NAME=\"Windows\"");
        Write($@"{relative}\bin\java.exe", "inert fixture");
        if (compiler) Write($@"{relative}\bin\javac.exe", "inert fixture");
        return PathOf(relative);
    }

    private JavaDetector Detector(string? configured = null, string? path = null, Func<string, string>? resolve = null,
        Func<string, JavaBinary?>? inspect = null, Func<string, (uint Volume, ulong File)?>? identify = null) => new(
        k => k == "JAVA_HOME" ? configured : k == "PATH" ? path : null,
        [PathOf("Programs"), PathOf("ProgramsX86")], resolve ?? Resolve, inspect ?? (_ => new("x64")), identify ?? (_ => null));

    private static string Resolve(string path)
    {
        _ = File.GetAttributes(path);
        return path;
    }

    [Fact]
    public async Task JavaMetadataKeepsJdksDistinctAndResolvesAliasesAndIndependentPathRolesWithoutLaunching()
    {
        var temurin = Home(@"Programs\Eclipse Adoptium\one", "Eclipse Adoptium");
        var oracle = Home(@"Programs\Java\two", "Oracle Corporation");
        var jre = Home(@"ProgramsX86\Java\legacy", "Oracle Corporation", "1.8.0_202-b08", compiler: false, arch: "x86");
        var alias = Write(@"Common\Oracle\Java\javapath\java.exe", "directory alias fixture");
        var weakAlias = Write(@"Common\Oracle\Java\javapath\javac.exe", "hard link identity fixture");
        var jreAlias = Path.Combine(jre, "bin", "java.exe");
        var oracleCompiler = Path.Combine(oracle, "bin", "javac.exe");
        var result = new ProcessResult(0, "javac 17.0.9", "Picked up JAVA_TOOL_OPTIONS: sensitive value\nopenjdk version \"21.0.2\"");
        Write(@"Common\Oracle\Java\javapath\recorded-stdout.txt", result.Stdout);
        Write(@"Common\Oracle\Java\javapath\recorded-stderr.txt", result.Stderr);
        var detector = Detector(temurin, $"relative;\\\\server\\share;{Path.GetDirectoryName(alias)};{temurin}\\bin;{oracle}\\bin",
            p => p == alias ? jreAlias : Resolve(p), p => new(p == jreAlias ? "x86" : "x64"),
            p => p == weakAlias || p == oracleCompiler ? (7U, 42UL) : null);
        var spy = new RejectingProcess();
        var registry = new TechnologyRegistry([DotNetDiscovery.CreateRegistry(() => [], spy, p => p, java: detector).Find("JDK")!]);
        var project = Write(@"Project\pom.xml", "<project/>");
        Write(@"Project\src\main\java\module-info.java", "module sample { requires java.sql; }");
        var scan = Scan(registry, new NoNetwork());
        var scope = ScanSettings.ForFolder(Path.GetDirectoryName(project)!);
        var snapshot = await scan.RefreshAsync(scope, new Progress<string>(), default);
        Assert.Equal(0, spy.Calls);
        var homes = Inventory.FromObservations(snapshot.Observations);
        Assert.Equal(3, homes.Count);
        Assert.Equal(2, homes.Count(i => i.Evidence[0].Java!.IsJdk && i.Evidence[0].Version == Current));
        Assert.Contains(alias, homes.Single(i => i.Id.CanonicalLocation == jre).Aliases);
        Assert.Equal("1.8.0_202-b08", Assert.Single(snapshot.Observations, o => o.Source.StartsWith("First process PATH runtime")).Version);
        Assert.Equal(oracle, Assert.Single(snapshot.Observations, o => o.Source.StartsWith("First process PATH compiler")).Id.CanonicalLocation);
        Assert.Contains(snapshot.Observations, o => o.Id.CanonicalLocation == temurin && o.Source.StartsWith("JAVA_HOME"));
        Assert.DoesNotContain(snapshot.Observations, o => o.Source.Contains("sensitive value") || o.Version == "17.0.9");
        var owner = Assert.Single(snapshot.Desktop!.Projects);
        Assert.Equal(SdkMatchStatus.Ambiguous, owner.MavenJdkMatch!.Status);
        Assert.Equal(2, owner.MavenJdkMatch.Candidates.Count);
        Assert.Equal("java.sql", Assert.Single(Assert.Single(owner.Project.Java!.Modules).Requires).Name);
        Assert.Empty(snapshot.ProjectLinks);

        Write(@"Project\.sdkmanrc", "java=21.0.2-tem");
        await scan.RefreshAsync(scope, new Progress<string>(), default);
        var restored = (await scan.RestoreAsync(default))!;
        owner = Assert.Single(restored.Desktop!.Projects);
        Assert.Equal(SdkMatchStatus.Inferred, owner.MavenJdkMatch!.Status);
        Assert.Equal(temurin, Assert.Single(restored.ProjectLinks).InstallationId.CanonicalLocation);
        Assert.Equal("21.0.2-tem", owner.Project.Java!.SupportedPin!.Literal);
        Assert.Equal("x86", Assert.Single(restored.Observations, o => o.Source.StartsWith("First process PATH runtime")).Architecture);
        Assert.Equal("Eclipse Temurin", restored.Observations.First(o => o.Id.CanonicalLocation == temurin).Java!.Vendor);
        Assert.Single(UpdateImpact.Reverse(restored.Desktop.Projects)[owner.MavenJdkMatch.Link!.InstallationId]);
    }

    [Fact]
    public async Task JavaUnknownShadowAndMalformedMetadataDoNotPromoteLaterPathOrRequestReleases()
    {
        var good = Home(@"Programs\Eclipse Adoptium\good", "Eclipse Adoptium", arch: "aarch64");
        var bad = Home(@"Programs\Java\bad", "Oracle Corporation");
        Write(@"Programs\Java\bad\release", "JAVA_VERSION=\"21\"\nJAVA_VERSION=\"22\"");
        var shadow = Write(@"shadow\bin\java.exe", "unidentified executable");
        File.WriteAllText(shadow + ".log", "java version \"88\"\nPicked up JAVA_TOOL_OPTIONS: secret");
        var warnings = new List<string>();
        var detector = Detector(@"C:\x\..\bad", $"{Path.GetDirectoryName(shadow)};{good}\\bin;{bad}\\bin");
        var rows = await detector.DetectAsync("windows", default, warnings.Add);
        Assert.All(rows, r => Assert.Equal(good, r.Id.CanonicalLocation));
        Assert.All(rows, r => Assert.Null(r.Architecture));
        Assert.DoesNotContain(rows, r => r.Source.StartsWith("First process PATH runtime"));
        Assert.Contains(rows, r => r.Source.StartsWith("First process PATH compiler"));
        Assert.Contains(warnings, w => w.Contains("runtime (java.exe) unresolved"));
        Assert.Contains(warnings, w => w.Contains("Conflicting Java release or PE"));
        Assert.Contains(warnings, w => w.Contains("Invalid or unreadable Java release"));
        Assert.Contains("JAVA_HOME · Expected an absolute local directory.", warnings);
        var report = await new ReleaseChecks(new NoNetwork()).CheckAsync(ScanSettings.InventoryOnly with { OnlineChecks = true }, rows, [], null, default);
        Assert.Equal("Unsupported Java release channel", Assert.Single(report.Rows).Origin);
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await detector.DetectAsync("windows", cancelled.Token));
    }

    [Fact]
    public async Task JavaProjectsRespectBuildOwnershipAndScanBoundariesAndRetainOnlyLiteralModuleEdges()
    {
        var outer = Write(".sdkmanrc", "java=21-tem");
        var parent = Write(@"scope\pom.xml", "<release>22</release>");
        Write(@"scope\src\main\java\Main.java", "unread source");
        var nested = Write(@"scope\nested\build.gradle.kts", "throw AssertionError(\"never read or execute\")");
        var module = Write(@"scope\nested\src\main\java\module-info.java", """
            open module app.main {
              // requires hidden.comment;
              requires static /* inline */ transitive java.sql;
              requires java . logging;
              exports app.main;
            }
            """);
        var pin = Write(@"scope\nested\.sdkmanrc", "java=21-tem\nother=$(never-execute)");
        var standalone = Write(@"scope\examples\hello.java", "unread source");
        Write(@"scope\target\Generated.java", "ignored");
        Write(@"scope\nested\build\Bad.java", "ignored");
        var excluded = Write(@"scope\ignored\Ignored.java", "ignored");
        var pinned = Write(@"outside\module-info.java", "module outside { requires java.xml; }");
        var settings = new ScanSettings(false, [PathOf(@"scope\nested"), PathOf("scope")], [Path.GetDirectoryName(excluded)!], [module, pinned]);
        var found = await Discover(settings);
        Assert.Equal(3, found.Projects.Count);
        Assert.Empty(found.Projects.Single(p => p.ProjectPath == parent).Java!.Pins);
        var details = found.Projects.Single(p => p.ProjectPath == nested).Java!;
        var descriptor = Assert.Single(details.Modules);
        Assert.Equal(module, descriptor.Source);
        Assert.Equal("java.sql", Assert.Single(descriptor.Requires, e => e.Static && e.Transitive).Name);
        Assert.Contains(descriptor.Requires, r => r.Name == "java.logging");
        Assert.Equal(pin, details.SupportedPin!.Source);
        Assert.DoesNotContain(found.Projects.SelectMany(p => p.Java!.Pins), p => p.Source == outer);
        Assert.Contains(found.Projects, p => p.ProjectPath == pinned && p.Java!.Modules.Count == 1 && !p.Java.BuildContext);
        var weak = found.Projects.Single(p => p.Java!.Sources.Contains(standalone));
        // A source folder under a scanned build root belongs to that build, even outside src/main/java.
        Assert.Equal(parent, weak.ProjectPath);
        var lone = Write(@"alone\Hello.java", "ignored content");
        Write(@"alone\.sdkmanrc", "java=21-tem");
        var isolated = Assert.Single((await Discover(ScanSettings.ForFolder(Path.GetDirectoryName(lone)!))).Projects);
        Assert.Equal(SdkMatchStatus.MissingPin, JavaMatcher.Match(isolated, "windows", [Tool()], default).Status);
    }

    [Theory]
    [InlineData("conflicting")]
    [InlineData("oversized")]
    [InlineData("unsupported")]
    [InlineData("excluded")]
    [InlineData("absent-java")]
    public async Task JavaUncertainNearestPinsNeverFallBackOrExposeRawInput(string mode)
    {
        Write(@"scope\.sdkmanrc", "java=21-tem");
        var module = Write(@"scope\app\src\main\java\module-info.java", new string('x', JavaMetadata.FileLimit + 1));
        var pin = Write(@"scope\app\.sdkmanrc", mode switch
        {
            "conflicting" => "java=21-tem\njava=22-tem", "oversized" => new string('x', JavaMetadata.FileLimit + 1),
            "unsupported" => "java=$(secret://user:password@host)", "absent-java" => "gradle=8.4", _ => "java=22-tem"
        });
        var scope = ScanSettings.ForFolder(PathOf("scope")) with { Exclusions = mode == "excluded" ? [pin] : [] };
        var owner = Assert.Single((await Discover(scope)).Projects);
        Assert.Null(owner.Java!.SupportedPin);
        Assert.Empty(owner.Java.Modules);
        Assert.Contains(owner.Java.Issues, i => i.EndsWith(module));
        Assert.DoesNotContain(owner.Java.Issues, i => i.Contains("password"));
        Assert.Equal(mode == "absent-java" ? SdkMatchStatus.MissingPin : SdkMatchStatus.Unsupported,
            JavaMatcher.Match(owner, "windows", [Tool()], default).Status);
    }

    [Fact]
    public async Task JavaPartialBuildKeepsPriorModuleEvidenceWithoutReverseLinks()
    {
        var owner = Write(@"project\build.gradle", "contents outside scope");
        Write(@"project\.sdkmanrc", "java=21-tem");
        Write(@"project\src\main\java\Main.java", "unread");
        var inaccessible = Write(@"project\extra\module-info.java", "module extra { requires java.sql; }");
        var settings = ScanSettings.ForFolder(PathOf("project"));
        var first = Assert.Single((await Discover(settings)).Projects);
        var old = new ProjectResult(first, JavaMatcher.Match(first, "windows", [Tool()], default));
        Assert.NotNull(old.Match.Link);

        var discovery = new ProjectDiscovery(() => throw new InvalidOperationException(), directory =>
            directory.FullName == Path.GetDirectoryName(inaccessible) ? throw new UnauthorizedAccessException() : directory.EnumerateFileSystemInfos());
        var partial = await discovery.DiscoverAsync(settings, [old], new Progress<string>(), default);
        Assert.Empty(partial.Projects);
        Assert.Single(partial.Skipped);
        var stale = Assert.Single(partial.Stale);
        Assert.Equal(owner, stale.Project.ProjectPath);
        Assert.Single(stale.Project.Java!.Modules);
        Assert.True(stale.Stale);
        Assert.Empty(UpdateImpact.Reverse(partial.Stale));
    }

    [Fact]
    public async Task JavaFixturePreservesVersion21RuntimeAndVersion17CompilerFromMetadataAlone()
    {
        var runtime = Home(@"Programs\Eclipse Adoptium\runtime", "Eclipse Adoptium", "21.0.2", compiler: false);
        var compiler = Home(@"Programs\Java\compiler", "Oracle Corporation", "17.0.9");
        ProcessResult[] transcripts = [
            new(0, "", "Picked up JAVA_TOOL_OPTIONS: private\nopenjdk version \"21.0.2\""),
            new(0, "javac 17.0.9", ""),
            new(1, "javac 90", "unexpected failure"),
            new(0, "invalid version output", "timeout")
        ];
        for (var i = 0; i < transcripts.Length; i++)
            Write($@"Programs\Java\compiler\bin\fake-process-{i}.txt", $"{transcripts[i].ExitCode}\n{transcripts[i].Stdout}\n{transcripts[i].Stderr}");
        var rows = await Detector(path: $"{runtime}\\bin;{compiler}\\bin").DetectAsync("windows", default);
        Assert.Equal("21.0.2", Assert.Single(rows, r => r.Source.StartsWith("First process PATH runtime")).Version);
        Assert.Equal("17.0.9", Assert.Single(rows, r => r.Source.StartsWith("First process PATH compiler")).Version);
        Assert.DoesNotContain(rows, r => r.Source.Contains("private") || r.Version == "90");
    }

    [Fact]
    public async Task JavaReleaseChecksCacheOnlyMatchingGaAndPreserveScopeAndPerOwnerImpactOnReload()
    {
        var temurin = Home(@"Programs\Eclipse Adoptium\tool", "Eclipse Adoptium");
        Home(@"Programs\Java\oracle", "Oracle Corporation");
        foreach (var (folder, pin) in new[] { ("Patch", "21.0.2-tem"), ("Feature", "21-tem"), ("Oracle", "21-oracle"), ("Missing", "22-tem") })
        {
            Write($@"projects\{folder}\pom.xml", "<project><properties><maven.compiler.release>21</maven.compiler.release></properties></project>");
            Write($@"projects\{folder}\.sdkmanrc", $"java={pin}");
            Write($@"projects\{folder}\src\main\java\Main.java", "unread");
        }
        var handler = new RecordedHandler();
        using var http = new HttpClient(handler);
        var scan = Scan(new TechnologyRegistry([TechnologyRegistry.BuiltIn.Find("java")! with { Detector = Detector(temurin) }]), new ReleaseSource(http));
        var progress = new Progress<string>();
        var scope = ScanSettings.ForFolder(PathOf("projects"));
        var disabled = await scan.RefreshAsync(scope, progress, default);
        Assert.Empty(handler.Uris);
        Assert.Empty(disabled.Desktop!.Releases!.Cache);
        await scan.RefreshAsync(scope with { OnlineChecks = true }, progress, default);
        var online = (await scan.RestoreAsync(default))!;
        var url = Assert.Single(handler.Uris);
        Assert.Equal("api.adoptium.net", url.Host);
        Assert.Equal("/v3/assets/feature_releases/21/ga", url.AbsolutePath);
        Assert.Contains("architecture=x64", url.Query);
        Assert.DoesNotContain("Project", url.Query, StringComparison.OrdinalIgnoreCase);
        var cache = Assert.Single(online.Desktop!.Releases!.Cache);
        Assert.Equal(Channel, cache.Key);
        Assert.Equal(3, cache.Versions.Count);
        var updates = online.Desktop.Releases.Rows;
        Assert.Contains(updates, r => r.Rule == "21.0.2-tem" && r.Impact!.StartsWith("Incompatible") && r.Verdict.Compatible == Current);
        Assert.Contains(updates, r => r.Rule == "21-tem" && r.Impact!.StartsWith("Allowed by rule") && r.Verdict.Compatible == "21.0.13.1+2-LTS");
        Assert.Contains(updates, r => r.Rule == "21-oracle" && r.Impact!.StartsWith("Unknown") && r.Verdict.LatestStable == null);
        Assert.Contains(online.Desktop.Projects, p => p.MavenJdkMatch is { Status: SdkMatchStatus.Unavailable, Candidates.Count: 0 });
        Assert.False(new JavaPin("21-tem", "fixture").Allows("22+9", "Eclipse Temurin"));
        Assert.Equal(3, online.ProjectLinks.Count);
        Assert.All(updates, r => Assert.Null(UpdatePreview.Evaluate(r, null, []).Target));

        handler.Offline = true;
        await scan.RefreshAsync(ScanSettings.ForFolder(PathOf(@"projects\Feature")) with { OnlineChecks = true }, progress, default);
        var restored = (await scan.RestoreAsync(default))!;
        Assert.Equal(3, restored.Desktop!.Projects.Count(p => p.Stale));
        Assert.Single(restored.ProjectLinks);
        Assert.Equal(cache.CheckedAt, Assert.Single(restored.Desktop.Releases!.Cache).CheckedAt);
        Assert.Contains(restored.Desktop.Releases.Rows, r => r.Origin == "Offline · cached" && r.CheckedAt == cache.CheckedAt);
        using var cancellation = new CancellationTokenSource();
        handler.Cancel = cancellation;
        handler.Offline = false;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => scan.RefreshAsync(scope with { OnlineChecks = true }, progress, cancellation.Token));
        Assert.Equal(restored.CompletedAt, (await scan.RestoreAsync(default))!.CompletedAt);
    }

    [Theory]
    [InlineData("1.8", 8, null, null)]
    [InlineData("1.8.0_202-b08", 8, 8, null)]
    [InlineData("21.0.13.1+2-LTS", 21, 2, null)]
    [InlineData("22-ea+03", 22, 3, "ea")]
    public void JavaVersionsKeepLegacyUpdatesBuildAndPrerelease(string text, int feature, int? build, string? pre)
    {
        var version = JavaVersion.Parse(text)!;
        Assert.Equal((feature, build, pre), (version.Feature, version.Build, version.Prerelease));
        var result = ReleaseRules.Compare("adoptium", "22-ea+3", null, ["21.0.2+12", "21.0.2+13", "23-ea+1", "malformed"]);
        Assert.Equal(new VersionVerdict(VersionStatus.Prerelease, "21.0.2+13", null), result);
    }

    private static Task<DiscoveryResults> Discover(ScanSettings scope) => new ProjectDiscovery(
        () => throw new InvalidOperationException("Fixed drive search was called"), d => d.EnumerateFileSystemInfos())
        .DiscoverAsync(scope, [], new Progress<string>(), default);

    private DesktopScan Scan(TechnologyRegistry registry, IReleaseSource source) => new(registry, new ProjectDiscovery(),
        new SqliteScanStore(PathOf("java.db")), new ReleaseChecks(source));

    private InstallationObservation Tool() => new(new("windows", "java", PathOf("jdk")), Current, PathOf("jdk"), "fixture")
        { Architecture = "x64", Java = new(true, "Eclipse Temurin", "hotspot") };

    private sealed class NoNetwork : IReleaseSource
    {
        public Task<IReadOnlyList<string>> FetchAsync(ReleaseKey key, CancellationToken token) => throw new InvalidOperationException(key.ToString());
    }

    private sealed class RecordedHandler : HttpMessageHandler
    {
        public readonly List<Uri> Uris = [];
        public bool Offline;
        public CancellationTokenSource? Cancel;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Uris.Add(request.RequestUri!);
            Cancel?.Cancel();
            cancellationToken.ThrowIfCancellationRequested();
            if (Offline) throw new HttpRequestException("offline");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Recorded) });
        }
    }

    private sealed class RejectingProcess : IDotNetProcess
    {
        public int Calls;
        public Task<ListingResult> ListAsync(string executable, string argument, CancellationToken token)
        {
            Calls++;
            throw new InvalidOperationException("No process may run for Java inventory.");
        }
    }
}
