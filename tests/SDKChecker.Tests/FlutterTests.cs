using System.Diagnostics;
using System.Text.Json;
using SDKChecker.Core;
using SDKChecker.Infrastructure;
using SDKChecker.Infrastructure.Dart;
using SDKChecker.Infrastructure.DotNet;
using SDKChecker.Infrastructure.Storage;
using Xunit;

namespace SDKChecker.Tests;

public sealed class FlutterTests : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("SDKChecker-flutter-");
    private readonly Dictionary<string, string> env = [];
    private static readonly string Hash = new('a', 40);
    private const string App = "environment:\n  sdk: ^3.4.0\n  flutter: '>=3.22.0'\ndependencies:\n  flutter:\n    sdk: flutter";
    private string At(string path) => Path.GetFullPath(Path.Combine(root.FullName, path));
    public void Dispose() => root.Delete(true);

    private string Write(string path, string content)
    {
        var file = At(path);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, content);
        return file;
    }

    private string Sdk(string path, string version = "3.22.2", string channel = "stable")
    {
        Directory.CreateDirectory(At(path + "/packages/flutter_tools"));
        Write(path + "/bin/flutter.bat", "never run");
        Write(path + "/bin/cache/dart-sdk/bin/dart.exe", "x64");
        Write(path + "/bin/cache/dart-sdk/version", "3.4.3");
        Write(path + "/bin/cache/flutter.version.json", JsonSerializer.Serialize(new
            { frameworkVersion = version, channel, frameworkRevision = Hash, dartSdkVersion = "3.4.3" }));
        return At(path);
    }

    private FlutterDetector Detector() => new(env.GetValueOrDefault, file => (File.ReadAllText(file), null));

    [Fact]
    public async Task ScopedFvmAndStandaloneLinksSurviveRestart()
    {
        var home = Sdk("versions/3.22.2");
        env["FVM_CACHE_PATH"] = At("versions");
        env["FLUTTER_ROOT"] = home.ToUpperInvariant();
        env["PATH"] = Sdk("global", "3.24.1") + @"\bin";
        env["DART_SDK"] = At("plain");
        Write("plain/bin/dart.exe", "x64");
        Write("plain/version", "3.3.0");
        Write("scope/.fvmrc", """{"flutter":"3.24.1"}""");
        Write("scope/sub/.fvmrc", """{"flutter":"3.22.2"}""");
        var pin = Write("scope/sub/app/pubspec.yaml", App);
        Write("scope/sub/app/pubspec.lock", "packages:\n  flutter:\n    description: flutter\n    source: sdk\n    version: '0.0.0'");
        Write("scope/plain/pubspec.yaml", "environment:\n  sdk: 3.3.0\n  flutter: '>=3.22.0'");
        Write("scope/plain/.metadata", "hint only");
        var process = new Reject();
        var registry = DotNetDiscovery.CreateRegistry(() => [], process, p => p,
            dart: new DartDetector(env.GetValueOrDefault, file => (File.ReadAllText(file), null)), flutter: Detector());
        var db = At("scan.db");
        var http = new Recorded();
        var scan = new DesktopScan(new([registry.Find("dart")!, registry.Find("flutter.bat")!]),
            new ProjectDiscovery(), new SqliteScanStore(db), new(new ReleaseSource(new HttpClient(http))));
        var settings = new ScanSettings(false, [At("scope"), At("scope/sub")], [], [pin]);
        await scan.RefreshAsync(settings, new Progress<string>(), default);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => scan.RefreshAsync(settings, new Progress<string>(), new(true)));
        var saved = (await new SqliteScanStore(db).LoadLatestDesktopAsync(default))!;
        Assert.Equal(5, Inventory.FromObservations(saved.Observations).Count);
        Assert.Equal(3, saved.ProjectLinks.Count);
        var app = Assert.Single(saved.Desktop!.Projects, p => p.Project.ProjectPath == pin);
        Assert.Equal(home, app.Match.Link!.InstallationId.CanonicalLocation, true);
        Assert.Contains(At("global"), app.Match.Evidence);
        Assert.Equal(At("versions/3.22.2/bin/cache/dart-sdk"), app.BundledDart!.Link!.InstallationId.CanonicalLocation, true);
        Assert.Contains(saved.Observations, o => o.Flutter is { Fvm: true, Channel: "stable" } f && f.Revision == Hash);
        Assert.Contains(saved.Observations, o => o.Flutter is { FirstOnPath: true, PathOrder: 1 });
        Assert.Equal(2, app.Project.Dart!.Packages.Length);
        Assert.All(app.Project.Dart.Packages, p => Assert.Contains("bundled", p.Source));
        Assert.Contains(saved.Desktop.Projects, p => p.Match.Link?.InstallationId.CanonicalLocation == At("plain"));
        Assert.Equal(0, process.Calls + http.Calls);
    }

    [Theory]
    [InlineData("stable", "3.22.2", "missing")]
    [InlineData("stable", "3.22.2", "conflict")]
    [InlineData("stable", "3.22.2", "oversize")]
    [InlineData("beta", "3.22.2", "channel")]
    [InlineData("stable", "3.22.2-dev", "preview")]
    [InlineData("stable", "3.22.2", "flavors")]
    [InlineData("stable", "3.22.2", "mutable")]
    [InlineData("stable", "3.22.2", "malformed")]
    public async Task UnverifiedSelectionNeverLinks(string channel, string version, string scenario)
    {
        env["FLUTTER_HOME"] = Sdk("sdk", version, channel);
        Write("shim/flutter.cmd", "never run");
        env["PATH"] = At("shim") + ";" + At("sdk/bin");
        const string cache = "sdk/bin/cache/flutter.version.json";
        switch (scenario)
        {
            case "missing": File.Delete(At(cache)); break;
            case "oversize": Write(cache, new string('x', 600000)); break;
            case "conflict": Write("sdk/bin/cache/dart-sdk/version", "3.5.0"); break;
            case "flavors": Write("scope/.fvmrc", """{"flavors":{"dev":"3.22.2"}}"""); break;
            case "mutable": Write("scope/.fvmrc", """{"flutter":"stable"}"""); break;
            case "malformed": Write("scope/.fvmrc", "{"); break;
        }
        Write("scope/pubspec.yaml", App);
        var rows = await Detector().DetectAsync("windows", default);
        Assert.DoesNotContain(rows, o => o.Flutter?.FirstOnPath == true);
        Assert.Equal(2, Inventory.FromObservations(rows).Count);
        var found = await new ProjectDiscovery().DiscoverAsync(ScanSettings.ForFolder(At("scope")), [], new Progress<string>(), default);
        var p = Assert.Single(found.Projects);
        Assert.Null(p.Dart!.Resolve(p, rows, "windows").Match.Link);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Detector().DetectAsync("windows", new(true)));
    }

    [Theory]
    [InlineData("^3.4.0", "3.19.0", false)]
    [InlineData("^3.4.0", "3.22.2", true)]
    [InlineData("^3.4.0", "3.30.0", null)]
    [InlineData(">=3.9.0 <4.0.0", "3.30.0", false)]
    public void RootLanguageControlsUpperBound(string language, string version, bool? expected) =>
        Assert.Equal(expected, new FlutterConstraint(">=3.22.0 <3.30.0", language).Allows(version));

    [Fact]
    public async Task StableArchiveRequiresKnownRevisionAndChecksPairedDart()
    {
        env["FLUTTER_HOME"] = Sdk("sdk");
        var rows = await Detector().DetectAsync("windows", default);
        Write("scope/pubspec.yaml", App);
        var found = await new ProjectDiscovery().DiscoverAsync(ScanSettings.ForFolder(At("scope")), [], new Progress<string>(), default);
        var p = Assert.Single(found.Projects);
        var result = p.Dart!.Resolve(p, rows, "windows");
        var http = new Recorded();
        var checks = new ReleaseChecks(new ReleaseSource(new HttpClient(http)));
        var settings = ScanSettings.InventoryOnly with { OnlineChecks = true };
        var report = await checks.CheckAsync(settings, rows, [result], null, default);
        Assert.Equal(1, http.Calls);
        var proposal = Assert.Single(report.Rows, r => r.ProjectPath != null);
        Assert.Equal("3.40.0", proposal.Verdict.LatestStable);
        Assert.Equal("3.24.0", proposal.Verdict.Compatible);
        Assert.Contains("Incompatible", proposal.Impact);
        Assert.Contains("4.0.0", proposal.Origin);
        http.Fail = true;
        var offline = await checks.CheckAsync(settings, rows, [result], report, default);
        Assert.Contains(offline.Rows, r => r.CheckedAt == proposal.CheckedAt && r.Origin.Contains("Offline"));
        var custom = rows.Select(r => r.Flutter == null ? r : r with { Flutter = r.Flutter with { Revision = new('b', 40) } }).ToArray();
        var unknown = await checks.CheckAsync(ScanSettings.InventoryOnly, custom, [result], report, default);
        Assert.Contains(unknown.Rows, r => r.ProjectPath != null && r.Impact!.StartsWith("Unknown"));
        var target = new WinGetTarget(proposal.Target!, "fake", "fake", "fake", "1", "2", true, false);
        Assert.Null(await new UpdateExecution(null!, null!).ExecuteAsync(target, true, default));
    }

    [Fact]
    public async Task FvmTreeSkippedEvenForPinnedDescendantAndExplicitRoot()
    {
        var target = At("outside");
        Write("outside/pubspec.yaml", App);
        Write("scope/pubspec.yaml", App);
        Directory.CreateDirectory(At("scope/.fvm"));
        var link = At("scope/.fvm/flutter_sdk");
        var start = new ProcessStartInfo("powershell.exe")
        {
            UseShellExecute = false, CreateNoWindow = true,
            ArgumentList = { "-NoProfile", "-NonInteractive", "-Command",
                "$ErrorActionPreference='Stop'; $null=New-Item -ItemType Junction -Path $env:TEST_LINK -Target $env:TEST_ROOT" }
        };
        start.Environment["TEST_LINK"] = link;
        start.Environment["TEST_ROOT"] = target;
        using var process = Process.Start(start)!;
        await process.WaitForExitAsync();
        Assert.Equal(0, process.ExitCode);
        try
        {
            var found = await new ProjectDiscovery().DiscoverAsync(new(false, [At("scope"), link], [],
                [Path.Combine(link, "pubspec.yaml")]), [], new Progress<string>(), default);
            Assert.Equal(At("scope/pubspec.yaml"), Assert.Single(found.Projects).ProjectPath);
            Assert.Equal(2, found.Skipped.Count);
            Assert.All(found.Skipped, s => Assert.Contains("FVM directory excluded", s));
        }
        finally { Directory.Delete(link); }
    }

    [Fact]
    public async Task SameVersionHomesRemainCandidatesWithoutScopedPin()
    {
        env["PATH"] = Sdk("one") + @"\bin";
        env["FLUTTER_ROOT"] = Sdk("two");
        Write(".fvmrc", """{"flutter":"3.22.2"}""");
        Write("scope/pubspec.yaml", App);
        Write("scope/excluded/pubspec.yaml", App);
        var found = await new ProjectDiscovery().DiscoverAsync(new(false, [At("scope")], [At("scope/excluded")], []),
            [], new Progress<string>(), default);
        var p = Assert.Single(found.Projects);
        var detector = Detector();
        var rows = (await detector.DetectAsync("windows", default)).Concat(await detector.DetectAsync("other", default));
        var result = p.Dart!.Resolve(p, rows, "windows");
        Assert.Null(p.Dart.Flutter!.Pin);
        Assert.Equal(SdkMatchStatus.Ambiguous, result.Match.Status);
        Assert.Equal(2, result.Match.Candidates.Count);
        Assert.Null(result.Match.Link);
        Assert.Empty(UpdateImpact.Reverse([result with { Stale = true }]));
    }

    private sealed class Reject : IDotNetProcess
    {
        public int Calls;
        public Task<ListingResult> ListAsync(string executable, string argument, CancellationToken token)
        {
            Calls++;
            throw new InvalidOperationException();
        }
    }

    private sealed class Recorded : HttpMessageHandler
    {
        public bool Fail;
        public int Calls;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Calls++;
            Assert.Equal("https://storage.googleapis.com/flutter_infra_release/releases/releases_windows.json", request.RequestUri!.AbsoluteUri);
            if (Fail) throw new HttpRequestException();
            object Pair(string version, string dart, string channel = "stable") => new
            {
                version, dart_sdk_version = dart, channel, hash = Hash, archive = $"stable/windows/flutter_windows_{version}-stable.zip"
            };
            var releases = new[] { Pair("3.22.2", "3.4.3"), Pair("3.24.0", "3.5.0"), Pair("3.40.0", "4.0.0"),
                Pair("4.0.0", "4.1.0", "beta"), Pair("5.0.0-dev", "5.0.0") };
            return Task.FromResult(new HttpResponseMessage { Content = new StringContent(JsonSerializer.Serialize(new { releases })) });
        }
    }
}
