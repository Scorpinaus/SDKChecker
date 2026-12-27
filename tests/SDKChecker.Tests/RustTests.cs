using System.Text.Json;
using SDKChecker.Core;
using SDKChecker.Infrastructure;
using SDKChecker.Infrastructure.DotNet;
using SDKChecker.Infrastructure.Rust;
using SDKChecker.Infrastructure.Storage;
using Xunit;

namespace SDKChecker.Tests;

public sealed class RustTests : IDisposable
{
    private const string Host = "x86_64-pc-windows-msvc";
    private const string Other = "aarch64-pc-windows-msvc";
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("SDKChecker-rust-");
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

    private static string Manifest(string version, string host = Host) => $"""
        manifest-version = "2"
        [pkg.rustc]
        version = "{version} (123abcd 2024-03-21)"
        git_commit_hash = "123abcd123abcd"
        [pkg.rustc.target.{host}]
        available = true
        """;

    private string Home(string name, string version, string host = Host, string? arch = null)
    {
        var home = $@".rustup\toolchains\{name}-{host}";
        Write(home + @"\bin\rustc.exe", arch ?? (host == Host ? "x64" : "arm64"));
        Write(home + @"\bin\cargo.exe", arch ?? (host == Host ? "x64" : "arm64"));
        Write(home + @"\lib\rustlib\multirust-channel-manifest.toml", Manifest(version, host));
        return At(home);
    }

    private RustDetector Detector() => new(key => env.GetValueOrDefault(key), root.FullName, File.ReadAllText);

