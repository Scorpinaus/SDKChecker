using System.Diagnostics;
using System.Text.Json;
using SDKChecker.Core;
using SDKChecker.Infrastructure;
using SDKChecker.Infrastructure.DotNet;
using SDKChecker.Infrastructure.Php;
using SDKChecker.Infrastructure.Storage;
using Xunit;

namespace SDKChecker.Tests;

public sealed class PhpTests : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("SDKChecker-php-");
    private readonly Dictionary<string, string> env = [];
    private const string App = """{"require":{"php":"^8.3","ext-intl":"*"},"require-dev":{"php":"<9","ext-json":"*"},"config":{"platform":{"php":"8.1"}}}""";
    private const string Herd = "profile/.config/herd/";
    private string At(string path) => Path.GetFullPath(Path.Combine(root.FullName, path));
    public void Dispose() => root.Delete(true);
    private string Write(string path, string content = "")
    {
        var file = At(path);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, content);
        return file;
    }

    private PhpDetector Detector() => new(env.GetValueOrDefault, file =>
        new("8.3.4", File.ReadAllText(file), "NTS", "VS16"), At("standard"));

    [Fact]
    public async Task InventoryAndScopedProjectsSurviveRestart()
    {
        Write("zip/php.exe", "x64");
        Write("zip/php.ini", """
            ;extension=disabled
            extension = "intl" ; secret
            zend_extension=php_opcache.dll
            extension_dir=C:\secret\ext
            extension="C:\secret\php_hidden.dll"
            extension=../private.dll
            password=secret
            multiline="private
            extension=secret
            end"
            """);
        Write("zip/ext/php_intl.dll");
        Write(Herd + "bin/php83/php.exe", "x86");
        env["USERPROFILE"] = At("profile");
        env["PATH"] = At("zip") + ";" + At(Herd + "bin/php83");
        env["PHPRC"] = env["PHP_INI_SCAN_DIR"] = At("secret");
        var app = Write("scope/composer.json", App);
        Write("scope/src/sub/file.php", "never read");
        Write("scope/sub/herd.yml", "php: '8.3'\nservices:\n  php: 7.4");
        var sub = Write("scope/sub/composer.json", App);
        Write("scope/sub/index.php");
        var vendor = Write("scope/vendor/sample/composer.json", App);
        Write("scope/vendor/sample/test.php");
        Write("scope/excluded/composer.json", App);
        var process = new Reject();
        var registry = DotNetDiscovery.CreateRegistry(() => [], process, p => p, php: Detector());
        var db = At("scan.db");
        var http = new Recorded();
        var store = new SqliteScanStore(db);
        var scan = new DesktopScan(new([registry.Find("php.exe")!]), new ProjectDiscovery(), store,
            new(new ReleaseSource(new HttpClient(http))));
        var settings = new ScanSettings(false, [At("scope"), At("scope/sub"), At("scope/vendor/sample")],
            [At("scope/excluded")], [app, vendor]) { PhpZipRoots = At("zip").ToUpperInvariant() };
        await store.SaveSettingsAsync(settings, default);
        await scan.RefreshAsync(settings, new Progress<string>(), default);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => scan.RefreshAsync(settings, new Progress<string>(), new(true)));
        var saved = (await new SqliteScanStore(db).LoadLatestDesktopAsync(default))!;
        Assert.Equal(settings.PhpZipRoots, (await store.LoadSettingsAsync(default))!.PhpZipRoots);
        Assert.Equal(2, Inventory.FromObservations(saved.Observations).Count);
        Assert.Equal(4, saved.Observations.Count);
        var first = Assert.Single(saved.Observations, o => o.Php!.FirstOnPath);
        Assert.Equal("x64", first.Architecture);
        Assert.Contains(saved.Observations, o => o.Php is { PathOrder: 2, FirstOnPath: false } && o.Architecture == "x86");
        Assert.Equal(["PHPRC set", "PHP_INI_SCAN_DIR set", "php.ini"], first.Php!.Hints);
        Assert.Equal(["extension=intl", "zend_extension=php_opcache.dll"], first.Php.Directives);
        Assert.Equal("php_intl.dll", Assert.Single(first.Php.Dlls));
        var json = JsonSerializer.Serialize(saved);
        foreach (var value in new[] { "secret", "hidden.dll", "private.dll", "password", "disabled.dll" })
            Assert.DoesNotContain(value, json, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(2, saved.Desktop!.Projects.Count);
        var main = Assert.Single(saved.Desktop.Projects, p => p.Project.ProjectPath == app);
        Assert.Equal(SdkMatchStatus.Ambiguous, main.Match.Status);
        Assert.Equal(2, main.Match.Candidates.Count);
        Assert.Null(main.Match.Link);
        Assert.True(main.Project.Php!.PlatformConflict);
        Assert.Equal(2, main.Project.Php.Extensions.Length);
        Assert.False(main.Project.Php.Allows("9.0.0"));
        Assert.All(saved.Desktop.Projects, p => Assert.Equal(1, p.Project.Php!.Sources));
        var link = Assert.Single(saved.ProjectLinks);
        Assert.Equal(sub, link.ProjectPath);
        Assert.Equal(At(Herd + "bin/php83"), link.InstallationId.CanonicalLocation);
        Assert.Equal(2, UpdateImpact.Reverse(saved.Desktop.Projects)[link.InstallationId].Count());
        Assert.Equal(0, process.Calls + http.Calls);
        var partial = await scan.RefreshAsync(ScanSettings.InventoryOnly, new Progress<string>(), default);
        Assert.All(partial.Desktop!.Projects, p => Assert.True(p.Stale));
        Assert.Empty(UpdateImpact.Reverse(partial.Desktop.Projects));
    }

    [Theory]
    [InlineData("php8ts.dll", "TS")]
    [InlineData("PHP8.dll", "NTS")]
    [InlineData("php7.dll", null)]
    public void PeImportsGiveIndependentThreadSafetyEvidence(string name, string? expected)
    {
        // Data-only PE32 header with one import descriptor and no code.
        var file = At("header.dat");
        var data = new byte[1024];
        void Field(int offset, int value) => BitConverter.TryWriteBytes(data.AsSpan(offset), value);
        Field(0, 0x5A4D);
        Field(0x3c, 0x80);
        Field(0x80, 0x4550);
        Field(0x84, 0x1014c); // i386, one section
        Field(0x94, 0x200e0); // executable image, 224-byte optional header
        Field(0x98, 0x10b);
        Field(0x98 + 92, 16);
        Field(0x98 + 104, 0x1000);
        Field(0x98 + 108, 40);
        const int section = 0x98 + 224;
        Field(section + 8, 512);
        Field(section + 12, 0x1000);
        Field(section + 16, 512);
        Field(section + 20, 512);
        Field(512 + 12, 0x1040);
        System.Text.Encoding.ASCII.GetBytes(name).CopyTo(data, 512 + 64);
        File.WriteAllBytes(file, data);
        Assert.True(Infrastructure.Java.JavaMetadata.TryExecutableArchitecture(file, out var arch));
        Assert.Equal("x86", arch);
        Assert.Equal(expected, PhpDetector.ImportedCore(file, 8));
    }

    [Fact]
    public async Task ShadowedZipAndUncertainBuildStayUnresolved()
    {
        Write("shim/php.cmd", "never run");
        Write("standard/php.exe", "x64");
        Write("other/php.exe", "x86");
        env["PATH"] = At("shim") + ";" + At("standard");
        var warnings = new List<string>();
        var rows = await Detector().DetectAsync("windows", default, warnings.Add, At("other") + @";..\unsafe;\\server\share");
        Assert.Equal(3, rows.Count);
        Assert.All(rows, row => Assert.False(row.Php!.FirstOnPath));
        Assert.Single(warnings);
        Assert.ThrowsAny<OperationCanceledException>(() => { _ = Detector().DetectAsync("windows", new(true)); });
        Assert.Equal("VS16", PhpDetector.BuildId("API20230831,NTS,VS16\0", "NTS"));
        Assert.Null(PhpDetector.BuildId("API20230831,NTS,VS16\0API20230831,TS,VS17\0", "NTS"));
        Assert.Null(PhpDetector.BuildId("PHP Startup: warning", "TS"));
        Assert.Null(PhpDetector.BuildId("API20230831,NTS,VS16\0", "TS"));
        var uncertain = rows[0] with { Version = "8.3.4RC1" };
        PhpProject owner = new("^8.3", null, null, [], null, 1, false, false);
        Assert.Null(owner.Match("app", [uncertain], "windows").Link);
        Assert.Empty(owner.Match("app", rows, "other").Candidates);
        Assert.Null(owner.Match("app", [rows[0], uncertain], "windows").Link);
        Assert.Null((owner with { HerdBranch = "8.3" }).Match("app", rows, "windows").Link);
    }

    [Fact]
    public void InvalidEmulationDoesNotEraseDeclarationsOrSelectAHome()
    {
        PhpProject empty = new(null, null, null, [], null, 0, false, false);
        var project = PhpProjects.Parse("""{"require":{"php":"^8.3"},"config":{"platform":[]}}""", empty);
        Assert.Equal("unsupported", project.Platform);
        Assert.True(project.Allows("8.3.4"));
        Assert.False(project.Allows("9.0.0"));
        var emulated = PhpProjects.Parse("""{"config":{"platform":{"php":"8.3.4"}}}""", empty);
        Assert.Null(emulated.Allows("8.3.4"));
        Assert.Empty(emulated.Match("app", [], "windows").Candidates);
        var dev = PhpProjects.Parse("""{"require":{"php":"^8.3"},"require-dev":{"php":"<8.3.6"}}""", empty);
        Assert.False(dev.Allows("8.3.6"));
    }

    [Fact]
    public async Task BoundedOwnersAndWeakFallback()
    {
        Write("herd.yml", "php: '8.2'");
        Write("scope/index.php");
        Write("scope/src/a.php");
        Write("scope/src/nested/composer.json", App);
        Write("scope/src/nested/a.php");
        Write("scope/bad/composer.json", "{");
        Write("scope/big/composer.json", new string('x', 262145));
        Write("scope/dup/composer.json", """{"require":{"php":"^8","php":"^9"}}""");
        Write("scope/mixed/herd.yml", "php: 8.2\nphp: 8.3");
        Write("scope/mixed/composer.json", App);
        Write("scope/.venv/example.php");
        var pin = Write("outside/composer.json", App);
        var found = await new ProjectDiscovery().DiscoverAsync(new(false, [At("scope")], [], [pin]), [], new Progress<string>(), default);
        Assert.Equal(7, found.Projects.Count);
        Assert.Equal(3, found.Skipped.Count);
        Assert.Equal(3, found.Projects.Count(p => p.Php!.Invalid));
        Assert.Equal(2, Assert.Single(found.Projects, p => p.Php!.Weak).Php!.Sources);
        Assert.Single(found.Projects, p => p.Php!.HerdBranch == "unknown");
        Assert.DoesNotContain(found.Projects, p => p.Php!.HerdBranch == "8.2");
        Assert.Contains(found.Projects, p => p.ProjectPath == pin);
    }

    [Theory]
    [InlineData("^8.3", "8.3.0", true)]
    [InlineData("^8.3", "9.0.0", false)]
    [InlineData("^0.3", "0.4.0", false)]
    [InlineData("^0.0.3", "0.0.4", false)]
    [InlineData(">= 8.1, <8.4", "8.3.4", true)]
    [InlineData(">=8 <8.3.5", "8.3.5", false)]
    [InlineData("8.3", "8.3.0", true)]
    [InlineData("8.3 || 8.4", "8.3.0", null)]
    [InlineData(">=8.3", "8.3.1RC1", null)]
    [InlineData(">=8.3", "8.3.01", null)]
    [InlineData("~8.3", "8.3.4", null)]
    public void NumericSubset(string rule, string version, bool? expected) =>
        Assert.Equal(expected, PhpVersion.Accepts(rule, version));

    [Fact]
    public async Task SameBranchAbiOnlyAndOfflineCache()
    {
        var http = new Recorded();
        var source = new ReleaseSource(new HttpClient(http));
        var checks = new ReleaseChecks(source);
        var online = ScanSettings.InventoryOnly with { OnlineChecks = true };
        Write("standard/php.exe", "x64");
        var row = Assert.Single(await Detector().DetectAsync("windows", default));
        var report = await checks.CheckAsync(online, [row], [], null, default);
        var result = Assert.Single(report.Rows);
        Assert.Equal("8.3.9", result.Verdict.LatestStable);
        Assert.Equal("8.3.9", result.Verdict.Compatible);
        Assert.Contains("Lifecycle", result.Origin);
        Assert.Empty(await source.FetchAsync(new("php", "8.3-nts-vs16-x64", "beta"), default));
        Assert.Equal(1, http.Calls);
        http.Fail = true;
        var offline = Assert.Single((await checks.CheckAsync(online, [row], [], report, default)).Rows);
        Assert.Equal(result.CheckedAt, offline.CheckedAt);
        Assert.Contains("Offline", offline.Origin);
        Assert.Equal("8.3.9", offline.Verdict.LatestStable);
        foreach (var other in new[] { row with { Php = row.Php! with { Compiler = null } }, row with { Architecture = "arm64" },
            row with { Version = "8.1.4" }, row with { Version = "8.3.4RC1" }, row with { Php = row.Php! with { ThreadSafety = null } } })
            Assert.Null(Assert.Single((await checks.CheckAsync(online, [other], [], report, default)).Rows).Verdict.Compatible);
        Assert.Equal(2, http.Calls);
        var target = new WinGetTarget(row.Id, "PHP.PHP", "winget", "user", "8.3.4", "8.3.9", true, false);
        Assert.Null(UpdatePreview.Evaluate(result, new(row.Id, [row]), [target]).Target);
        Assert.Null(await new UpdateExecution(null!, null!).ExecuteAsync(target, true, default));
    }

    [Fact]
    public async Task LinkedSiteMustPointToOwnerAndCannotOverrideConflict()
    {
        env["USERPROFILE"] = At("profile");
        var file = Write("scope/site/composer.json", App);
        var link = At(Herd + "config/valet/Sites/site");
        Directory.CreateDirectory(Path.GetDirectoryName(link)!);
        Write(Herd + "config/valet/Nginx/site.test", "# ISOLATED_PHP_VERSION=8.3\nignored");
        var detector = Detector();
        Assert.Null(detector.Isolation(file, default));
        var start = new ProcessStartInfo("powershell.exe")
        {
            UseShellExecute = false, CreateNoWindow = true,
            ArgumentList = { "-NoProfile", "-NonInteractive", "-Command",
                "$ErrorActionPreference='Stop'; $null=New-Item -ItemType Junction -Path $env:TEST_LINK -Target $env:TEST_ROOT" }
        };
        start.Environment["TEST_LINK"] = link;
        start.Environment["TEST_ROOT"] = At("scope/site");
        using var process = Process.Start(start)!;
        await process.WaitForExitAsync();
        Assert.Equal(0, process.ExitCode);
        try
        {
            Assert.Equal("8.3", detector.Isolation(file, default));
            Assert.Null(detector.Isolation(At("elsewhere/site/composer.json"), default));
            Write(Herd + "bin/php83/php.exe", "x64");
            var rows = await detector.DetectAsync("windows", default);
            PhpProject owner = new("^8.3", null, null, [], "8.2", 0, false, false) { Isolation = "8.3" };
            var match = owner.Match(file, rows, "windows");
            Assert.Null(match.Link);
            Assert.Contains("conflicting", match.Evidence);
            Assert.Equal(SdkMatchStatus.Inferred, (owner with { HerdBranch = null }).Match(file, rows, "windows").Status);
        }
        finally { Directory.Delete(link); }
    }

    [Fact]
    public async Task CoLocatedPythonVenvStillDetectedAndWrongPeRejected()
    {
        Write("scope/composer.json", App);
        Write("scope/requirements.txt");
        Write("scope/.venv/pyvenv.cfg", "version = 3.14.4");
        File.Copy(Environment.ProcessPath!, Write("scope/.venv/Scripts/python.exe"), true);
        File.Copy(Environment.ProcessPath!, Write("standard/php.exe"), true);
        Assert.Null(PhpDetector.Inspect(At("standard/php.exe")));
        var found = await new ProjectDiscovery().DiscoverAsync(ScanSettings.ForFolder(At("scope")), [], new Progress<string>(), default);
        Assert.Equal(2, found.Projects.Count);
        Assert.Equal("python", Assert.Single(found.LocalInstallations).Id.TechnologyId);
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
            Assert.Equal("https://downloads.php.net/~windows/releases/", request.RequestUri!.AbsoluteUri);
            if (Fail) throw new HttpRequestException();
            return Task.FromResult(new HttpResponseMessage { Content = new StringContent("""
                <a href="php-8.3.9-nts-Win32-vs16-x64.zip">
                <a href="php-8.3.10-nts-Win32-vs17-x64.zip">
                <a href="php-8.3.11-Win32-vs16-x64.zip">
                <a href="php-8.3.12-nts-Win32-vs16-x86.zip">
                <a href="php-8.3.13RC1-nts-Win32-vs16-x64.zip">
                <a href="php-8.4.1-nts-Win32-vs16-x64.zip">
                """) });
        }
    }
}
