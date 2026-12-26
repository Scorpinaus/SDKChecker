#if DEBUG
using SDKChecker.Core;

namespace SDKChecker.Desktop;

// Inventory and settings stay in memory. Only simulation history is persisted.
public enum SimulationMode { Success, Changed, Failure, Mismatch }

public sealed class UpdateSimulation(SimulationMode mode = SimulationMode.Success, int delayMs = 0)
    : IDesktopScan, IScanSettingsStore, IReleaseSource, ISimulatedWinGet
{
    private static readonly InstallationId Node = new("windows", "nodejs", @"C:\Fixture\Node\node.exe");
    private static readonly InstallationId Other = new("windows", "nodejs", @"C:\Fixture\Other\node.exe");
    public IReadOnlyList<WinGetTarget> Targets { get; private set; } =
    [
        new(Node, "Fixture.Node", "winget", "machine", "20.0.0", "22.0.0", true, true),
        new(Other, "Fixture.Other", "winget", "user", "18.0.0", "22.0.0", true, false),
        new(Other, "Fixture.Alternate", "winget", "user", "18.0.0", "22.0.0", true, null)
    ];

    public async Task<UpdateProbe> RescanAsync(CancellationToken token)
    {
        if (mode == SimulationMode.Changed)
            Targets = [Targets[0] with { OwnershipVerified = false }, .. Targets.Skip(1)];
        return new(await BuildAsync(token), Targets);
    }

    public async Task<ProcessResult> RunAsync(WinGetTarget target, CancellationToken token)
    {
        await Task.Delay(delayMs, token);
        token.ThrowIfCancellationRequested();
        if (target != Targets[0] || mode == SimulationMode.Failure)
            return new(42, "", "token=fixture-secret");
        if (mode == SimulationMode.Success)
            Targets = [target with { Installed = target.Proposed }, .. Targets.Skip(1)];
        return new(0, "", "");
    }

    private ScanSettings settings = ScanSettings.InventoryOnly;
    public Task<ScanSettings?> LoadSettingsAsync(CancellationToken token) => Task.FromResult<ScanSettings?>(settings);
    public Task SaveSettingsAsync(ScanSettings value, CancellationToken token)
    {
        settings = value;
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<string>> FetchAsync(ReleaseKey key, CancellationToken token) =>
        throw new InvalidOperationException("Simulation is offline.");

    public async Task<ScanSnapshot?> RestoreAsync(CancellationToken token) => await BuildAsync(token);
    public Task<ScanSnapshot> RefreshAsync(ScanSettings value, IProgress<string> progress, CancellationToken token) =>
        BuildAsync(token);

    private async Task<ScanSnapshot> BuildAsync(CancellationToken token)
    {
        InstallationObservation[] tools = Targets.DistinctBy(t => t.Installation).Select(t =>
            new InstallationObservation(t.Installation, t.Installed, t.Installation.CanonicalLocation, "Simulation")).ToArray();
        var project = new ProjectManifest(@"C:\Fixture\App\package.json", [], null, null)
        {
            Node = new("JavaScript", [new("engines", "^20")], "npm", [], [], []),
            Dependencies = new([], [new("demo", "^1", "1.0.0", "1.0.0", DependencyStatus.Unverified, false, "Simulation")], [])
        };
        var match = NodeMatcher.Match(project, "windows", tools, token);
        ProjectResult[] projects = [new(project, match)];
        var now = DateTimeOffset.UtcNow;
        ReleaseCache[] cache = [new(new("nodejs", "nodejs"), ["22.0.0"], now), new(new("npm", "demo"), ["2.0.0"], now)];
        var report = await new ReleaseChecks(this).CheckAsync(ScanSettings.InventoryOnly with { PublicPackages = "npm:demo" },
            tools, projects, new(cache, []), token);
        return new("simulation", now, now, tools, match.Link == null ? [] : [match.Link])
            { Desktop = new(null, projects) { Releases = report } };
    }
}
#endif
