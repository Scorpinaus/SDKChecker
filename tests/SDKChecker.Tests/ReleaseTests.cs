using SDKChecker.Core;
using SDKChecker.Infrastructure;
using SDKChecker.Infrastructure.Storage;
using Xunit;

namespace SDKChecker.Tests;

public sealed class ReleaseTests
{
    [Theory]
    [InlineData("npm", "^1.0.0", "1.2.0-beta.1")]
    [InlineData("nuget", "[1.0,2.0)", "1.2.0-rc.1")]
    [InlineData("pypi", "~=1.0,!=1.1", "1.2rc1")]
    public void StableAndCompatibleAreIndependent(string source, string rule, string preview)
    {
        string[] releases = ["1.0.0", "2.0.0", "1.10.0", "1.2.0", "bad",
            source == "pypi" ? "3.0rc1" : "3.0.0-beta"];
        VersionVerdict Check(string? version, string? constraint = null) =>
            ReleaseRules.Compare(source, version, constraint, releases);
        Assert.Equal(new VersionVerdict(VersionStatus.Current, "2.0.0", "2.0.0"), Check("2.0.0"));
        Assert.Equal(VersionStatus.Outdated, Check("1.2.0").Status);
        Assert.Equal(new VersionVerdict(VersionStatus.Incompatible, "2.0.0", "1.10.0"), Check("1.0.0", rule));
        Assert.Equal(VersionStatus.Prerelease, Check(preview).Status);
        Assert.Equal(VersionStatus.Unknown, Check(null, rule).Status);
        Assert.Equal(VersionStatus.Unknown, Check("???").Status);
        Assert.Equal(VersionStatus.Unknown, Check("3.0.0").Status);
        Assert.Equal(new VersionVerdict(VersionStatus.Unknown, "2.0.0", null), Check("1.0.0", "bad rule"));
    }

    [Theory]
    [InlineData("nuget", "1.0", "2.0.0")]
    [InlineData("nuget", "[1.0]", "1.0.0")]
    [InlineData("pypi", ">=1,!=2,<3", "1.0.0")]
    [InlineData("pypi", ">=1,???", null)]
    [InlineData("npm", "^1 || ^2", "2.0.0")]
    [InlineData("npm", "workspace:*", null)]
    public void Constraints(string source, string rule, string? expected) =>
        Assert.Equal(expected, ReleaseRules.Compare(source, "1.0.0", rule, ["1.0.0", "2.0.0"]).Compatible);

    private sealed class FakeHttp : HttpMessageHandler
    {
        public List<string> Requests { get; } = [];
        public bool Offline { get; set; }
        public bool Broken { get; set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Null(request.Content);
            var url = request.RequestUri!.AbsoluteUri;
            Requests.Add(url);
            if (Offline) throw new HttpRequestException();
            var json = url switch
            {
                "https://registry.npmjs.org/react" =>
                    """{"versions":{"1.0.0":{},"1.2.0":{},"2.0.0":{},"4.0.0":{"deprecated":"old"}}}""",
                "https://pypi.org/pypi/flask/json" =>
                    """{"releases":{"2.0.0":[{"yanked":false}],"3.0.0":[{"yanked":true}]}}""",
                "https://api.nuget.org/v3/registration5-gz-semver2/demo/index.json" =>
                    """{"items":[{"items":[{"catalogEntry":{"version":"1.0.0","listed":true}},{"catalogEntry":{"version":"3.0.0","listed":false}}]}]}""",
                "https://nodejs.org/dist/index.json" => """[{"version":"v2.0.0"},{"version":"v1.2.0"}]""",
                "https://www.python.org/downloads/" => "<a>Python 2.0.0</a>",
                "https://builds.dotnet.microsoft.com/dotnet/release-metadata/releases-index.json" =>
                    """{"releases-index":[{"latest-sdk":"2.0.100","latest-runtime":"2.0.0"},{"latest-sdk":"1.0.101"}]}""",
                _ => throw new Xunit.Sdk.XunitException("Unexpected URL " + url)
            };
            return Task.FromResult(new HttpResponseMessage { Content = new StringContent(Broken ? "{" : json) });
        }
    }

