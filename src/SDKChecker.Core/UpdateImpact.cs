namespace SDKChecker.Core;

public sealed record ProjectUse(string Path, string Confidence, string Evidence);

public static class UpdateImpact
{
    public static string Confidence(SdkMatch match) =>
        match.Link == null ? "Unresolved" : match.Status == SdkMatchStatus.Confirmed ? "Confirmed" : "Inferred";

    public static ILookup<InstallationId, ProjectUse> Reverse(IEnumerable<ProjectResult> projects)
    {
        return projects.Where(p => !p.Stale).SelectMany(p => p.Matches().SelectMany(match =>
        {
            var use = new ProjectUse(p.Project.ProjectPath, Confidence(match), match.Evidence);
            var ids = match.Link is { } link ? [link.InstallationId] : match.Candidates;
            return ids.Distinct().Select(id => (id, use));
        })).ToLookup(pair => pair.id, pair => pair.use);
    }

    // The WI-012 verdict also considers the current version. Evaluate the proposal independently.
    internal static string Explain(string source, string? rule, string? proposed, Func<string, bool?>? constraint)
    {
        if (source == "python") return "Unknown · interpreter constraints were not evaluated";
        if (rule == null) return "Unknown · no project constraint available";
        if (proposed == null) return "Unknown · no stable release metadata available";
        var permits = constraint == null ? ReleaseRules.Allowed(source, rule, proposed) : constraint(proposed);
        return permits switch
        {
            false => $"Incompatible · {rule} excludes {proposed}",
            true => $"Allowed by rule · {rule} accepts {proposed}",
            null => $"Unknown · unsupported or conflicting constraint {rule}"
        };
    }
}
