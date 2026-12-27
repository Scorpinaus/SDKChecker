using System.Security.Cryptography;
using System.Text.Json;
using SDKChecker.Core;
using SDKChecker.Infrastructure;
using SDKChecker.Infrastructure.Composer;
using SDKChecker.Infrastructure.DotNet;
using SDKChecker.Infrastructure.Php;
using SDKChecker.Infrastructure.Storage;
using Xunit;

namespace SDKChecker.Tests;

public sealed class ComposerTests : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("SDKChecker-composer-");
    private readonly Dictionary<string, string> env = new(StringComparer.OrdinalIgnoreCase);
    private const string App = """
        {"require":{"composer":"^2.6","composer-plugin-api":"^2.0","php":"^8.2","lib/example":"^1.0"},
         "require-dev":{"dev/test":"~1.2.0","composer-runtime-api":">=2.1"},
         "conflict":{"composer":"2.8.0","php":"8.3.5","dev/test":"1.2.4"},
         "scripts":{"post-install-cmd":"echo secret > marker"},"repositories":[{"url":"https://secret@private.test"}],
         "config":{"platform":{"php":"8.1","ext-test":false},"github-oauth":{"host":"secret"}}}
        """;
    private const string Lock = """
        {"packages":[{"name":"lib/example","version":"v1.2.0","dist":{"url":"https://secret@private.test"}}],
         "packages-dev":[{"name":"dev/test","version":"1.2.3"}],"plugin-api-version":"9.9.9"}
        """;
    private const string Installed = """
        {"packages":[{"name":"lib/example","version":"1.1.0","source":{"url":"secret"}}],"dev":false}
        """;
    private const string Launcher = "@echo off\r\n@php \"%~dp0composer.phar\" %*\r\n";
    private string At(string path) => Path.GetFullPath(Path.Combine(root.FullName, path));
    private string Write(string path, string text)
    {
        var file = At(path);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, text);
        return file;
    }
    public void Dispose() => root.Delete(true);
    private ComposerDetector Detector(string version = "2.7.1") => new(env.GetValueOrDefault,
        new Dictionary<string, string> { [Convert.ToHexStringLower(SHA256.HashData("synthetic"u8))] = version });

    [Fact]
    public async Task SetupAliasesAndPathOrder()
    {
        var home = "data/ComposerSetup/bin/";
        var archive = Write(home + "composer.phar", "synthetic");
        Write(home + "composer.bat", Launcher);
        Write(home + "composer.cmd", Launcher);
        Write("local/ComposerSetup/bin/composer.phar", "synthetic");
        Write("shim/composer.exe", "Composer version 2.7.1\nsecret");
        Write("shim/composer.bat", "@php secret %*");
        Write("configuration/composer.phar", "synthetic");
        env["PATH"] = At("shim") + ";" + At(home);
        env["ProgramData"] = At("data");
        env["LOCALAPPDATA"] = At("local");
        env["COMPOSER_HOME"] = At("configuration");
        var rows = await Detector().DetectAsync("windows", default);
        var first = Assert.Single(rows, r => r.Composer!.FirstOnPath);
        Assert.EndsWith("composer.exe", first.ObservedLocation);
        Assert.Null(first.Version);
        Assert.Equal(4, Inventory.FromObservations(rows).Count);
        var aliases = Assert.Single(Inventory.FromObservations(rows), i => i.Id.CanonicalLocation == archive);
        Assert.Equal(2, aliases.Aliases.Count());
        Assert.All(aliases.Evidence, r => Assert.Equal("2.7.1", r.Version));
        Assert.Contains(aliases.Evidence, r => r.Source == "Shadowed PATH #2");
        Assert.DoesNotContain("secret", JsonSerializer.Serialize(rows));
        Assert.Equal("2.7.1", StableDigests.Versions["1ffd0be3f27e237b1ae47f9e8f29f96ac7f50a0bd9eef4f88cdbe94dd04bfff0"]);
        Assert.All(await Detector("3.0.0-beta").DetectAsync("windows", default), r => Assert.Null(r.Version));
        Assert.ThrowsAny<OperationCanceledException>(() => { _ = Detector().DetectAsync("windows", new(true)); });
    }

    [Fact]
    public async Task ScopedOwnerAndArchiveSurviveReload()
    {
        var main = Write("scope/composer.json", App);
        Write("scope/composer.lock", Lock);
        Write("scope/composer.phar", "synthetic");
        Write("scope/index.php", "<?php exit;");
        Write("scope/vendor/composer/installed.json", Installed);
        Write("scope/vendor/composer/installed.php", "<?php file_put_contents('marker','secret');");
        var pin = Write("scope/vendor/x/composer.json", App);
        Write("scope/vendor/x/composer.phar", "synthetic");
        Write("scope/ignore/composer.phar", "synthetic");
        Write("scope/sub/composer.json", """{"require":{"composer-plugin-api":"^2"}}""");
        Write("scope/sub/composer.phar", "Composer version 2.7.1 secret");
        Write("scope/package.json", """{"dependencies":{"sample":"^1"}}""");
        Write("scope/package-lock.json", """{"lockfileVersion":3,"packages":{"node_modules/sample":{"version":"1.0.0"}}}""");
        var settings = new ScanSettings(false, [At("scope"), At("scope/sub")], [At("scope/ignore")], [main, pin]);
        var spy = new Reject();
        var registry = DotNetDiscovery.CreateRegistry(() => [], spy, p => p, composer: Detector());
        var http = new Recorded();
        var store = new SqliteScanStore(At("scan.db"));
        var scan = new DesktopScan(new([registry.Find("composer.bat")!]),
            new ProjectDiscovery { ArchiveDetector = Detector() }, store, new(new ReleaseSource(new HttpClient(http))));
        await scan.RefreshAsync(settings, new Progress<string>(), default);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => scan.RefreshAsync(settings, new Progress<string>(), new(true)));
        var saved = (await new SqliteScanStore(At("scan.db")).LoadLatestDesktopAsync(default))!;
        Assert.Equal(2, saved.Observations.Count);
        Assert.All(saved.Observations, r => Assert.True(r.Composer!.Local));
        Assert.Equal(3, saved.Desktop!.Projects.Count);
        var node = Assert.Single(saved.Desktop.Projects, p => p.Project.Node != null);
        Assert.Contains("1.0.0", JsonSerializer.Serialize(node.Project.Dependencies));
        var owner = Assert.Single(saved.Desktop.Projects, p => p.Project.ProjectPath == main);
        var php = owner.Project.Php!;
        Assert.Equal(1, php.Sources);
        Assert.True(php.PlatformConflict);
        Assert.False(php.Allows("8.3.5"));
        Assert.Null(owner.Match.Link);
        var composer = php.Composer!;
        Assert.False(composer.Allows("3.0.0"));
        Assert.False(composer.Allows("2.8.0"));
        Assert.True(composer.Allows("2.7.1"));
        Assert.Contains(composer.Rules, r => r.Name == "ext-test" && r.Value == "disabled");
        Assert.Equal("Conflict", composer.Dependencies().Single(d => d.Name == "lib/example").Status);
        Assert.Equal("dev/test", composer.Locked.Single(d => d.Dev).Name);
        Assert.Equal("v2", composer.InstalledState);
        Assert.Equal("1.1.0", Assert.Single(composer.Observed).Version);
        var link = Assert.Single(saved.ProjectLinks);
        Assert.Equal(owner.ComposerMatch!.Link, link);
        Assert.Single(UpdateImpact.Reverse(saved.Desktop.Projects)[link.InstallationId]);
        var child = Assert.Single(saved.Desktop.Projects, p => p.Project.ProjectPath == At("scope/sub/composer.json"));
        Assert.Null(child.ComposerMatch!.Link);
        Assert.Single(child.ComposerMatch.Candidates);
        Assert.Null(saved.Observations.Single(r => r.Id != link.InstallationId).Version);
        foreach (var term in new[] { "secret", "private.test", "post-install-cmd", "github-oauth", "9.9.9" })
            Assert.DoesNotContain(term, JsonSerializer.Serialize(saved));
        Assert.Equal(0, spy.Calls + http.Calls);
        Assert.False(File.Exists(At("scope/marker")));
        var partial = await scan.RefreshAsync(ScanSettings.InventoryOnly, new Progress<string>(), default);
        Assert.Empty(UpdateImpact.Reverse(partial.Desktop!.Projects));
    }

    [Theory]
    [InlineData(null, "Unverified", "Unverified")]
    [InlineData("[]", "Missing", "Unverified")]
    [InlineData("""[{"name":"lib/example","version":"v1.2.0"}]""", "Observed", "Unverified")]
    [InlineData("""{"packages":[],"dev":true}""", "Missing", "Missing")]
    [InlineData(Installed, "Conflict", "Unverified")]
    [InlineData("{", "Unverified", "Unverified")]
    public async Task MetadataCompleteness(string? metadata, string library, string dev)
    {
        Write("app/composer.json", """{"require":{"lib/example":"~1.2"}}""");
        Write("app/composer.lock", Lock);
        if (metadata != null) Write("app/vendor/composer/installed.json", metadata);
        var found = await new ProjectDiscovery().DiscoverAsync(ScanSettings.ForFolder(At("app")), [], new Progress<string>(), default);
        var composer = Assert.Single(found.Projects).Php!.Composer!;
        Assert.Equal(library, composer.Dependencies().Single(d => d.Name == "lib/example").Status);
        Assert.Equal(dev, composer.Dependencies().Single(d => d.Name == "dev/test").Status);
        if (metadata?.StartsWith('[') == true) Assert.Equal("v1", composer.InstalledState);
    }

    [Fact]
    public async Task BoundedFilesAndExcludedMetadata()
    {
        Write("scope/composer.json", "{}");
        Write("scope/composer.lock", new string('x', 4194305));
        Write("scope/vendor/composer/installed.json", Installed);
        using (var file = File.OpenWrite(Write("scope/composer.phar", ""))) file.SetLength(ComposerDetector.Limit + 1);
        var found = await new ProjectDiscovery().DiscoverAsync(new(false, [], [At("scope/vendor")],
            [At("scope/composer.json")]), [], new Progress<string>(), default);
        var composer = Assert.Single(found.Projects).Php!.Composer!;
        Assert.Empty(composer.Observed);
        Assert.Empty(composer.Locked);
        Assert.Null(Assert.Single(found.LocalInstallations).Version);
        Assert.DoesNotContain("secret", JsonSerializer.Serialize(found));
    }

    [Theory]
    [InlineData("~2.6", "2.9.0", true)]
    [InlineData("~2.6.1", "2.7.0", false)]
    [InlineData("~2.6", "3.0.0", false)]
    [InlineData("^0.3", "0.4.0", false)]
    [InlineData("2.7", "2.7.0", true)]
    [InlineData(">=2.5, <3", "3.0.0", false)]
    [InlineData("dev-main as 2.6", "2.7.1", null)]
    [InlineData("^2 || ^3", "2.7.1", null)]
    [InlineData(">=2", "2.7.1-beta", null)]
    public void StableRules(string rule, string version, bool? expected) =>
        Assert.Equal(expected, ComposerProject.Accepts(rule, version));

    [Fact]
    public async Task RecordedStableImpactAndOfflineReuse()
    {
        var http = new Recorded();
        var source = new ReleaseSource(new HttpClient(http));
        var checks = new ReleaseChecks(source);
        var online = ScanSettings.InventoryOnly with { OnlineChecks = true };
        Write("bin/composer.phar", "synthetic");
        env["PATH"] = At("bin");
        var cli = Assert.Single(await Detector().DetectAsync("windows", default));
        InstallationObservation php = new(new("windows", "php", At("php")), "8.3.4", At("php"), "fixture");
        ProjectResult Owner(string json)
        {
            var project = PhpProjects.Parse(json, new(null, null, null, [], null, 0, false, false));
            return new(new("owner", [], null, null) { Php = project }, project.Match("owner", [php], "windows"))
            {
                ComposerMatch = project.Composer!.Match("owner", [cli], "windows")
            };
        }
        var owner = Owner("""{"require":{"composer":"^2.6","php":"^8.2"},"config":{"platform":{"php":"7.0"}}}""");
        var report = await checks.CheckAsync(online, [cli, php], [owner], null, default);
        var row = Assert.Single(report.Rows, r => r.Key.Source == "composer");
        Assert.Equal("3.0.0", row.Verdict.LatestStable);
        Assert.Equal("2.9.0", row.Verdict.Compatible);
        Assert.Contains("Incompatible", row.Impact);
        Assert.Contains("PHP minimum 8.2.0", row.Rule);
        Assert.Empty(await source.FetchAsync(new("composer", "phar", "preview"), default));
        Assert.Empty(await source.FetchAsync(new("composer", "private"), default));
        Assert.Equal(1, http.Calls);
        http.Offline = true;
        var cached = await checks.CheckAsync(online, [cli, php], [owner], report, default);
        var retry = Assert.Single(cached.Rows, r => r.Key.Source == "composer");
        Assert.Equal(row.CheckedAt, retry.CheckedAt);
        Assert.Contains("Offline", retry.Origin);
        http.Offline = false;
        var lts = await checks.CheckAsync(online, [cli with { Version = "2.2.30" }], [], null, default);
        Assert.Equal("2.2.34", Assert.Single(lts.Rows).Verdict.LatestStable);
        var permissive = Owner("""{"require":{"composer":">=2"}}""");
        var older = await checks.CheckAsync(ScanSettings.InventoryOnly, [cli, php with { Version = "7.4.1" }],
            [permissive], report, default);
        Assert.Contains(older.Rows, r => r.Impact!.Contains("Incompatible") && r.Rule!.Contains("no compatible observed PHP"));
        var api = Owner("""{"require":{"composer-plugin-api":"^3","composer-runtime-api":"^2"}}""");
        Assert.Null(api.ComposerMatch!.Link);
        Assert.Null(api.Project.Php!.Composer!.Allows("3.0.0"));
        var unknown = Owner("""{"require":{"composer":"^2 || ^3"}}""");
        Assert.Null(unknown.ComposerMatch!.Link);
        var unsupported = await checks.CheckAsync(ScanSettings.InventoryOnly, [cli, php], [unknown], report, default);
        Assert.Contains(unsupported.Rows, r => r.Key.Source == "composer" && r.ProjectPath != null &&
            r.Verdict.Compatible == null && r.Impact!.StartsWith("Unknown"));
        var noPhp = await checks.CheckAsync(ScanSettings.InventoryOnly, [cli], [permissive], report, default);
        Assert.Contains(noPhp.Rows, r => r.Key.Source == "composer" && r.Verdict.Compatible == null &&
            r.Rule!.Contains("compatibility unknown"));
        var ambiguous = owner.Project.Php!.Composer!.Match("owner", [cli, cli with { Id = new("windows", "composer", "other") },
            cli with { Id = new("other", "composer", "other") }], "windows");
        Assert.Equal(SdkMatchStatus.Ambiguous, ambiguous.Status);
        Assert.Equal(2, ambiguous.Candidates.Count);
        var unidentified = await checks.CheckAsync(online, [cli with { Version = null }], [], report, default);
        Assert.Null(Assert.Single(unidentified.Rows).Verdict.LatestStable);
        Assert.Equal(3, http.Calls);
        var target = new WinGetTarget(cli.Id, "Composer.Composer", "winget", "user", "2.7.1", "3.0.0", true, false);
        Assert.Null(UpdatePreview.Evaluate(row, new(cli.Id, [cli]), [target]).Target);
        Assert.Null(await new UpdateExecution(null!, null!).ExecuteAsync(target, true, default));
    }

    [Fact]
    public async Task VirtualNamesAndUnsupportedRulesStayUnresolved()
    {
        Write("scope/composer.json", """
            {"require":{"composer":"^v2.6","virtual/name":"^1","lib/normal":"^1","lib/branch":"dev-main as 1.0","lib/absent":"^1"}}
            """);
        Write("scope/vendor/composer/installed.json", """
            [{"name":"lib/normal","version":"1.2.3","provide":{"virtual/name":"1.0"}}]
            """);
        Write("scope/sub/composer.json", """
            {"config":{"vendor-dir":"../../secret"},"require-dev":{"composer":"^2"}}
            """);
        Write("scope/sub/vendor/composer/installed.json", Installed);
        var found = await new ProjectDiscovery().DiscoverAsync(ScanSettings.ForFolder(At("scope")), [], new Progress<string>(), default);
        var composer = found.Projects.Single(p => p.ProjectPath == At("scope/composer.json")).Php!.Composer!;
        Assert.True(composer.Allows("2.7.1"));
        var packages = composer.Dependencies().ToDictionary(d => d.Name);
        Assert.Equal("Unresolved", packages["virtual/name"].Status);
        Assert.Equal("Unresolved", packages["lib/branch"].Status);
        Assert.Equal("Missing", packages["lib/absent"].Status);
        Assert.Equal("Observed", packages["lib/normal"].Status);
        var other = found.Projects.Single(p => p.ProjectPath == At("scope/sub/composer.json")).Php!.Composer!;
        Assert.Empty(other.Observed);
        Assert.Null(other.Allows("2.7.1"));
        Assert.DoesNotContain("secret", JsonSerializer.Serialize(found));
    }

    [Fact]
    public async Task LinkedVendorIsNeverFollowedAndSetupAliasCollapses()
    {
        Write("scope/composer.json", "{}");
        Write("other/composer/installed.json", Installed);
        Write("other/composer.phar", "synthetic");
        Write("other/composer.bat", Launcher);
        var link = At("scope/vendor");
        var alias = At("alias");
        var start = new System.Diagnostics.ProcessStartInfo("powershell.exe")
        {
            UseShellExecute = false, CreateNoWindow = true,
            ArgumentList = { "-NoProfile", "-NonInteractive", "-Command",
                "$ErrorActionPreference='Stop'; $null=New-Item -ItemType Junction -Path $env:TEST_LINK -Target $env:TEST_ROOT; " +
                "$null=New-Item -ItemType Junction -Path $env:TEST_ALIAS -Target $env:TEST_ROOT" }
        };
        start.Environment["TEST_LINK"] = link;
        start.Environment["TEST_ALIAS"] = alias;
        start.Environment["TEST_ROOT"] = At("other");
        using var process = System.Diagnostics.Process.Start(start)!;
        await process.WaitForExitAsync();
        Assert.Equal(0, process.ExitCode);
        try
        {
            var found = await new ProjectDiscovery().DiscoverAsync(ScanSettings.ForFolder(At("scope")), [], new Progress<string>(), default);
            Assert.Empty(Assert.Single(found.Projects).Php!.Composer!.Observed);
            Assert.Empty(found.LocalInstallations);
            env["PATH"] = alias + ";" + At("other");
            var rows = await Detector().DetectAsync("windows", default);
            Assert.Equal(At("other/composer.phar"), Assert.Single(Inventory.FromObservations(rows)).Id.CanonicalLocation);
            Assert.Single(rows, r => r.Composer!.FirstOnPath);
        }
        finally { Directory.Delete(link); Directory.Delete(alias); }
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
        public bool Offline;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Calls++;
            Assert.Equal("https://getcomposer.org/versions", request.RequestUri!.AbsoluteUri);
            if (Offline) throw new HttpRequestException();
            return Task.FromResult(new HttpResponseMessage { Content = new StringContent("""
                {"stable":[
                  {"version":"2.9.0","path":"/download/2.9.0/composer.phar","min-php":70205,"lts":false},
                  {"version":"3.0.0","path":"/download/3.0.0/composer.phar","min-php":80200,"lts":false},
                  {"version":"2.2.34","path":"/download/2.2.34/composer.phar","min-php":50300,"lts":true},
                  {"version":"4.0.0-beta","path":"/download/4.0.0-beta/composer.phar","min-php":80200,"lts":false},
                  {"version":"5.0.0","path":"https://private.test","min-php":80200,"lts":false}]}
                """) });
        }
    }
}
