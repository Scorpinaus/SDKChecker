namespace SDKChecker.Core;

public sealed record ScanSettings(bool AllFixed, IReadOnlyList<string> Roots,
    IReadOnlyList<string> Exclusions, IReadOnlyList<string> Pins)
{
    public bool OnlineChecks { get; init; }
    public string PublicPackages { get; init; } = "";
    public string PhpZipRoots { get; init; } = "";
    public string? MavenToolchainsPath { get; init; }
    public static ScanSettings InventoryOnly { get; } = new(false, [], [], []);
    public static ScanSettings ForFolder(string folder) => new(false, [folder], [], []);
}

public interface IScanSettingsStore
{
    Task<ScanSettings?> LoadSettingsAsync(CancellationToken token);
    Task SaveSettingsAsync(ScanSettings settings, CancellationToken token);
}

public sealed record DiscoveryResults(IReadOnlyList<ProjectManifest> Projects,
    IReadOnlyList<ProjectResult> Stale, IReadOnlyList<string> Skipped)
{
    public IReadOnlyList<InstallationObservation> LocalInstallations { get; init; } = [];
    public IReadOnlyList<MavenToolchain> MavenToolchains { get; init; } = [];
}

public interface IProjectDiscovery
{
    Task<DiscoveryResults> DiscoverAsync(ScanSettings settings, IReadOnlyList<ProjectResult> previous,
        IProgress<string> progress, CancellationToken token);
}

public interface IDesktopScan
{
    Task<ScanSnapshot?> RestoreAsync(CancellationToken token);
    Task<ScanSnapshot> RefreshAsync(ScanSettings settings, IProgress<string> progress, CancellationToken token);
}

