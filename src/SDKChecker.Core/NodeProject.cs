using SemRange = SemanticVersioning.Range;
using SemVersion = SemanticVersioning.Version;

namespace SDKChecker.Core;

public sealed record NodeRequirement(string Source, string Rule);

public sealed record NodeProject(string Language, IReadOnlyList<NodeRequirement> Requirements,
    string Manager, IReadOnlyList<string> ManagerEvidence, IReadOnlyList<string> Patterns,
    IReadOnlyList<string> Workspaces, string? Warning = null);

public static class NodeMatcher
{
    public static SdkMatch Match(ProjectManifest project, string environmentId,
        IEnumerable<InstallationObservation> observations, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var node = project.Node ?? throw new ArgumentException("Expected a Node.js project.");
        if (project.ReadError != null) return new(SdkMatchStatus.InvalidManifest, project.ReadError, [], null);
        if (node.Requirements.Count == 0)
            return new(SdkMatchStatus.MissingPin, "No Node.js requirement found within scope.", [], null);

        var ranges = new List<SemRange>();
        SemVersion? exact = null;
        foreach (var requirement in node.Requirements)
        {
            var rule = requirement.Rule.Trim();
            if (rule.StartsWith('v')) rule = rule[1..];
            if (rule.Length > 256 || rule.Split("||").Any(string.IsNullOrWhiteSpace)
                || !SemRange.TryParse(rule, out var range))
                return new(SdkMatchStatus.Unsupported, $"Unsupported Node.js rule from {requirement.Source}.", [], null);
            ranges.Add(range);
            if (SemVersion.TryParse(rule, out var pin)) exact = pin;
        }
        if (exact != null && ranges.Any(r => !r.IsSatisfied(exact)))
            return new(SdkMatchStatus.Ambiguous, "Conflicting Node.js pins or ranges.", [], null);

        var candidates = new List<InstallationId>();
        foreach (var install in Inventory.FromObservations(observations.Where(o =>
                     o.Id.EnvironmentId == environmentId && o.Id.TechnologyId == "nodejs")))
        {
            token.ThrowIfCancellationRequested();
            var versions = install.Evidence.Select(e => e.Version).Distinct().ToArray();
            if (versions.Length != 1 || !SemVersion.TryParse(versions[0] ?? "", out var version))
                return new(SdkMatchStatus.Unsupported, "Unknown or inconsistent Node.js inventory version.", [], null);
            if (ranges.All(r => r.IsSatisfied(version))) candidates.Add(install.Id);
        }
        const string evidence = "One installation satisfies all declared Node.js rules. Runtime use is unverified.";
        return candidates.Count switch
        {
            0 => new(SdkMatchStatus.Unavailable, "No detected installation satisfies all Node.js rules.", [], null),
            1 => new(SdkMatchStatus.Inferred, evidence, candidates, new(project.ProjectPath, candidates[0], evidence)),
            _ => new(SdkMatchStatus.Ambiguous, "Multiple compatible installations. PATH cannot prove project use.", candidates, null)
        };
    }
}
