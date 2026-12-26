using SDKChecker.Core;
using SDKChecker.Infrastructure;
using SDKChecker.Infrastructure.Python;
using SDKChecker.Infrastructure.Storage;
using Xunit;

namespace SDKChecker.Tests;

public sealed class PythonTests : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory();
    private readonly Progress<string> progress = new();
    public void Dispose() => root.Delete(true);

    private string Put(string relative, string content = "")
    {
        var file = Path.GetFullPath(relative, root.FullName);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, content);
        return file;
    }

    private string EnvironmentFolder(string relative, string config = "version = 3.14.4")
    {
        var folder = Path.GetDirectoryName(Put($"{relative}/pyvenv.cfg", config))!;
        var file = Put($"{relative}/Scripts/python.exe");
        // A PE stand-in for a redirector with no Python version resource. Never launched.
        File.Copy(Environment.ProcessPath!, file, true);
        return folder;
    }

    private DesktopScan Open(PythonDetector detector) => new(
        new TechnologyRegistry([TechnologyRegistry.BuiltIn.Find("python")! with { Detector = detector }]),
        new ProjectDiscovery(), new SqliteScanStore(Path.Combine(root.FullName, "scan.db")));

    [Fact]
    public async Task ExplicitWorkspaceDefaultSurvivesRestartAndNeverFollowsExternalSettings()
    {
        EnvironmentFolder("app/.venv");
        EnvironmentFolder("app/venv");
        Put("app/requirements.txt");
        const string file = "app/.vscode/settings.json";
        Put(file, """{"python.defaultInterpreterPath":"${workspaceFolder}/.venv/Scripts/python.exe",}""");
        var scan = Open(new(null, null));
        var settings = ScanSettings.ForFolder(root.FullName);
        await scan.RefreshAsync(settings, progress, default);
        var saved = (await scan.RestoreAsync(default))!;
        var id = Assert.Single(saved.ProjectLinks).InstallationId;
        Assert.Contains(".venv", id.CanonicalLocation, StringComparison.OrdinalIgnoreCase);
        var projects = saved.Desktop!.Projects;
        Assert.Equal(SdkMatchStatus.Confirmed, Assert.Single(projects).Match.Status);
        Assert.Equal("Confirmed", Assert.Single(UpdateImpact.Reverse(projects)[id]).Confidence);
        Assert.Empty((await scan.RefreshAsync(settings with { Exclusions = [Path.Combine(root.FullName, "app/.vscode")] },
            progress, default)).ProjectLinks);
        Put(file, """{"python.defaultInterpreterPath":"../outside/python.exe"}""");
        var unknown = await scan.RefreshAsync(settings, progress, default);
        Assert.Empty(unknown.ProjectLinks);
        Assert.Equal(2, unknown.Observations.Count);
        Assert.Equal("Unresolved", Assert.Single(UpdateImpact.Reverse(unknown.Desktop!.Projects)[id]).Confidence);
    }

    [Fact]
    public async Task SameVersionEnvironmentsMergeOnlyTheirOwnEvidenceAndRestore()
    {
        var first = EnvironmentFolder("a/.venv");
        var second = EnvironmentFolder("b/venv");
        var a = Put("a/pyproject.toml");
        Put("a/requirements.txt");
        Put("a/.venv/Lib/pyproject.toml");
        var b = Put("b/requirements.txt");
        var detector = new PythonDetector($"\"{first}/Scripts\";{second}/Scripts", second);
        var scope = new ScanSettings(false, [root.FullName, Path.GetDirectoryName(a)!], [], []);
        await Open(detector).RefreshAsync(scope, progress, default);
        var saved = (await Open(detector).RestoreAsync(default))!;
        Assert.Equal(2, saved.Desktop!.Projects.Count);
        Assert.All(saved.Desktop.Projects, result => Assert.NotNull(result.Project.Python));
        var inventory = Inventory.FromObservations(saved.Observations);
        Assert.Equal(2, inventory.Count);
        Assert.All(inventory, item => Assert.All(item.Evidence, e => Assert.Equal("3.14.4", e.Version)));
        var active = Assert.Single(saved.Observations, o => o.Source.StartsWith("Active"));
        Assert.Equal(a, saved.ProjectLinks.Single(l => l.InstallationId == active.Id).ProjectPath);
        var hinted = Assert.Single(saved.Observations, o => o.Source.StartsWith("VIRTUAL_ENV"));
        Assert.Equal(b, saved.ProjectLinks.Single(l => l.InstallationId == hinted.Id).ProjectPath);
        var stale = await Open(detector).RefreshAsync(ScanSettings.InventoryOnly, progress, default);
        Assert.Empty(stale.ProjectLinks);
        Assert.All(stale.Desktop!.Projects, p => Assert.True(p.Stale));
    }

    [Fact]
    public async Task MissingPinnedInterpreterDoesNotFallBackToPath()
    {
        var marker = Put("app/pyproject.toml");
        Put("app/.venv/pyvenv.cfg", "version = 3.11");
        var active = EnvironmentFolder("external", "version_info = 3.11");
        var scan = Open(new($"{active}/Scripts", null));
        var snapshot = await scan.RefreshAsync(new(false, [], [], [marker]), progress, default);
        Assert.Single(snapshot.Observations);
        Assert.Empty(snapshot.ProjectLinks);
        var result = Assert.Single(snapshot.Desktop!.Projects);
        Assert.Equal(SdkMatchStatus.Unavailable, result.Match.Status);
        Assert.Contains("Missing", Assert.Single(result.Project.Python!.Issues));
    }

    [Fact]
    public async Task CompetingEnvironmentsAndExclusionDoNotGuessFromPath()
    {
        var marker = Put("app/requirements.txt");
        var first = EnvironmentFolder("app/venv");
        EnvironmentFolder("app/.venv");
        var scan = Open(new(null, null));
        var scope = ScanSettings.ForFolder(root.FullName);
        var both = await scan.RefreshAsync(scope, progress, default);
        Assert.Equal(SdkMatchStatus.Ambiguous, Assert.Single(both.Desktop!.Projects).Match.Status);
        Assert.Empty(both.ProjectLinks);
        var one = await scan.RefreshAsync(scope with { Exclusions = [first] }, progress, default);
        Assert.Equal(marker, Assert.Single(one.ProjectLinks).ProjectPath);
        Assert.Single(one.Observations);
    }

    [Fact]
    public async Task PinSwitchKeepsOneProjectAndBlocksEnvironmentContents()
    {
        EnvironmentFolder("app/.venv");
        var primary = Put("app/pyproject.toml");
        var alternate = Put("app/requirements.txt");
        var dependency = Put("app/.venv/Lib/requirements.txt");
        var scan = Open(new(null, null));
        var scope = ScanSettings.ForFolder(root.FullName);
        var initial = await scan.RefreshAsync(scope, progress, default);
        Assert.Equal(primary, Assert.Single(initial.ProjectLinks).ProjectPath);
        var updated = await scan.RefreshAsync(scope with { Pins = [alternate, dependency] }, progress, default);
        Assert.Equal(alternate, Assert.Single(updated.Desktop!.Projects).Project.ProjectPath);
        Assert.Contains("Virtual environment excluded", Assert.Single(updated.Desktop.Skipped));
    }

    [Fact]
    public async Task InvalidExecutableCannotCreateALink()
    {
        Put("app/pyproject.toml");
        Put("app/.venv/pyvenv.cfg", "version = 3.14.4");
        Put("app/.venv/Scripts/python.exe", "invalid");
        var saved = await Open(new(null, null)).RefreshAsync(ScanSettings.ForFolder(root.FullName), progress, default);
        Assert.Empty(saved.Observations);
        Assert.Empty(saved.ProjectLinks);
        Assert.Single(Assert.Single(saved.Desktop!.Projects).Project.Python!.Issues);
    }

    [Theory]
    [InlineData("version = nonsense")]
    [InlineData("home = C:/missing")]
    public async Task InvalidFirstEnvironmentShadowsLaterPathEntries(string config)
    {
        var first = EnvironmentFolder("broken", config);
        var second = EnvironmentFolder("valid");
        var warnings = new List<string>();
        var rows = await new PythonDetector($"{first}/Scripts;{second}/Scripts", null)
            .DetectAsync("windows", default, warnings.Add);
        Assert.Contains("pyvenv.cfg", Assert.Single(warnings));
        Assert.DoesNotContain("Active", Assert.Single(rows).Source);
    }

    [Fact]
    public async Task CancelledBeforeRegistry()
    {
        var detector = new PythonDetector(null, null, (_, _) => Assert.Fail());
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            detector.DetectAsync("windows", new CancellationToken(true)));
    }
}