    [Fact]
    public async Task ManualRefreshPrivacyCacheAndRestart()
    {
        var root = Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, Guid.NewGuid().ToString()));
        try
        {
            void Put(string file, string contents)
            {
                var path = Path.Combine(root.FullName, file);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, contents);
            }
            Put("Net/App.csproj", """<Project><ItemGroup><PackageReference Include="Demo" Version="1.0"/><PackageReference Include="Company.Private" Version="1.0"/></ItemGroup></Project>""");
            Put("Py/requirements.txt", "flask>=1\ninternal_tool==1");
            Put("Web/package.json", """{"dependencies":{"react":"^1","@private/foo":"1","internal":"file:../internal","secret":"1"}}""");
            Put("Web/node_modules/react/package.json", """{"name":"react","version":"1.0.0"}""");
            Put("Web/node_modules/secret/package.json", """{"name":"secret","version":"0.2.0","private":true}""");
            Put("Other/package.json", """{"dependencies":{"react":"^2"}}""");
            var http = new FakeHttp();
            using var client = new HttpClient(http);
            var store = new SqliteScanStore(Path.Combine(root.FullName, "scan.db"));
            DesktopScan Open() => new(new TechnologyRegistry([]), new ProjectDiscovery(), store, new(new ReleaseSource(client)));
            async Task<ReleaseReport> Scan(ScanSettings settings) =>
                (await Open().RefreshAsync(settings, new Progress<string>(), default)).Desktop!.Releases!;
            var disabled = ScanSettings.ForFolder(root.FullName) with
                { PublicPackages = "npm:react, nuget:Demo, pypi:flask, npm:@private/foo, npm:internal, npm:secret" };
            var online = disabled with { OnlineChecks = true };
            Assert.Empty((await Scan(disabled)).Cache);
            Assert.Empty((await Scan(online with { PublicPackages = "" })).Cache);
            Assert.Empty(http.Requests);
            await store.SaveSettingsAsync(online, default);
            Assert.Equal(online.PublicPackages, (await store.LoadSettingsAsync(default))!.PublicPackages);
            var report = await Scan(online);
            Assert.Equal(3, http.Requests.Count);
            Assert.Equal(3, report.Cache.Count);
            Assert.Equal(5, report.Rows.Count(r => r.Origin == "Private or unapproved"));
            Assert.Equal("1.0.0", report.Rows.Single(r => r.Key.Name == "demo").Verdict.LatestStable);
            Assert.Equal("2.0.0", report.Rows.Single(r => r.Key.Name == "flask").Verdict.LatestStable);
            var react = report.Rows.Single(r => r.Installed == "1.0.0");
            Assert.Equal(new VersionVerdict(VersionStatus.Incompatible, "2.0.0", "1.2.0"), react.Verdict);
            Assert.NotNull(react.CheckedAt);
            Assert.Equal(react, (await Open().RestoreAsync(default))!.Desktop!.Releases!.Rows.Single(r => r.Installed == "1.0.0"));
            Assert.Equal(react.CheckedAt, (await Scan(disabled)).Rows.Single(r => r.Installed == "1.0.0").CheckedAt);
            Assert.Equal(3, http.Requests.Count);
            Put("Web/package.json", """{"dependencies":{"react":">=1"}}""");
            http.Offline = true;
            var cached = (await Scan(online)).Rows.Single(r => r.Installed == "1.0.0");
            Assert.Equal("Offline · cached", cached.Origin);
            Assert.Equal(react.CheckedAt, cached.CheckedAt);
            Assert.Equal(VersionStatus.Outdated, cached.Verdict.Status);
            http.Offline = false;
            http.Broken = true;
            Assert.Equal(react.CheckedAt, (await Scan(online)).Rows.Single(r => r.Installed == "1.0.0").CheckedAt);
            Assert.Empty((await Scan(online with { Roots = [] })).Rows);
        }
        finally { root.Delete(true); }
    }

    [Fact]
    public async Task CancellationDuringRequestPropagates()
    {
        using var stop = new CancellationTokenSource();
        var checks = new ReleaseChecks(new CancellingSource(stop));
        var settings = ScanSettings.InventoryOnly with { OnlineChecks = true };
        var row = new InstallationObservation(new("windows", "nodejs", "node.exe"), "1.0.0", "node.exe", "fixture");
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            checks.CheckAsync(settings, [row], [], null, stop.Token));
    }

    private sealed class CancellingSource(CancellationTokenSource stop) : IReleaseSource
    {
        public Task<IReadOnlyList<string>> FetchAsync(ReleaseKey key, CancellationToken token)
        {
            stop.Cancel();
            return Task.FromCanceled<IReadOnlyList<string>>(token);
        }
    }

    [Fact]
    public async Task InventoryUsesToolFeedsAndLinkedRules()
    {
        var http = new FakeHttp();
        using var client = new HttpClient(http);
        var checks = new ReleaseChecks(new ReleaseSource(client));
        InstallationObservation Row(string id, string version) => new(new("windows", id, id), version, id, "test");
        InstallationObservation[] tools = [Row("dotnet-sdk", "1.0.100"), Row("dotnet-runtime", "2.0.0"),
            Row("nodejs", "1.0.0"), Row("python", "2.1rc1")];
        var sdk = new ProjectManifest("a.csproj", [], "global.json", new("1.0.100", "patch", false));
        var node = new ProjectManifest("package.json", [], null, null)
            { Node = new("JS", [new("engines", "^1")], "npm", [], [], []) };
        ProjectResult[] projects = [new(sdk, DotNetSdkMatcher.Match(sdk, "windows", tools, default)),
            new(node, NodeMatcher.Match(node, "windows", tools, default))];
        var settings = ScanSettings.InventoryOnly;
        await checks.CheckAsync(settings, tools, projects, null, default);
        Assert.Empty(http.Requests);
        var report = await checks.CheckAsync(settings with { OnlineChecks = true }, tools, projects, null, default);
        VersionVerdict Get(string id) => report.Rows.Single(r => r.Key.Source == id).Verdict;
        Assert.Equal("1.0.101", Get("dotnet-sdk").Compatible);
        Assert.Equal("1.2.0", Get("nodejs").Compatible);
        Assert.Equal(VersionStatus.Current, Get("dotnet-runtime").Status);
        Assert.Equal(VersionStatus.Prerelease, Get("python").Status);
        Assert.Equal("2.0.0", Get("python").LatestStable);
    }
}
