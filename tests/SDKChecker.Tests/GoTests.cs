using System.Diagnostics;
using System.Text.Json;
using SDKChecker.Core;
using SDKChecker.Infrastructure;
using SDKChecker.Infrastructure.DotNet;
using SDKChecker.Infrastructure.Go;
using SDKChecker.Infrastructure.Storage;
using Xunit;

namespace SDKChecker.Tests;

public sealed class GoTests : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("SDKChecker-go-");
    private readonly Dictionary<string, string> env = [];
    private readonly Progress<string> progress = new();
    private string At(string relative) => Path.Combine(root.FullName, relative);
    public void Dispose() => root.Delete(true);

    private string Write(string relative, string text = "")
    {
        var path = At(relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    private string Home(string name, string version)
    {
        Write($@"{name}\bin\go.exe", "fixture");
        Write($@"{name}\VERSION", $"go{version}\ntime ignored");
        return At(name);
    }

    private GoDetector Detector() => new(k => env.GetValueOrDefault(k), At("programs"), At("profile"), At("data"),
        exe => File.ReadAllText(exe) == "fixture" ? "amd64" : null);

    [Theory]
    [InlineData("1.20rc2", "1.20")]
    [InlineData("1.21", "1.21beta1")]
    [InlineData("1.21rc2", "1.21rc10")]
    [InlineData("1.21rc10", "1.21.0")]
    [InlineData("1.22.9", "1.22.10")]
    public void GoOrdering(string earlier, string later)
    {
        Assert.True(GoVersion.Order(earlier) < GoVersion.Order(later));
        Assert.False(GoVersion.Tool("1.21"));
        Assert.False(GoVersion.Tool("1.22.03"));
        Assert.False(GoVersion.Tool("1.22.3rc1"));
    }

    [Fact]
    public async Task ShadowedHomesAndVersionedLaunchersRequireMatchingTrees()
    {
        env["GOROOT"] = Home(@"programs\Go", "1.22.3");
        var other = Home("other", "1.22.3");
        Write(@"shim\go.exe");
        Write(@"shim\go1.22.4.exe");
        Write(@"shim\go1.22.5.exe");
        Home(@"profile\sdk\go1.22.4", "1.22.3");
        env["PATH"] = $@"{At("shim")};{other}\bin;{env["GOROOT"]}\bin";
        var detector = Detector();
        var rows = await detector.DetectAsync("windows", default);
        Assert.DoesNotContain(rows, r => r.Source is GoVersion.FirstPath or GoVersion.Launcher);
        Assert.Equal(2, Inventory.FromObservations(rows).Count);
        Assert.Equal(4, Inventory.FromObservations(rows.Concat(await detector.DetectAsync("other", default))).Count);
        Write(@"other\VERSION", "go1.x");
        Write(@"programs\Go\bin\go.exe", "invalid");
        Assert.Empty(await detector.DetectAsync("windows", default));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => detector.DetectAsync("windows", new(true)));
    }

    [Fact]
    public async Task WorkspaceSwitchingAndEvidenceSurviveRestartWithoutProcesses()
    {
        Home("local", "1.21.9");
        env["PATH"] = $@"{At(@"local\bin")};{At("tools")}";
        Write(@"tools\go1.22.3.exe");
        Write(@"local\go.env", "GOTOOLCHAIN=auto");
        Write(@"data\go\env", "GOTOOLCHAIN=local");
        var work = Write(@"scope\go.work", "go 1.22.0\ntoolchain go1.22.3\nuse (\n ./a\n ./b\n)\nreplace old.test/lib => ./b");
        var a = Write(@"scope\a\go.mod", """
            module example.test/a
            go 1.21
            require (
                example.test/x v1.0.0
                example.test/y v2.0.0 // indirect
            )
            exclude example.test/x v1.0.1
            replace example.test/y v2.0.0 => example.test/z v2.1.0
            """);
        Write(@"scope\b\go.mod", "module example.test/b\ngo 1.21.1");
        Write(@"scope\a\go.sum", "private.test/only v1.2.3/go.mod h1:YWJj");
        Write(@"scope\a\vendor\modules.txt", "# example.test/x v1.0.0\n## explicit");
        Write(@"scope\a\vendor\go.mod", "module wrong");
        Write(@"scope\a\deep\Nested.csproj", "<Project/>");
        var spy = new RejectingProcess();
        var entry = DotNetDiscovery.CreateRegistry(() => [], spy, p => p, go: Detector()).Find("go.exe")!;
        Assert.Contains("go.work", entry.ProjectMarkers);
        var db = At("scan.db");
        var scan = new DesktopScan(new([entry]), new ProjectDiscovery(), new SqliteScanStore(db), new(new ReleaseSource(new HttpClient(new Recorded()))));
        var scope = new ScanSettings(false, [At("scope"), At(@"scope\a")], [], [a]);
        async Task<ProjectResult> Refresh()
        {
            await scan.RefreshAsync(scope, progress, default);
            var saved = (await new SqliteScanStore(db).LoadLatestDesktopAsync(default))!;
            Assert.Equal(4, saved.Desktop!.Projects.Count);
            return saved.Desktop.Projects.Single(p => p.Project.ProjectPath == a);
        }

        var local = await Refresh();
        Assert.Contains("fails minimum", local.Match.Evidence);
        Assert.Equal("GOENV", local.Project.Go!.Policy!.Source);
        env["GOENV"] = "off";
        var missing = await Refresh();
        Assert.Null(missing.Match.Link);
        Assert.Contains("download availability unknown", missing.Match.Evidence);
        Home(@"profile\sdk\go1.22.3", "1.22.3");
        var selected = await Refresh();
        Assert.Equal(SdkMatchStatus.Inferred, selected.Match.Status);
        var go = selected.Project.Go!;
        Assert.Equal(work, go.Workspace);
        Assert.Equal("1.21", go.Declared.Minimum);
        Assert.Equal("1.22.0", go.WorkspaceRules!.Minimum);
        Assert.Equal("go1.22.3", go.WorkspaceRules.Suggestion);
        Assert.Equal(["require", "require indirect", "exclude", "replace", "checksum only", "vendor listing"],
            go.Dependencies.Select(d => d.Kind));
        var saved = (await scan.RestoreAsync(default))!;
        Assert.Equal(3, UpdateImpact.Reverse(saved.Desktop!.Projects)[selected.Match.Link!.InstallationId].Count());
        Assert.Equal(3, saved.ProjectLinks.Count);
        Assert.Equal(2, saved.Desktop.Projects.Single(p => p.Project.ProjectPath == work).Project.Go!.Members.Count);
        env["GOWORK"] = "off";
        Assert.Equal(At("local"), (await Refresh()).Match.Link!.InstallationId.CanonicalLocation);
        env["GOWORK"] = work;
        env["GOTOOLCHAIN"] = "go1.22.3";
        Assert.Equal(selected.Match.Link.InstallationId, (await Refresh()).Match.Link!.InstallationId);
        env["GOWORK"] = At(@"outside\go.work");
        Assert.Null((await Refresh()).Match.Link);
        Assert.Equal(0, spy.Calls);
        var before = await scan.RestoreAsync(default);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => scan.RefreshAsync(scope, progress, new(true)));
        Assert.Equal(before!.CompletedAt, (await scan.RestoreAsync(default))!.CompletedAt);
        var partial = await scan.RefreshAsync(ScanSettings.InventoryOnly, progress, default);
        Assert.Empty(partial.ProjectLinks);
        Assert.All(partial.Desktop!.Projects, p => Assert.True(p.Stale));
        Assert.Empty(UpdateImpact.Reverse(partial.Desktop.Projects));
    }

    [Theory]
    [InlineData("../outside")]
    [InlineData("//user:secret@host/share")]
    [InlineData(@"\\server\share")]
    [InlineData("https://user:secret@host/path")]
    [InlineData("C:/external")]
    public async Task UnsafeDirectivesAndOversizedMetadataAreUnresolved(string path)
    {
        Write(@"scope\go.work", $"go 1.22\nuse {path}");
        Write(@"scope\go.mod", $"module safe\ngo 1.21\ngo 1.23\nreplace safe => {path}");
        Write(@"scope\go.sum", new string('x', 1024 * 1024 + 1));
        Write(@"scope\big\go.mod", new string('x', 1024 * 1024 + 1));
        var excluded = Write(@"scope\skip\go.mod", "module excluded");
        var vendor = Write(@"scope\vendor\go.mod", "module vendor");
        var scope = new ScanSettings(false, [At("scope")], [excluded], [vendor]);
        var found = await new ProjectDiscovery().DiscoverAsync(scope, [], progress, default);
        Assert.Single(found.Skipped);
        Assert.Equal(2, found.Projects.Count);
        Assert.All(found.Projects, p => Assert.True(p.Go!.Declared.Invalid));
        Assert.DoesNotContain("secret", JsonSerializer.Serialize(found));
        Assert.Contains(found.Projects, p => p.Go!.Issues.Any(i => i.Contains("go.sum")));
    }

    [Fact]
    public async Task MissingAmbiguousAndConflictingSelectionsStayUnlinked()
    {
        env["GOTOOLCHAIN"] = "path";
        var first = new InstallationObservation(new("windows", "go", At("default")), "1.21.9", "go.exe", GoVersion.FirstPath);
        var launcher = first with { Id = new("windows", "go", At("a")), Version = "1.22.0", Source = GoVersion.Launcher };
        var module = Write(@"scope\go.mod", "module fixture\ngo 1.22");
        var found = await new ProjectDiscovery().DiscoverAsync(ScanSettings.ForFolder(At("scope")), [], progress, default);
        ProjectResult Match(params InstallationObservation[] rows) =>
            new GoMatcher(found.Projects, rows, "windows", Detector(), default).Resolve(found.Projects.Single(), default);
        Assert.Contains("PATH only", Match(first).Match.Evidence);
        Assert.Equal(module, Match(first, launcher).Match.Link!.ProjectPath);
        var ambiguous = Match(first, launcher, launcher with { Id = new("windows", "go", At("b")) });
        Assert.Null(ambiguous.Match.Link);
        Assert.Equal(2, ambiguous.Match.Candidates.Count);
        Assert.Equal("Unresolved", Assert.Single(UpdateImpact.Reverse([ambiguous])[launcher.Id]).Confidence);
        Assert.Null(Match(first, launcher, launcher with { Version = "1.22.1" }).Match.Link);
        env["GOTOOLCHAIN"] = "go1.21.9+auto";
        Assert.NotNull(Match(first, launcher).Match.Link);
        env["GOTOOLCHAIN"] = "go1.22";
        Assert.Null(Match(first, launcher).Match.Link);
    }

    [Fact]
    public async Task JunctionAliasesCollapseAndLinkedMembersAndLockedMetadataStayUnverified()
    {
        var home = Home("real", "1.22.3");
        env["GOROOT"] = home;
        Write(@"real\go.mod", "module hidden");
        Write(@"scope\go.work", "go 1.22\nuse ./alias");
        Write(@"scope\go.mod", "module sample\nreplace sample => ./alias");
        var sum = Write(@"scope\go.sum", "private/dep v1.2.3 h1:YQ==");
        var alias = At(@"scope\alias");
        var start = new ProcessStartInfo("powershell.exe")
        {
            UseShellExecute = false, CreateNoWindow = true,
            ArgumentList = { "-NoProfile", "-NonInteractive", "-Command",
                "$ErrorActionPreference='Stop'; $null=New-Item -ItemType Junction -Path $env:TEST_LINK -Target $env:TEST_ROOT" }
        };
        start.Environment["TEST_LINK"] = alias;
        start.Environment["TEST_ROOT"] = home;
        using var process = Process.Start(start)!;
        await process.WaitForExitAsync();
        Assert.Equal(0, process.ExitCode);
        try
        {
            env["PATH"] = Path.Combine(alias, "bin");
            var installation = Assert.Single(Inventory.FromObservations(await Detector().DetectAsync("windows", default)));
            Assert.Equal(home, installation.Id.CanonicalLocation);
            Assert.Equal(2, installation.Evidence.Count);
            using var handle = File.Open(sum, FileMode.Open, FileAccess.Read, FileShare.None);
            var found = await new ProjectDiscovery().DiscoverAsync(ScanSettings.ForFolder(At("scope")), [], progress, default);
            Assert.Single(found.Skipped);
            Assert.Equal(2, found.Projects.Count);
            Assert.All(found.Projects, p => Assert.True(p.Go!.Declared.Invalid));
            Assert.Contains(found.Projects, p => p.Go!.Issues.Any(i => i.Contains("go.sum")));
        }
        finally { Directory.Delete(alias); }
    }

    [Fact]
    public async Task NearestWorkspaceMustListTheModuleAndPinsCannotSearchAboveTheirBoundary()
    {
        var outer = Write(@"scope\go.work", "go 1.22.0\nuse ./sub/app");
        Write(@"scope\sub\go.work", "go 1.21.1\nuse ./unrelated");
        Write(@"scope\sub\unrelated\go.mod", "module unrelated");
        var path = Write(@"scope\sub\app\go.mod", "module app\ngo 1.21.1\ntoolchain default");
        var home = Home("real", "1.21.9");
        env["PATH"] = Path.Combine(home, "bin");
        env["GOTOOLCHAIN"] = "auto";
        var detector = Detector();
        var rows = await detector.DetectAsync("windows", default);
        async Task<ProjectResult> Resolve(ScanSettings settings)
        {
            var found = await new ProjectDiscovery().DiscoverAsync(settings, [], progress, default);
            return new GoMatcher(found.Projects, rows, "windows", detector, default)
                .Resolve(found.Projects.Single(p => p.ProjectPath == path), default);
        }
        var all = ScanSettings.ForFolder(At("scope"));
        Assert.Contains("not listed", (await Resolve(all)).Match.Evidence);
        Assert.NotNull((await Resolve(ScanSettings.InventoryOnly with { Pins = [path] })).Match.Link);
        env["GOWORK"] = outer;
        var explicitWork = await Resolve(all);
        Assert.Equal(outer, explicitWork.Project.Go!.Workspace);
        Assert.Contains("go1.22.0 not observed", explicitWork.Match.Evidence);
        Assert.Null((await Resolve(ScanSettings.InventoryOnly with { Pins = [path] })).Match.Link);
    }

    private sealed class RejectingProcess : IDotNetProcess
    {
        public int Calls;
        public Task<ListingResult> ListAsync(string executable, string argument, CancellationToken token)
        {
            Calls++;
            throw new InvalidOperationException("No inspected tool may run.");
        }
    }

    private sealed class Recorded : HttpMessageHandler
    {
        public int Calls;
        public bool Offline;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Assert.Equal("https://go.dev/dl/?mode=json", request.RequestUri!.AbsoluteUri);
            Calls++;
            if (Offline) throw new HttpRequestException();
            return Task.FromResult(new HttpResponseMessage { Content = new StringContent("""
                [
                  {"version":"go1.23.0","stable":true,"files":[{"os":"windows","arch":"arm64","kind":"installer"}]},
                  {"version":"go1.24rc1","stable":true,"files":[{"os":"windows","arch":"amd64","kind":"archive"}]},
                  {"version":"go1.23.1","stable":false,"files":[]},
                  {"version":"go1.22.4","stable":true,"files":[{"os":"windows","arch":"amd64","kind":"archive"}]},
                  {"version":"go1.22.3","stable":true,"files":[{"os":"windows","arch":"amd64","kind":"installer"}]}
                ]
                """) });
        }
    }

    [Fact]
    public async Task AdvisoryChecksAreArchitectureScopedAndReuseOfflineTimestamps()
    {
        var handler = new Recorded();
        using var client = new HttpClient(handler);
        var source = new ReleaseSource(client);
        var checks = new ReleaseChecks(source);
        var online = ScanSettings.InventoryOnly with { OnlineChecks = true };
        var first = new InstallationObservation(new("windows", "go", At("local")), "1.22.3", "go.exe", GoVersion.FirstPath)
            { Architecture = "amd64" };
        var arm = first with { Id = new("windows", "go", At("arm")), Architecture = "arm64" };
        var go = new GoProject("private", new("1.22.0", null, false), [], [], [])
            { Policy = new("go1.22.3", "process", "off", "process"), Architecture = "amd64" };
        var project = new ProjectManifest(At("go.mod"), [], null, null) { Go = go };
        var owner = new ProjectResult(project, new(SdkMatchStatus.Inferred, "fixture", [first.Id], new(project.ProjectPath, first.Id, "fixture")));
        var disabled = await checks.CheckAsync(ScanSettings.InventoryOnly, [first], [owner], null, default);
        Assert.Empty(await source.FetchAsync(new("go", "amd64", "preview"), default));
        Assert.Empty(await source.FetchAsync(new("go", "private"), default));
        Assert.Equal(0, handler.Calls);
        var report = await checks.CheckAsync(online, [first, arm], [owner], disabled, default);
        Assert.Equal(2, handler.Calls);
        var row = report.Rows.Single(r => r.Target == first.Id);
        Assert.Equal("1.22.4", row.Verdict.LatestStable);
        Assert.Equal("1.22.3", row.Verdict.Compatible);
        Assert.Equal("1.23.0", report.Rows.Single(r => r.Target == arm.Id).Verdict.LatestStable);
        Assert.StartsWith("Incompatible", row.Impact);
        var target = new WinGetTarget(first.Id, "Fixture.Go", "winget", "user", "1.22.3", "1.22.4", true, false);
        Assert.Null(UpdatePreview.Evaluate(row, Inventory.FromObservations([first]).Single(), [target]).Target);
        Assert.Null(await new UpdateExecution(null!, null!).ExecuteAsync(target, true, default));
        handler.Offline = true;
        var offline = await checks.CheckAsync(online, [first], [owner], report, default);
        Assert.Equal(row.CheckedAt, offline.Rows.Single().CheckedAt);
        Assert.Equal("Offline · cached", offline.Rows.Single().Origin);
    }
}
