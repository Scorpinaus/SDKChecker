using System.Text.RegularExpressions;

namespace SDKChecker.Core;

public sealed record SdkRequirement(string? Version, string? RollForward, bool? AllowPrerelease);

public record ProjectManifest(string ProjectPath, IReadOnlyList<string> TargetFrameworks,
    string? GlobalJsonPath, SdkRequirement? Sdk, string? ReadError = null, string? UnsupportedRule = null)
{
    public PythonProject? Python { get; init; }
    public DependencyReport? Dependencies { get; init; }
    public NodeProject? Node { get; init; }
    public JavaProject? Java { get; init; }
    public PhpProject? Php { get; init; }
    public DartProject? Dart { get; init; }
    public RustProject? Rust { get; init; }
    public CppProject? Cpp { get; init; }
    public GoProject? Go { get; init; }
    public GradleProject? Gradle { get; init; }
    public MavenProject? Maven { get; init; }
}

public sealed record DotNetProject(string ProjectPath, IReadOnlyList<string> TargetFrameworks,
    string? GlobalJsonPath, SdkRequirement? Sdk, string? ReadError = null, string? UnsupportedRule = null)
    : ProjectManifest(ProjectPath, TargetFrameworks, GlobalJsonPath, Sdk, ReadError, UnsupportedRule);

public interface IDotNetProjectReader
{
    Task<DotNetProject> ReadAsync(string projectPath, CancellationToken cancellationToken);
}

public enum SdkMatchStatus { Inferred, MissingPin, Unavailable, Ambiguous, Unsupported, InvalidManifest, Confirmed }

public sealed record SdkMatch(SdkMatchStatus Status, string Evidence,
    IReadOnlyList<InstallationId> Candidates, ProjectLink? Link);

public static class DotNetSdkMatcher
{
    private static readonly Regex FullVersion = new(
        @"\A(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)(?:-[a-zA-Z0-9-]+(?:\.[a-zA-Z0-9-]+)*)?\z",
        RegexOptions.NonBacktracking);

    private static Version? Parse(string? value)
        => value != null && FullVersion.IsMatch(value) && Version.TryParse(value.Split('-')[0], out var v)
            ? v : null;

    public static SdkMatch Match(ProjectManifest project, string environmentId,
        IEnumerable<InstallationObservation> observations, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (project.ReadError != null) return new(SdkMatchStatus.InvalidManifest, project.ReadError, [], null);
        var sdk = project.Sdk;
        var policy = sdk?.RollForward ?? "patch";
        var source = project.GlobalJsonPath ?? "No global.json";
        var evidence = $"{source} | version={sdk?.Version ?? "(none)"} | rollForward={policy} | " +
            $"allowPrerelease={sdk?.AllowPrerelease?.ToString() ?? "True (CLI default)"}";

        SdkMatch Failure(SdkMatchStatus status, string reason) => new(status, $"{evidence} | {reason}", [], null);

        if (project.UnsupportedRule != null)
            return new(SdkMatchStatus.Unsupported, $"{(sdk == null ? project.ProjectPath : evidence)} | {project.UnsupportedRule}", [], null);
        if (sdk?.Version == null || project.GlobalJsonPath == null)
            return new(SdkMatchStatus.MissingPin, $"{source} | No explicit SDK pin.", [], null);
        var requested = Parse(sdk.Version);
        if (requested == null)
            return Failure(SdkMatchStatus.Unsupported, "Expected a full SDK version.");
        var rule = policy.ToLowerInvariant();
        if (rule is not ("disable" or "patch" or "feature" or "minor" or "major" or
            "latestpatch" or "latestfeature" or "latestminor" or "latestmajor"))
            return Failure(SdkMatchStatus.Unsupported, "Unsupported rollForward policy.");
        if (sdk.Version.Contains('-') && (rule != "disable" || sdk.AllowPrerelease == false))
            return Failure(SdkMatchStatus.Unsupported, "Preview pins require disable and enabled previews.");

        // Discovery records one listing source per host. A different host can resolve a different version.
        var hosts = new Dictionary<string, List<(Version Version, InstallationId Id)>>();
        var versions = new Dictionary<InstallationId, string>();
        foreach (var row in observations)
        {
            token.ThrowIfCancellationRequested();
            if (row.Id.EnvironmentId != environmentId || row.Id.TechnologyId != "dotnet-sdk") continue;
            var v = Parse(row.Version);
            if (v == null || versions.TryGetValue(row.Id, out var previous) && previous != row.Version)
                return Failure(SdkMatchStatus.Unsupported, "Unknown or conflicting SDK inventory version.");
            versions[row.Id] = row.Version!;
            if (rule == "disable")
            {
                if (row.Version != sdk.Version) continue;
            }
            else
            {
                if (v < requested || !InScope(v, requested, rule)) continue;
                if (row.Version!.Contains('-'))
                {
                    if (sdk.AllowPrerelease == false || v == requested) continue;
                    return Failure(SdkMatchStatus.Unsupported, "Preview ordering is unsupported.");
                }
            }
            if (!hosts.TryGetValue(row.Source, out var entries)) hosts[row.Source] = entries = [];
            entries.Add((v, row.Id));
        }

        var winners = new HashSet<InstallationId>();
        foreach (var entries in hosts.Values)
        {
            token.ThrowIfCancellationRequested();
            var selected = Select(entries.Select(e => e.Version), requested, rule);
            foreach (var entry in entries.Where(e => e.Version == selected)) winners.Add(entry.Id);
        }
        if (winners.Count == 0)
            return Failure(SdkMatchStatus.Unavailable, $"No compatible SDK discovered in {environmentId}.");
        if (winners.Count > 1)
            return new(SdkMatchStatus.Ambiguous, $"{evidence} | Multiple installations match.", [.. winners], null);

        var id = winners.Single();
        evidence += $" | Inferred SDK {versions[id]}";
        return new(SdkMatchStatus.Inferred, evidence, [id], new(project.ProjectPath, id, evidence));
    }

    private static (int, int, int) Band(Version v) => (v.Major, v.Minor, v.Build / 100);

    private static bool InScope(Version v, Version pin, string rule) => rule switch
    {
        "patch" or "latestpatch" => Band(v) == Band(pin),
        "feature" or "latestfeature" => v.Major == pin.Major && v.Minor == pin.Minor,
        "minor" or "latestminor" => v.Major == pin.Major,
        _ => true
    };

    private static Version Select(IEnumerable<Version> versions, Version pin, string rule)
    {
        if (rule == "patch" && versions.Contains(pin)) return pin;
        if (rule is "feature" or "minor" or "major")
        {
            var nearest = versions.Min(Band);
            return versions.Where(v => Band(v) == nearest).Max()!;
        }
        return versions.Max()!;
    }
}
