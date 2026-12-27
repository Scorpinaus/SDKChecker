using System.Text.Json;
using SDKChecker.Core;
using SDKChecker.Infrastructure;
using SDKChecker.Infrastructure.Dart;
using SDKChecker.Infrastructure.DotNet;
using SDKChecker.Infrastructure.Storage;
using Xunit;

namespace SDKChecker.Tests;

public sealed class DartTests : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("SDKChecker-dart-");
    private readonly Dictionary<string, string> env = [];
    private string At(string path) => Path.Combine(root.FullName, path);
    public void Dispose() => root.Delete(true);

    private string Write(string path, string text)
    {
        var file = At(path);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, text);
        return file;
    }

    private string Home(string path, string version, string arch = "x64")
    {
        Write(path + "/bin/dart.exe", arch);
        Write(path + "/version", version);
        return Path.GetFullPath(At(path));
    }

    private DartDetector Detector() => new(env.GetValueOrDefault, exe => (File.ReadAllText(exe), null));

    [Fact]
    public async Task SharedResolutionAndLocalEvidenceSurviveRestart()
    {
        env["DART_SDK"] = Home("standalone", "3.3.4");
        var bundle = Home("fvm/versions/stable/bin/cache/dart-sdk", "3.4.2");
        env["FLUTTER_ROOT"] = At(@"fvm\versions\stable");
        env["PATH"] = Path.Combine(bundle, "bin");
        Write("scope/pubspec.yaml", "name: root\nworkspace:\n  - a\n  - b");
        var pin = Write("scope/a/pubspec.yaml", """
            name: a
            version: 1.1.0
            resolution: workspace
            environment:
              sdk: ^3.3.0
            dependencies:
              local: ^1.0.0
            dev_dependencies:
              extra: any
            dependency_overrides:
              local:
                git: https://secret@example.org
            """);
        Write("scope/b/pubspec.yaml", "name: b\nresolution: workspace\nenvironment:\n  sdk: '>=3.4.0 <4.0.0'");
        Write("scope/pubspec.lock", "packages:\n  local:\n    source: hosted\n    version: '1.2.0'");
        Write("scope/.dart_tool/package_config.json", """
            {"configVersion":2,"packages":[{"name":"a","rootUri":"../a/"},
            {"name":"cache","rootUri":"file:///C:/secret"},{"name":"a","rootUri":"../%2e%2e/a"}]}
            """);
        var spy = new Reject();
        var registry = DotNetDiscovery.CreateRegistry(() => [], spy, p => p, dart: Detector());
        var db = At("scan.db");
        var http = new Recorded();
        var scan = new DesktopScan(new([registry.Find("dart.exe")!]), new ProjectDiscovery(), new SqliteScanStore(db),
            new(new ReleaseSource(new HttpClient(http))));
        var settings = new ScanSettings(false, [At("scope"), At(@"scope\a")], [], [pin]);
        await scan.RefreshAsync(settings, new Progress<string>(), default);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => scan.RefreshAsync(settings, new Progress<string>(), new(true)));
        var saved = (await new SqliteScanStore(db).LoadLatestDesktopAsync(default))!;
        Assert.Equal(2, Inventory.FromObservations(saved.Observations).Count);
        Assert.Contains(saved.Observations, o => o.Dart is { Fvm: true, FirstOnPath: true, PathOrder: 1 });
        var owners = saved.Desktop!.Projects;
        Assert.Equal(3, owners.Count);
        Assert.All(owners, o =>
        {
            Assert.Equal(bundle, o.Match.Link!.InstallationId.CanonicalLocation);
            Assert.False(o.Project.Dart!.Allows("4.0.0"));
        });
        var packages = owners.SelectMany(o => o.Project.Dart!.Packages).ToArray();
        Assert.Equal(3, packages.Count(p => p.Evidence.StartsWith("Declared")));
        Assert.Equal("1.2.0", Assert.Single(packages, p => p.Evidence.StartsWith("Locked")).Value);
        Assert.Equal("1.1.0", Assert.Single(packages, p => p.Evidence.Contains("observed")).Value);
        Assert.Equal(2, packages.Count(p => p.Evidence == "Mapped · unverified"));
        Assert.DoesNotContain("secret", JsonSerializer.Serialize(saved.Desktop));
        Assert.Equal(0, spy.Calls + http.Calls);
    }

    [Fact]
    public async Task ShimShadowsEqualHomesAndMalformedMetadataIsRejected()
    {
        Write("shim/dart.cmd", "never run");
        var one = Home("one", "3.4.2");
        env["ChocolateyInstall"] = At("choco");
        Home("choco/lib/dart-sdk/tools/dart-sdk", "3.4.2");
        env["PATH"] = string.Join(';', At("shim"), Path.Combine(one, "bin"), Path.Combine(one, "bin"),
            Home("bad", "3.4.2", "fake") + @"\bin", Home("dev", "3.5.0-1.0.dev") + @"\bin", Home("invalid", "3.x") + @"\bin");
        var warnings = new List<string>();
        var rows = await Detector().DetectAsync("windows", default, warnings.Add);
        Assert.Contains(warnings, w => w.Contains("unverified launcher"));
        Assert.DoesNotContain(rows, o => o.Source.StartsWith("First"));
        Assert.Equal(3, Inventory.FromObservations(rows).Count);
        var dart = new DartProject("owner", null, "^3.3.0", null, ["^3.3.0"], false, false, [], []);
        var project = new ProjectManifest("pubspec.yaml", [], null, null) { Dart = dart };
        var result = dart.Resolve(project, rows.Concat(await Detector().DetectAsync("other", default)), "windows");
        Assert.Equal(SdkMatchStatus.Ambiguous, result.Match.Status);
        Assert.Equal(2, result.Match.Candidates.Count);
        Assert.Null(result.Match.Link);
        Assert.Empty(UpdateImpact.Reverse([result with { Stale = true }]));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Detector().DetectAsync("windows", new(true)));
    }

    [Fact]
    public async Task UnsafeOrIncompleteInputsStayUnresolved()
    {
        Write("scope/pubspec.yaml", "workspace: [../escape, omitted]");
        Write("scope/omitted/pubspec.yaml", "resolution: workspace");
        Write("scope/large/pubspec.yaml", new string('x', 530000));
        Write("scope/bomb/pubspec.yaml", "a: &a [*a,*a]\nenvironment:\n  sdk: any");
        Write("scope/.dart_tool/pubspec.yaml", "name: generated");
        Write("scope/nested/pubspec.yaml", "resolution: workspace\nenvironment:\n  sdk: any");
        var found = await new ProjectDiscovery().DiscoverAsync(new(false, [At("scope")], [At(@"scope\omitted")], []),
            [], new Progress<string>(), default);
        Assert.Equal(4, found.Projects.Count);
        Assert.All(found.Projects, p => Assert.Null(p.Dart!.Allows("3.4.2")));
    }

    [Fact]
    public async Task FlutterOwnerCannotUseNewerStandaloneAndPeFallbackIsReadOnly()
    {
        env["FVM_CACHE_PATH"] = At("custom");
        Home("custom/v1/bin/cache/dart-sdk", "3.3.4");
        env["DART_HOME"] = At("standalone");
        Write("standalone/bin/dart.exe", "x64");
        Write("scope/pubspec.yaml", "environment:\n  sdk: ^3.4.0\ndependencies:\n  flutter:\n    sdk: flutter");
        var found = await new ProjectDiscovery().DiscoverAsync(ScanSettings.ForFolder(At("scope")), [], new Progress<string>(), default);
        var project = Assert.Single(found.Projects);
        var detector = new DartDetector(env.GetValueOrDefault, _ => ("x64", "3.4.2"));
        var rows = await detector.DetectAsync("windows", default);
        Assert.Contains(rows, o => o.Dart?.Fvm == true);
        Assert.Contains(rows, o => o.Dart?.FlutterHome == null && o.Version == "3.4.2");
        var result = project.Dart!.Resolve(project, rows, "windows");
        Assert.True(project.Dart.BundleOnly);
        Assert.Empty(result.Match.Candidates);
        var report = await new ReleaseChecks(new ReleaseSource(new HttpClient(new Recorded()))).CheckAsync(
            ScanSettings.InventoryOnly with { OnlineChecks = true }, rows, [result], null, default);
        Assert.Null(Assert.Single(report.Rows, r => r.ProjectPath != null).Verdict.LatestStable);
    }

    [Theory]
    [InlineData("^0.2.1", "0.3.0", false)]
    [InlineData("^0.0.1", "0.0.2", true)]
    [InlineData("3.4.2", "3.4.2", true)]
    [InlineData(">=3.4.0 <4.0.0", "4.0.0", false)]
    [InlineData(">= 3.4.0 <= 4.0.0", "4.0.0", true)]
    [InlineData("^3.4", "3.4.2", null)]
    public void PubRules(string rule, string version, bool? expected) =>
        Assert.Equal(expected, DartProject.Accepts(rule, version));

    [Fact]
    public async Task ArchiveIsStableStandaloneOnlyAndReusesOfflineTimestamp()
    {
        env["DART_SDK"] = Home("standalone", "3.3.4");
        env["FLUTTER_ROOT"] = At("flutter");
        Home("flutter/bin/cache/dart-sdk", "3.4.2", "arm64");
        var rows = await Detector().DetectAsync("windows", default);
        var http = new Recorded();
        var source = new ReleaseSource(new HttpClient(http));
        var checks = new ReleaseChecks(source);
        var settings = ScanSettings.InventoryOnly with { OnlineChecks = true };
        Assert.Empty(await source.FetchAsync(new("dart", "private"), default));
        var report = await checks.CheckAsync(settings, rows, [], null, default);
        Assert.Equal(2, http.Calls);
        var cache = Assert.Single(report.Cache);
        Assert.Equal("3.5.0", Assert.Single(cache.Versions));
        Assert.Contains(report.Rows, r => r.Origin.Contains("Flutter") && r.Verdict.LatestStable == null);
        http.Fail = true;
        var offline = await checks.CheckAsync(settings, rows, [], report, default);
        Assert.Contains(offline.Rows, r => r.CheckedAt == cache.CheckedAt && r.Origin.Contains("Offline"));
        var target = new WinGetTarget(rows[0].Id, "fake", "fake", "fake", "1", "2", true, false);
        Assert.Null(await new UpdateExecution(null!, null!).ExecuteAsync(target, true, default));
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
        public int Calls;
        public bool Fail;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Calls++;
            if (Fail) throw new HttpRequestException();
            const string name = "channels/stable/release/3.5.0/sdk/dartsdk-windows-x64-release.zip";
            Assert.Equal("https://storage.googleapis.com/" + (Calls == 1 ? "dart-archive/channels/stable/release/latest/VERSION"
                : "storage/v1/b/dart-archive/o/" + Uri.EscapeDataString(name) + "?fields=name"), request.RequestUri!.AbsoluteUri);
            return Task.FromResult(new HttpResponseMessage { Content = new StringContent(Calls == 1 ?
                """{"version":"3.5.0"}""" : JsonSerializer.Serialize(new { name })) });
        }
    }
}
