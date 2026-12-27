namespace SDKChecker.Core;

public enum ScanStatus { Partial, Successful, Cancelled, Failed }

public sealed record ProjectLink(string ProjectPath, InstallationId InstallationId, string Evidence);

public sealed record ScanSnapshot(
    string Scope,
    DateTimeOffset StartedAt,
    DateTimeOffset CompletedAt,
    IReadOnlyList<InstallationObservation> Observations,
    IReadOnlyList<ProjectLink> ProjectLinks)
{
    public DesktopResults? Desktop { get; init; }
}

public sealed record DesktopResults(string? Folder, IReadOnlyList<ProjectResult> Projects)
{
    public ReleaseReport? Releases { get; init; }
    public ScanSettings? Settings { get; init; }
    public IReadOnlyList<string> Skipped { get; init; } = [];
}
public sealed record ProjectResult(ProjectManifest Project, SdkMatch Match)
{
    public bool Stale { get; init; }
    public IReadOnlyList<SdkMatch> AdditionalCppMatches { get; init; } = [];
    public SdkMatch? ComposerMatch { get; init; }
    public SdkMatch? BundledDart { get; init; }
    public SdkMatch? MavenJdkMatch { get; init; }

    public SdkMatch? GradleRuntime { get; init; }
    public SdkMatch? GradleCompiler { get; init; }

    internal IEnumerable<SdkMatch> Matches() =>
        new[] { Match, ComposerMatch, BundledDart, MavenJdkMatch, GradleRuntime, GradleCompiler }.OfType<SdkMatch>().Concat(AdditionalCppMatches);
}

public interface IDesktopScanStore : IScanStore
{
    Task<ScanSnapshot?> LoadLatestDesktopAsync(CancellationToken token);
}

public interface IScanStore
{
    Task<ScanSnapshot?> LoadAsync(string scope, CancellationToken cancellationToken);

    // Returns false for incomplete scans. Only a committed replacement returns true.
    Task<bool> SaveAsync(ScanSnapshot snapshot, ScanStatus status, CancellationToken cancellationToken);
}
