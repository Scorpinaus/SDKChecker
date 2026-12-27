namespace SDKChecker.Core;

public sealed record GoPolicy(string Toolchain, string Source, string Work, string WorkSource);

public interface IGoSettings
{
    GoPolicy ReadPolicy(InstallationObservation? first, CancellationToken token);
}

public sealed record GoRules(string? Minimum, string? Suggestion, bool Invalid)
{
    public string Description => $"go {Minimum ?? "unspecified"} · toolchain {Suggestion ?? "implicit"}" +
        (Invalid ? " · invalid or incomplete" : "");
}

public sealed record GoDependency(string Kind, string Module, string? Version, string? Replacement = null);

public sealed record GoProject(string? Module, GoRules Declared, IReadOnlyList<string> Members,
    IReadOnlyList<GoDependency> Dependencies, IReadOnlyList<string> Issues)
{
    public string? Workspace { get; init; }
    public GoRules? WorkspaceRules { get; init; }
    public GoPolicy? Policy { get; init; }
    public bool UnknownWorkspace { get; init; }
    public string? Architecture { get; init; }

    private GoRules Effective => WorkspaceRules ?? Declared;
    private string? Fixed => GoVersion.Named(Policy?.Toolchain);
    public string Rule => (WorkspaceRules == null ? "Module " : "Workspace ") + Effective.Description +
        $" · GOTOOLCHAIN={Policy?.Toolchain ?? "unknown"}" +
        (Policy?.Toolchain is "local" || Fixed != null ? "" : " · switching possible");

    public bool? Allows(string proposed)
    {
        if (!GoVersion.Stable(proposed) || Effective.Invalid || UnknownWorkspace) return null;
        if (GoVersion.Order(Effective.Minimum) is { Minor: >= 21 } minimum && GoVersion.Order(proposed) < minimum)
            return false;
        if (Fixed != null && proposed != Fixed) return false;
        if (Effective.Minimum != null && GoVersion.Order(proposed) < GoVersion.Order(Effective.Minimum)) return null;
        if (Policy?.Toolchain is null or "unknown" || Declared.Invalid ||
            GoVersion.Order(Declared.Minimum) > GoVersion.Order(Effective.Minimum)) return null;
        if (Policy.Toolchain != "local" && Fixed == null &&
            (GoVersion.Order(proposed) < GoVersion.Order(GoVersion.Named(Effective.Suggestion)) ||
             GoVersion.Order(proposed) < GoVersion.Order(GoVersion.Named(Policy.Toolchain.Split('+')[0])))) return null;
        return Effective.Minimum == null && Fixed == null ? null : true;
    }
}

public sealed class GoMatcher
{
    private readonly Dictionary<string, GoProject> workspaces;
    private readonly InstallationObservation[] rows;
    private readonly InstallationObservation? first;
    private readonly GoPolicy policy;

    public GoMatcher(IEnumerable<ProjectManifest> projects, IEnumerable<InstallationObservation> observations,
        string environment, IGoSettings? settings, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        workspaces = projects.Where(p => p.Go != null && IsWork(p.ProjectPath))
            .ToDictionary(p => p.ProjectPath, p => p.Go!, StringComparer.OrdinalIgnoreCase);
        rows = observations.Where(o => o.Id.TechnologyId == GoVersion.Id && o.Id.EnvironmentId == environment).ToArray();
        var defaults = rows.Where(o => o.Source == GoVersion.FirstPath).ToArray();
        first = defaults.Length == 1 ? defaults[0] : null;
        policy = settings?.ReadPolicy(first, token) ?? new("unknown", "unavailable", "auto", "default");
    }

    private static bool IsWork(string path) => Path.GetFileName(path).Equals("go.work", StringComparison.OrdinalIgnoreCase);