    [Fact]
    public async Task WorkspaceOverridesLocksAndMinimumSurviveRestart()
    {
        Home("1.77.0", "1.77.0");
        Home("1.74.0", "1.74.0");
        Home("1.77.0", "1.77.0", Other);
        Write(@"scope\Cargo.toml", """
            [workspace]
            members = [
              "a", "b"
            ]
            [workspace.package]
            rust-version = "1.75"
            [workspace.dependencies]
            lib = "1.0"
            """);
        var a = Write(@"scope\a\Cargo.toml", """
            [package]
            name = "a"
            rust-version.workspace = true
            [dependencies]
            lib = { workspace = true }
            [build-dependencies]
            local = { path = "../outside" }
            [dev-dependencies]
            remote = { git = "https://secret@example.invalid" }
            [target.'cfg(windows)'.dependencies]
            sys = "=2.0.0"
            """);
        Write(@"scope\b\Cargo.toml", "[package]\nname='b'");
        Write(@"scope\a\rust-toolchain.toml", "[toolchain]\nchannel='1.77.0'");
        Write(@"scope\Cargo.lock", string.Join("\n", new[] { "1.2.0", "2.0.0" }.Select(v => $"""
            [[package]]
            name = "lib"
            version = "{v}"
            source = "registry+https://github.com/rust-lang/crates.io-index"
            """)));
        void Override(string dir) => Write(@".rustup\settings.toml", $"""
            default_toolchain = "stable-{Host}"
            [overrides]
            '{At(dir)}' = "1.74.0-{Host}"
            """);
        Override("scope");
        var spy = new RejectingProcess();
        var entry = DotNetDiscovery.CreateRegistry(() => [], spy, p => p, rust: Detector()).Find("cargo")!;
        var db = At("scan.db");
        var http = new Recorded();
        var scan = new DesktopScan(new([entry]), new ProjectDiscovery(), new SqliteScanStore(db),
            new(new ReleaseSource(new HttpClient(http))));
        var scope = new ScanSettings(false, [At("scope"), At(@"scope\a")], [], [a]);
        async Task<ProjectResult> Refresh()
        {
            await scan.RefreshAsync(scope, new Progress<string>(), default);
            var saved = (await new SqliteScanStore(db).LoadLatestDesktopAsync(default))!;
            Assert.Equal(3, saved.Desktop!.Projects.Count);
            Assert.Equal(2, saved.Desktop.Projects.Single(p => p.Project.ProjectPath == At(@"scope\Cargo.toml")).Project.Rust!.Members.Count);
            Assert.All(saved.Observations, o => Assert.Equal("123abcd123abcd", o.Rust!.Commit));
            Assert.DoesNotContain("secret", JsonSerializer.Serialize(saved.Desktop));
            return saved.Desktop.Projects.Single(p => p.Project.ProjectPath == a);
        }
        var result = await Refresh();
        Assert.Equal(SdkMatchStatus.Inferred, result.Match.Status);
        Assert.EndsWith(Host, result.Match.Link!.InstallationId.CanonicalLocation);
        var rust = result.Project.Rust!;
        Assert.Equal("1.77.0", rust.Choice);
        Assert.Equal("1.75", rust.Minimum);
        Assert.Equal(At(@"scope\Cargo.toml"), rust.Workspace);
        Assert.Equal(new bool?[] { true, false }, rust.Dependencies.Where(d => d.Locked != null).Select(d => d.Satisfies));
        Assert.Contains(rust.Dependencies, d => d.Source == "git");
        Assert.Contains(rust.Dependencies, d => d.Source == "path");
        Assert.Contains(rust.Dependencies, d => d.Source.Contains("conditional"));
        env["RUSTUP_TOOLCHAIN"] = "1.74.0";
        Assert.Contains("below minimum", (await Refresh()).Match.Evidence);
        env.Clear();
        Override(@"scope\a");
        Assert.Contains("directory override", (await Refresh()).Match.Evidence);
        env["RUSTUP_TOOLCHAIN"] = "stable";
        Assert.Empty((await Refresh()).Match.Candidates);
        Assert.Equal(0, spy.Calls);
        Assert.Equal(0, http.Calls);
        var before = await scan.RestoreAsync(default);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => scan.RefreshAsync(scope, new Progress<string>(), new(true)));
        Assert.Equal(before!.CompletedAt, (await scan.RestoreAsync(default))!.CompletedAt);
    }

    [Fact]
    public async Task ProxiesAliasesHostsMalformedMetadataAndCancellation()
    {
        var home = Home("stable", "1.77.0");
        Home("stable", "1.77.0", Other);
        Home("beta", "1.78.0-beta", Other, "x64");
        Home("1.76.0", "1.x");
        Write(@".cargo\bin\rustc.exe", "proxy");
        Write(@".cargo\bin\cargo.exe", "proxy");
        env["PATH"] = $@"{At(@".cargo\bin")};{home}\bin";
        var detector = Detector();
        var rows = await detector.DetectAsync("windows", default);
        Assert.Equal(3, Inventory.FromObservations(rows).Count);
        Assert.Equal(6, Inventory.FromObservations(rows.Concat(await detector.DetectAsync("other", default))).Count);
        Assert.Contains(rows, r => r.Version == null);
        Assert.Contains(rows, r => r.Source.Contains("proxy"));
        Assert.Contains(rows, r => r.Source == "Later PATH");
        Assert.Null(RustMetadata.Compiler(Manifest("1.77.0"), Other, default).Version);
        Assert.Null(RustMetadata.Compiler("[pkg.rustc]", Host, default).Version);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => detector.DetectAsync("windows", new(true)));
    }

    [Fact]
    public async Task BoundariesExclusionsAndAmbiguity()
    {
        Write("rust-toolchain", "stable");
        Write(@"scope\Cargo.toml", "malformed");
        Write(@"scope\registry\src\Cargo.toml", "");
        Write(@"scope\target\Cargo.toml", "");
        Write(@"scope\excluded\Cargo.toml", "");
        Write(@"scope\big\Cargo.toml", new string('x', 524289));
        var settings = new ScanSettings(false, [At("scope")], [At(@"scope\excluded")], []);
        var found = await new ProjectDiscovery().DiscoverAsync(settings, [], new Progress<string>(), default);
        var project = Assert.Single(found.Projects);
        Assert.Null(project.Rust!.File);
        Assert.NotEmpty(project.Rust.Issues);
        Assert.Contains(found.Skipped, s => s.Contains("oversized"));
        Home("stable", "1.77.0");
        Home("stable", "1.77.0", Other);
        var rows = await Detector().DetectAsync("windows", default);
        var result = RustVersion.Resolve(project, new("stable", null, null, new Dictionary<string,string>()), rows, "windows", default);
        Assert.Equal(SdkMatchStatus.Ambiguous, result.Match.Status);
        Assert.Null(result.Match.Link);
        Assert.Equal(2, UpdateImpact.Reverse([result]).Count);
        Assert.Empty(UpdateImpact.Reverse([result with { Stale = true }]));
    }

    [Theory]
    [InlineData("^1.2", "1.9.0", true)]
    [InlineData("0.2", "0.3.0", false)]
    [InlineData("0.0.1", "0.0.2", false)]
    [InlineData("=1.2.3", "1.2.4", false)]
    [InlineData("=1.2.3", "1.2.3", true)]
    public void CargoRules(string rule, string version, bool expected) =>
        Assert.Equal(expected, RustVersion.Accepts(rule, version));

    [Fact]
    public async Task RecordedStableOnlyAndOfflineReuse()
    {
        Home("stable", "1.77.0");
        Home("nightly-2024-03-21", "1.78.0-nightly");
        var rows = await Detector().DetectAsync("windows", default);
        var handler = new Recorded();
        var source = new ReleaseSource(new HttpClient(handler));
        Assert.Empty(await source.FetchAsync(new("rust", "private"), default));
        var checks = new ReleaseChecks(source);
        var settings = ScanSettings.InventoryOnly with { OnlineChecks = true };
        var report = await checks.CheckAsync(settings, rows, [], null, default);
        Assert.Equal(1, handler.Calls);
        var cache = Assert.Single(report.Cache);
        Assert.Equal("1.78.0", Assert.Single(cache.Versions));
        Assert.Contains(report.Rows, r => r.Verdict.Status == VersionStatus.Outdated);
        Assert.Contains(report.Rows, r => r.Origin.Contains("Unsupported") && r.Verdict.LatestStable == null);
        handler.Fail = true;
        var offline = await checks.CheckAsync(settings, rows, [], report, default);
        Assert.Contains(offline.Rows, r => r.CheckedAt == cache.CheckedAt && r.Origin.Contains("Offline"));
        Assert.Null(ReleaseRules.Compare("rust", null, null, ["1.80.0-beta", "1.8"]).LatestStable);
    }

    [Fact]
    public async Task DatedFileNeedsBothBinariesAndNeverAdvances()
    {
        var home = Home("nightly-2024-03-21", "1.78.0-nightly");
        Home("nightly-2024-03-22", "1.78.0-nightly");
        Write(@"scope\rust-toolchain", "nightly-2024-03-21");
        Write(@"scope\Cargo.toml", "[package]\nname='dated'");
        var found = await new ProjectDiscovery().DiscoverAsync(ScanSettings.ForFolder(At("scope")), [], new Progress<string>(), default);
        var detector = Detector();
        async Task<ProjectResult> Match() => RustVersion.Resolve(Assert.Single(found.Projects), detector.ReadSettings(default),
            await detector.DetectAsync("windows", default), "windows", default);
        var selected = await Match();
        Assert.Equal(home, selected.Match.Link!.InstallationId.CanonicalLocation);
        Assert.Null(selected.Project.Rust!.Allows("1.81.0"));
        Write(Path.Combine(home, "bin", "cargo.exe"), "arm64");
        Assert.Null((await Match()).Match.Link);
        var target = new WinGetTarget(selected.Match.Link.InstallationId, "fake", "fake", "fake", "1", "2", true, false);
        Assert.Null(await new UpdateExecution(null!, null!).ExecuteAsync(target, true, default));
    }

    private sealed class RejectingProcess : IDotNetProcess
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
            Assert.Equal("https://static.rust-lang.org/dist/channel-rust-stable.toml", request.RequestUri!.AbsoluteUri);
            if (Fail) throw new HttpRequestException();
            return Task.FromResult(new HttpResponseMessage { Content = new StringContent(Manifest("1.78.0")) });
        }
    }
}
