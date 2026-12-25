namespace SDKChecker.Core;

public interface IProjectFolder
{
    IEnumerable<string> Enumerate(string folder, CancellationToken token);
    Task<DotNetProject> ReadAsync(string path, CancellationToken token);
}

public interface IDesktopScan
{
    Task<ScanSnapshot?> RestoreAsync(CancellationToken token);
    Task<ScanSnapshot> RefreshAsync(string? folder, IProgress<string> progress, CancellationToken token);
}

public sealed class DesktopScan(TechnologyRegistry registry, IProjectFolder projects, IDesktopScanStore store)
    : IDesktopScan
{
    private const string EnvironmentId = "windows";
    private int scanning;

    public Task<ScanSnapshot?> RestoreAsync(CancellationToken token) => store.LoadLatestDesktopAsync(token);

    public async Task<ScanSnapshot> RefreshAsync(string? folder, IProgress<string> progress, CancellationToken token)
    {
        if (Interlocked.Exchange(ref scanning, 1) != 0)
            throw new InvalidOperationException("Refresh already running.");
        try
        {
            // Host probing and directory enumeration can block before the first asynchronous read.
            return await Task.Run(() => ScanAsync(folder, progress, token), token).ConfigureAwait(false);
        }
        finally
        {
            Volatile.Write(ref scanning, 0);
        }
    }

    private async Task<ScanSnapshot> ScanAsync(string? folder, IProgress<string> progress, CancellationToken token)
    {
        var started = DateTimeOffset.UtcNow;
        var observations = new List<InstallationObservation>();
        foreach (var id in new[] { "dotnet-sdk", "dotnet-runtime" })
        {
            token.ThrowIfCancellationRequested();
            var technology = registry.Find(id);
            var detector = technology?.Detector ?? throw new InvalidOperationException($"Missing detector for {id}.");
            progress.Report($"Discovering {technology.DisplayName} installations…");
            observations.AddRange(await detector.DetectAsync(EnvironmentId, token));
        }

        var results = new List<ProjectResult>();
        if (folder != null)
        {
            progress.Report("Looking for project files in the selected folder…");
            foreach (var path in projects.Enumerate(folder, token))
            {
                token.ThrowIfCancellationRequested();
                progress.Report($"Reading and matching project {results.Count + 1}…");
                var project = await projects.ReadAsync(path, token);
                results.Add(new(project, DotNetSdkMatcher.Match(project, EnvironmentId, observations, token)));
            }
        }

        token.ThrowIfCancellationRequested();
        progress.Report("Saving results…");
        var snapshot = new ScanSnapshot("desktop:windows:" + folder, started, DateTimeOffset.UtcNow,
            observations, results.Select(r => r.Match.Link).OfType<ProjectLink>().ToArray())
        {
            Desktop = new(folder, results)
        };
        if (!await store.SaveAsync(snapshot, ScanStatus.Successful, token))
            throw new InvalidOperationException("The scan could not be saved.");
        return snapshot;
    }
}