    public ProjectResult Resolve(ProjectManifest manifest, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var path = manifest.ProjectPath;
        var go = manifest.Go!;
        var workspace = policy.Work switch
        {
            "off" => null,
            "auto" => IsWork(path) ? path : go.Workspace,
            _ => policy.Work
        };
        GoProject? owner = null;
        var unknown = workspace != null && (!workspaces.TryGetValue(workspace, out owner) ||
            !(IsWork(path) ? StringComparer.OrdinalIgnoreCase.Equals(path, workspace) :
                owner.Members.Contains(path, StringComparer.OrdinalIgnoreCase)));
        var active = policy with { Work = policy.Work is "auto" or "off" ? policy.Work : owner == null ? "unknown" : "explicit" };
        go = go with { Workspace = owner == null ? null : workspace, WorkspaceRules = owner?.Declared,
            Policy = active, UnknownWorkspace = unknown || IsWork(path) && workspace == null, Architecture = first?.Architecture };
        manifest = manifest with { Go = go };
        var rule = go.WorkspaceRules ?? go.Declared;
        var evidence = $"{go.Rule} ({active.Source}) · GOWORK={active.Work} ({active.WorkSource}) · PATH {first?.Version ?? "unknown"}";

        ProjectResult Unresolved(string reason, SdkMatchStatus status = SdkMatchStatus.Unsupported,
            InstallationId[]? candidates = null) =>
            new(manifest, new(status, $"{evidence} · {reason}", candidates ?? [], null));

        if (go.UnknownWorkspace) return Unresolved("Workspace disabled, unavailable or module not listed");
        if (rule.Invalid || go.Declared.Invalid || GoVersion.Order(go.Declared.Minimum) > GoVersion.Order(rule.Minimum))
            return Unresolved("Invalid or conflicting module/workspace rules", SdkMatchStatus.InvalidManifest);
        if (first == null || !GoVersion.Tool(first.Version) || active.Toolchain == "unknown")
            return Unresolved("No verified PATH default or unsupported policy");
        if (GoVersion.Order(first.Version) is { Minor: < 21 } &&
            (active.Toolchain != "local" || rule.Suggestion != null || GoVersion.Order(rule.Minimum) > GoVersion.Order(first.Version)))
            return Unresolved("Older PATH Go · toolchain switching or newer requirements unverified");
        var parts = active.Toolchain.Split('+');
        var switching = parts.Length == 2 || parts[0] is "auto" or "path";
        var target = GoVersion.Named(parts[0]) ?? first.Version!;
        var minimum = GoVersion.Order(rule.Minimum);
        if (switching && rule.Suggestion != "default")
        {
            if (GoVersion.Named(rule.Suggestion) is { } suggested && GoVersion.Order(suggested) > GoVersion.Order(target))
                target = suggested;
            if (minimum > GoVersion.Order(target))
                target = GoVersion.Tool(rule.Minimum) ? rule.Minimum! : rule.Minimum + ".0";
        }
        if (GoVersion.Order(target) < minimum)
            return minimum is { Minor: >= 21 }
                ? Unresolved($"{target} fails minimum {rule.Minimum}", SdkMatchStatus.Unavailable)
                : Unresolved("Older language requirement · compatibility unknown");

        var candidates = target == first.Version ? [first.Id] :
            rows.Where(o => o.Version == target && o.Source == GoVersion.Launcher).Select(o => o.Id).Distinct().ToArray();
        if (candidates.Length == 0) return Unresolved($"go{target} not observed on PATH · " +
            (parts[^1] == "path" ? "PATH only" : "download availability unknown"), SdkMatchStatus.Unavailable);
        if (candidates.Length != 1 || rows.Where(o => candidates.Contains(o.Id)).Any(o => o.Version != target))
            return Unresolved($"Ambiguous go{target}", SdkMatchStatus.Ambiguous, candidates);
        evidence += $" · inferred go{target} · activation unverified";
        return new(manifest, new(SdkMatchStatus.Inferred, evidence, candidates, new(path, candidates[0], evidence)));
    }
}
