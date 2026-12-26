using System.Diagnostics;
using System.Text.Json;
using System.Net;
using System.Text;
using SDKChecker.Core;
using SDKChecker.Infrastructure;
using SDKChecker.Infrastructure.DotNet;
using SDKChecker.Infrastructure.Gradle;
using SDKChecker.Infrastructure.Storage;
using Xunit;

namespace SDKChecker.Tests;

public sealed class GradleTests : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("SDKChecker-gradle-");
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

    private const string Recorded = """
        {"version":"9.9.4","current":true,"snapshot":false,"nightly":false,"releaseNightly":false,
         "activeRc":false,"rcFor":"","milestoneFor":"","broken":false}
        """;
    private const string Wrapper = @"gradle\wrapper\gradle-wrapper.properties";
    private const string Url = @"distributionUrl=https\://services.gradle.org/distributions/gradle-8.5-bin.zip";
    private const string Cache = @"profile\.gradle\wrapper\dists\gradle-8.5-bin\key\gradle-8.5";

    private string Home(string name, string version)
    {
        Write($@"{name}\bin\gradle.bat", "exit /b 1");
        Write($@"{name}\lib\gradle-launcher-{version}.jar", "");
        return At(name);
    }

    private GradleDetector Detector(string? path = null, string? home = null, string? cache = null) =>
        new(k => k switch { "GRADLE_HOME" => home, "PATH" => path, "GRADLE_USER_HOME" => cache, _ => null }, At("profile"));

    private Task<DiscoveryResults> Discover(ScanSettings settings, params ProjectResult[] previous) =>
        new ProjectDiscovery().DiscoverAsync(settings, previous, progress, default);

    [Fact]
    public async Task CanonicalHomesShadowingCacheAndEnvironmentBoundaries()
    {
        var home = Home("global", "8.5");
        var other = Home("other", "8.5");
        var alias = At("alias");
        CreateJunction(alias, home);
        try
        {
            Home(Cache, "8.5");
            Home(@"user\wrapper\dists\gradle-8.5-all\key\gradle-8.5", "8.5");
            Home(@"user\wrapper\dists\gradle-8.6-bin\key\gradle-8.6", "8.5");
            var detector = Detector($@"{alias}\bin;{other}\bin", home, At("user"));
            var rows = await detector.DetectAsync("windows", default);
            Assert.Equal(3, Inventory.FromObservations(rows).Count);
            Assert.Equal(home, Assert.Single(rows, r => r.Source == GradleVersion.FirstPath).Id.CanonicalLocation);
            Assert.Single(rows, r => r.Source == GradleVersion.Cache + "all");
            Assert.Equal(6, Inventory.FromObservations(rows.Concat(await detector.DetectAsync("other", default))).Count);
            Write(@"shim\gradle.bat", "");
            var shadow = Detector($@"{At("shim")};{other}\bin", @"\\server\share", @"..\outside");
            Assert.Equal("Later PATH gradle.bat", Assert.Single(await shadow.DetectAsync("windows", default)).Source);
            Write(@"global\lib\gradle-launcher-8.6.jar", "");
            Assert.Empty(await Detector(home: home, cache: At("missing")).DetectAsync("windows", default));
            Assert.Empty(await Detector(home: Home("malformed", "8.x"), cache: At("missing")).DetectAsync("windows", default));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => detector.DetectAsync("windows", new(true)));
        }
        finally { Directory.Delete(alias); }
    }

    [Fact]
    public async Task MixedScriptsAndRecordedTranscriptsNeverLaunchOrOverrideTheCompiler()
    {
        var cli = Home("cli", "8.4");
        var cache = Home(Cache, "8.5");
        var settings = Write(@"scope\settings.gradle.kts", """
            include(":app", "lib")
            include(computed())
            include("../escape")
            """);
        var build = Write(@"scope\build.gradle.kts", """
            exec { commandLine("never-run") }
            // languageVersion = JavaLanguageVersion.of(25)
            """);
        Write(@"scope\" + Wrapper, Url);
        Write(@"scope\gradle.properties", "org.gradle.java.home=" + At("jdk21").Replace('\\', '/'));
        Write(@"scope\.sdkmanrc", "gradle=8.4");
        var child = Write(@"scope\app\build.gradle", """
            java { toolchain { languageVersion = JavaLanguageVersion.of(17) } }
            dependencies {
                implementation 'private:demo:1.0'
                api("example:dynamic:1.+")
                testImplementation(libs.junit)
            }
            """);
        Write(@"scope\app\gradle.lockfile", "private:demo:1.1=compileClasspath, runtimeClasspath\nonly:lock:2.0=testRuntimeClasspath");
        Write(@"scope\app\src\main\java\module-info.java", "module demo { requires java.sql; }");
        Write(@"scope\app\web\package.json", "{}");
        Write(@"scope\build\build.gradle", "");
        Write(@"scope\ignored\build.gradle", "");
        Write(@"scope\.gradle\build.gradle", "");
        Write(@"scope\app\transcripts.txt", "0 Gradle 8.5 JVM 21\n1 daemon failed\nTimeout\nMalformed\nCancelled");
        var spy = new RejectingProcess();
        var entry = DotNetDiscovery.CreateRegistry(() => [], spy, p => p, gradle: Detector(Path.Combine(cli, "bin"))).Find("gradlew")!;
        Assert.Contains("settings.gradle.kts", entry.ProjectMarkers);
        InstallationObservation Java(int feature) => new(new("windows", "java", At("jdk" + feature)), $"{feature}.0.1", At("jdk" + feature), "metadata")
            { Java = new(true, "Oracle", "hotspot") };
        var java = TechnologyRegistry.BuiltIn.Find("java")! with { Detector = new FixtureDetector([Java(17), Java(21)]) };
        var db = At("test.db");
        var handler = new RecordedHandler();
        using var client = new HttpClient(handler);
        var scan = new DesktopScan(new([entry, java]), new ProjectDiscovery(), new SqliteScanStore(db), new(new ReleaseSource(client)));
        var scope = new ScanSettings(false, [At("scope"), At(@"scope\app")], [At(@"scope\ignored")], [build]);
        await scan.RefreshAsync(scope, progress, default);
        var restored = (await new SqliteScanStore(db).LoadLatestDesktopAsync(default))!;
        Assert.Empty(handler.Requests);
        Assert.Equal(0, spy.Calls);
        var results = restored.Desktop!.Projects;
        Assert.Equal(3, results.Count);
        Assert.Single(results, r => r.Project.Node != null);
        var rootProject = Assert.Single(results, r => r.Project.ProjectPath == settings).Project.Gradle!;
        Assert.Equal(2, rootProject.Files.Count);
        Assert.Equal([":app", ":lib"], rootProject.Includes);
        Assert.Contains("Dynamic include unresolved.", rootProject.Issues);
        Assert.Empty(rootProject.Compilers);
        var app = results.Single(r => r.Project.ProjectPath == child);
        var g = app.Project.Gradle!;
        Assert.Equal(settings, g.IncludedBy);
        Assert.Equal("8.4", g.SdkmanHint);
        Assert.Equal(cache, app.Match.Link!.InstallationId.CanonicalLocation);
        Assert.Equal("8.4", restored.Observations.Single(o => o.Source == GradleVersion.FirstPath).Version);
        Assert.Equal(SdkMatchStatus.Confirmed, app.GradleRuntime!.Status);
        Assert.Equal(21, g.RuntimeFeature);
        Assert.Equal(At("jdk17"), app.GradleCompiler!.Link!.InstallationId.CanonicalLocation);
        Assert.Single(app.Project.Java!.Modules);
        Assert.Equal(3, g.Dependencies.Count(d => d.Locked));
        Assert.Contains(g.Dependencies, d => d is { Locked: false, Version: "1.0", Configuration: "implementation" });
        Assert.Equal(2, g.Dependencies.Count(d => d.Version == null));
        Assert.True(g.Allows("8.5"));
        Assert.False(g.Allows("8.6"));
        Assert.DoesNotContain(restored.Desktop.Releases!.Rows, r => r.Key.Source == "nuget");
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => scan.RefreshAsync(scope, progress, new(true)));
        Assert.Equal(restored.CompletedAt, (await scan.RestoreAsync(default))!.CompletedAt);
        var partial = await Discover(ScanSettings.ForFolder(At("other")), app);
        Assert.Single(partial.Stale);
        Assert.Empty(UpdateImpact.Reverse(partial.Stale));
    }

    [Theory]
    [InlineData("https://user:secret@private/gradle-8.5-bin.zip")]
    [InlineData("https://services.gradle.org/distributions/gradle-8.+-bin.zip")]
    [InlineData("https://services.gradle.org/distributions/gradle-8.5-rc-1-bin.zip")]
    [InlineData("https://services.gradle.org/distributions/gradle-8.5-bin.zip\ndistributionUrl=secret")]
    public async Task UnsupportedWrapperNeverFallsBackToPathOrStoresRawData(string url)
    {
        var path = Write(@"scope\build.gradle", "languageVersion = JavaLanguageVersion.of(compute())");
        Write(@"scope\" + Wrapper, "distributionUrl=" + url);
        Write(@"scope\gradle.properties", @"org.gradle.java.home=C:\..\secret");
        Write(".sdkmanrc", "gradle=8.5");
        var project = Assert.Single((await Discover(new(false, [], [], [path]))).Projects);
        var result = GradleMatcher.Resolve(project, "windows", await Detector(Path.Combine(Home("cli", "8.5"), "bin")).DetectAsync("windows", default), default);
        Assert.Empty(result.Match.Candidates);
        Assert.Null(result.Match.Link);
        Assert.Null(project.Gradle!.SdkmanHint);
        Assert.Null(project.Gradle.Allows("8.5"));
        Assert.DoesNotContain("secret", JsonSerializer.Serialize(result));
    }

    [Fact]
    public async Task BlockedOversizedAndMalformedFilesAndJunctionStayUnresolved()
    {
        Write(@"scope\build.gradle", new string('a', 300000));
        var locked = Write(@"scope\" + Wrapper, Url);
        Write(@"scope\gradle.lockfile", "malformed");
        Write(@"scope\.sdkmanrc", "gradle=8.5\ngradle=8.4");
        Write(@"other\build.gradle", "");
        var link = At(@"scope\linked");
        CreateJunction(link, At("other"));
        try
        {
            using var handle = File.Open(locked, FileMode.Open, FileAccess.Read, FileShare.None);
            var found = await Discover(ScanSettings.ForFolder(At("scope")));
            Assert.Single(found.Skipped);
            var gradle = Assert.Single(found.Projects).Gradle!;
            Assert.True(gradle.UnknownWrapper);
            Assert.True(gradle.UnknownCompiler);
            Assert.Null(gradle.SdkmanHint);
            Assert.Contains("Malformed Gradle lock entry.", gradle.Issues);
        }
        finally { Directory.Delete(link); }
    }

    [Fact]
    public async Task ConflictingChildPinsAndOversizedLockLinesDoNotSelectTools()
    {
        Write(@"project\settings.gradle", "include ':child'");
        Write(@"project\" + Wrapper, Url);
        Write(@"project\child\" + Wrapper, Url.Replace("8.5", "8.4"));
        Write(@"project\child\build.gradle.kts", """
            java { toolchain {
                languageVersion.set(JavaLanguageVersion.of(17))
                languageVersion.set(JavaLanguageVersion.of(21))
            } }
            """);
        Write(@"project\child\gradle.lockfile", "a:b:1=" + new string('x', 10000) + "\na:c:2=runtimeClasspath");
        var projects = (await Discover(ScanSettings.ForFolder(At("project")))).Projects;
        var child = projects.Single(p => p.Gradle?.IncludedBy != null);
        Assert.Equal([17, 21], child.Gradle!.Compilers);
        Assert.Equal("a:c", Assert.Single(child.Gradle.Dependencies).Module);
        var result = GradleMatcher.Resolve(child, "windows",
            [new(new("windows", "gradle", At("cache")), "8.4", At("cache"), GradleVersion.Cache + "bin")], default);
        Assert.Null(result.Match.Link);
        Assert.Equal(SdkMatchStatus.Ambiguous, result.GradleCompiler!.Status);
        Assert.Null(child.Gradle.Allows("8.4"));
    }

    [Fact]
    public async Task ExactTypeAndVersionRequiredAndAmbiguityPreserved()
    {
        Write(@"scope\settings.gradle", "");
        Write(@"scope\" + Wrapper, Url);
        var p = Assert.Single((await Discover(ScanSettings.ForFolder(At("scope")))).Projects);
        InstallationObservation Row(string path, string type, string version = "8.5") =>
            new(new("windows", "gradle", At(path)), version, At(path), GradleVersion.Cache + type);
        SdkMatch Match(params InstallationObservation[] rows) => GradleMatcher.Resolve(p, "windows", rows, default).Match;
        Assert.Empty(Match(Row("a", "all"), Row("b", "bin", "8.5.0")).Candidates);
        Assert.Null(Match(Row("a", "bin"), Row("a", "bin", "8.4")).Link);
        var ambiguous = Match(Row("a", "bin"), Row("b", "bin"));
        Assert.Null(ambiguous.Link);
        Assert.Equal(2, UpdateImpact.Reverse([new(p, ambiguous)]).Count);
        Assert.Equal(SdkMatchStatus.Inferred, Match(Row("a", "bin")).Status);
    }

    [Theory]
    [InlineData("8.4", 21, false, true)]
    [InlineData("8.5", 21, true, true)]
    [InlineData("8.7", 22, false, true)]
    [InlineData("9.0.0", 16, false, true)]
    [InlineData("9.9.4", 28, null, null)]
    public void RunAndCompileHaveDifferentBoundaries(string version, int java, bool? run, bool? compile)
    {
        Assert.Equal(run, GradleVersion.Supports(version, java, false));
        Assert.Equal(compile, GradleVersion.Supports(version, java, true));
    }

    [Fact]
    public async Task CurrentOnlyFeedChecksEachOwnerAndRetainsTimestamp()
    {
        var handler = new RecordedHandler();
        using var http = new HttpClient(handler);
        var source = new ReleaseSource(http);
        var checks = new ReleaseChecks(source);
        var online = ScanSettings.InventoryOnly with { OnlineChecks = true };
        ProjectResult Owner(string name, string? version, int jdk) => GradleMatcher.Resolve(
            new ProjectManifest(At(name), [], null, null)
            {
                Gradle = new([], [], version, "bin", false, null, null, [jdk], false, [], [])
            }, "windows", [], default);
        ProjectResult[] owners = [Owner("allowed", "9.9.4", 17), Owner("excluded", "8.5", 17),
            Owner("unknown", null, 28), Owner("stale", "8.5", 17) with { Stale = true }];
        Assert.Empty(await source.FetchAsync(GradleVersion.Current with { Channel = "rc" }, default));
        Assert.Empty(await source.FetchAsync(GradleVersion.Current with { Name = "private" }, default));
        var preview = new InstallationObservation(new("windows", "gradle", At("rc")), "9.10.0-rc-1", At("rc"), "test");
        var disabled = await checks.CheckAsync(ScanSettings.InventoryOnly, [], owners, null, default);
        Assert.Empty(handler.Requests);
        var report = await checks.CheckAsync(online, [preview], owners, disabled, default);
        Assert.Equal("https://services.gradle.org/versions/current", Assert.Single(handler.Requests).AbsoluteUri);
        Assert.Equal(4, report.Rows.Count);
        Assert.Equal(VersionStatus.Prerelease, report.Rows[0].Verdict.Status);
        Assert.StartsWith("Allowed", report.Rows[1].Impact);
        Assert.Equal("9.9.4", report.Rows[1].Verdict.Compatible);
        Assert.StartsWith("Incompatible", report.Rows[2].Impact);
        Assert.Null(report.Rows[2].Verdict.Compatible);
        Assert.StartsWith("Unknown", report.Rows[3].Impact);
        handler.Json = Recorded.Replace("9.9.4", "9.10.0-rc-1");
        Assert.Empty(await source.FetchAsync(GradleVersion.Current, default));
        handler.Json = Recorded.Replace("false", "true");
        Assert.Empty(await source.FetchAsync(GradleVersion.Current, default));
        handler.Offline = true;
        var offline = await checks.CheckAsync(online, [], owners, report, default);
        Assert.All(offline.Rows, row =>
        {
            Assert.Equal("Offline · cached", row.Origin);
            Assert.Equal(report.Cache.Single().CheckedAt, row.CheckedAt);
        });
        using var cancel = new CancellationTokenSource();
        handler.Cancel = cancel;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => checks.CheckAsync(online, [], owners, report, cancel.Token));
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
            throw new InvalidOperationException("A Gradle scan must not launch inspected tools.");
        }
    }

    private sealed class FixtureDetector(IReadOnlyList<InstallationObservation> observations) : IInstallationDetector
    {
        public Task<IReadOnlyList<InstallationObservation>> DetectAsync(string environmentId, CancellationToken cancellationToken) => Task.FromResult(observations);
    }

    private sealed class RecordedHandler : HttpMessageHandler
    {
        public List<Uri> Requests { get; } = [];
        public string Json = Recorded;
        public bool Offline { get; set; }
        public CancellationTokenSource? Cancel { get; set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request.RequestUri!);
            Cancel?.Cancel();
            cancellationToken.ThrowIfCancellationRequested();
            if (Offline) throw new HttpRequestException("offline");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Json, Encoding.UTF8) });
        }
    }
}