public sealed class DesktopScan(TechnologyRegistry registry, IProjectDiscovery projects, IDesktopScanStore store,
    ReleaseChecks? checks = null)
    : IDesktopScan
{
    private const string EnvironmentId = "windows";
    private int scanning;

    public Task<ScanSnapshot?> RestoreAsync(CancellationToken token) => store.LoadLatestDesktopAsync(token);

    public async Task<ScanSnapshot> RefreshAsync(ScanSettings settings, IProgress<string> progress, CancellationToken token)
    {
        if (Interlocked.Exchange(ref scanning, 1) != 0)
            throw new InvalidOperationException("Refresh already running.");
        try
        {
            // Host probing and directory enumeration can block before the first asynchronous read.
            return await Task.Run(() => ScanAsync(settings, progress, token), token).ConfigureAwait(false);
        }
        finally
        {
            Volatile.Write(ref scanning, 0);
        }
    }

    private async Task<ScanSnapshot> ScanAsync(ScanSettings settings, IProgress<string> progress, CancellationToken token)
    {
        var started = DateTimeOffset.UtcNow;
        var observations = new List<InstallationObservation>();
        var warnings = new List<string>();
        foreach (var technology in registry.Entries.Where(t => t.Capabilities.HasFlag(TechnologyCapabilities.InstallationDiscovery)))
        {
            token.ThrowIfCancellationRequested();
            var id = technology.Id;
            var detector = technology.Detector ?? throw new InvalidOperationException($"Missing detector for {id}.");
            progress.Report($"Discovering {technology.DisplayName} installations…");
            observations.AddRange(detector is IPhpInventory phpInventory
                ? await phpInventory.DetectAsync(EnvironmentId, token, warnings.Add, settings.PhpZipRoots)
                : await detector.DetectAsync(EnvironmentId, token, warnings.Add));
        }

        FlutterProject.MergeBundles(observations);
        var previous = await RestoreAsync(token);
        var found = await projects.DiscoverAsync(settings, previous?.Desktop?.Projects ?? [], progress, token);
        var composerIds = observations.Where(o => o.Id.TechnologyId == ComposerProject.Id &&
                o.Id.EnvironmentId == EnvironmentId).Select(o => o.Id)
            .DistinctBy(id => id.CanonicalLocation, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(id => id.CanonicalLocation, StringComparer.OrdinalIgnoreCase);
        foreach (var local in found.LocalInstallations)
        {
            token.ThrowIfCancellationRequested();
            observations.Add(local.Composer != null && local.Id.EnvironmentId == EnvironmentId &&
                composerIds.TryGetValue(local.Id.CanonicalLocation, out var id) ? local with { Id = id } : local);
        }
        progress.Report($"Matching {found.Projects.Count} projects…");
        var results = new List<ProjectResult>();
        RustSettings? rust = null;
        GoMatcher? go = null;
        foreach (var project in found.Projects)
        {
            token.ThrowIfCancellationRequested();
            if (project.Cpp is { } cpp)
            {
                results.Add(cpp.Resolve(project, observations, EnvironmentId));
                continue;
            }
            if (project.Php is { } phpProject)
            {
                var isolation = (registry.Find(PhpVersion.Id)?.Detector as IPhpInventory)?.Isolation(project.ProjectPath, token);
                var php = phpProject with { Isolation = isolation };
                results.Add(new(project with { Php = php }, php.Match(project.ProjectPath, observations, EnvironmentId))
                {
                    ComposerMatch = php.Composer?.Match(project.ProjectPath, observations, EnvironmentId)
                });
                continue;
            }
            if (project.Dart is { } dart)
            {
                results.Add(dart.Resolve(project, observations, EnvironmentId));
                continue;
            }
            if (project.Rust != null)
            {
                rust ??= (registry.Find(RustVersion.Id)?.Detector as IRustSettings)?.ReadSettings(token)
                    ?? new(null, null, null, new Dictionary<string, string>());
                results.Add(RustVersion.Resolve(project, rust, observations, EnvironmentId, token));
                continue;
            }
            if (project.Go != null)
            {
                go ??= new(found.Projects, observations, EnvironmentId, registry.Find(GoVersion.Id)?.Detector as IGoSettings, token);
                results.Add(go.Resolve(project, token));
                continue;
            }
            if (project.Gradle != null)
            {
                results.Add(GradleMatcher.Resolve(project, EnvironmentId, observations, token));
                continue;
            }
            results.Add(new ProjectResult(project, project switch
            {
                { Maven: not null } => MavenMatcher.Match(project, EnvironmentId, observations, token),
                { Java: not null } => JavaMatcher.Match(project, EnvironmentId, observations, token),
                { Python: { } python } => python.Match(project.ProjectPath),
                { Node: not null } => NodeMatcher.Match(project, EnvironmentId, observations, token),
                _ => DotNetSdkMatcher.Match(project, EnvironmentId, observations, token)
            })
            {
                MavenJdkMatch = project.Maven == null ? null :
                    MavenMatcher.MatchJdk(project, EnvironmentId, observations, found.MavenToolchains, token)
            });
        }
        // Retain historical evidence, but never link stale projects to today's inventory.
        var links = results.SelectMany(r => r.Matches()).Select(m => m.Link).OfType<ProjectLink>().ToArray();
        results.AddRange(found.Stale);
        token.ThrowIfCancellationRequested();
        if (settings.OnlineChecks) progress.Report("Checking stable releases…");
        var releases = checks == null ? previous?.Desktop?.Releases :
            await checks.CheckAsync(settings, observations, results, previous?.Desktop?.Releases, token);
        token.ThrowIfCancellationRequested();
        progress.Report("Saving results…");
        var snapshot = new ScanSnapshot("desktop:workspace", started, DateTimeOffset.UtcNow, observations, links)
        {
            Desktop = new(null, results) { Releases = releases, Settings = settings, Skipped = [.. warnings, .. found.Skipped] }
        };
        if (!await store.SaveAsync(snapshot, ScanStatus.Successful, token))
            throw new InvalidOperationException("The scan could not be saved.");
        return snapshot;
    }
}
