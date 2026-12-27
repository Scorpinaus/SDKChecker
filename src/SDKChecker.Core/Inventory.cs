namespace SDKChecker.Core;

// Providers supply canonical identifiers and locations using the target environment's rules.
public sealed record InstallationId
{
    public string EnvironmentId { get; }
    public string TechnologyId { get; }
    public string CanonicalLocation { get; }

    public InstallationId(string environmentId, string technologyId, string canonicalLocation)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(environmentId);
        ArgumentException.ThrowIfNullOrWhiteSpace(technologyId);
        ArgumentException.ThrowIfNullOrWhiteSpace(canonicalLocation);

        EnvironmentId = environmentId;
        TechnologyId = technologyId;
        CanonicalLocation = canonicalLocation;
    }
}

public sealed record InstallationObservation(
    InstallationId Id,
    string? Version,
    string ObservedLocation,
    string Source)
{
    public string? Architecture { get; init; }
    public string? ComponentName { get; init; }
    public CppInstallation? Cpp { get; init; }
    public ComposerInstallation? Composer { get; init; }
    public PhpInstallation? Php { get; init; }
    public FlutterInstallation? Flutter { get; init; }
    public DartInstallation? Dart { get; init; }
    public RustInstallation? Rust { get; init; }
    public JavaInstallation? Java { get; init; }
}

public sealed record Installation(
    InstallationId Id,
    IReadOnlyList<InstallationObservation> Evidence)
{
    public IEnumerable<string> Aliases => Evidence
        .Select(observation => observation.ObservedLocation)
        .Where(location => location != Id.CanonicalLocation)
        .Distinct();
}

public static class Inventory
{
    public static IReadOnlyList<Installation> FromObservations(IEnumerable<InstallationObservation> observations)
        => observations
            .GroupBy(observation => observation.Id)
            .Select(group => new Installation(group.Key, group.Distinct().ToArray()))
            .ToArray();
}
