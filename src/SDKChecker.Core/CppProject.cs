using System.Text.RegularExpressions;

namespace SDKChecker.Core;

public sealed record CppInstallation(string Family, string Host, string Target, string Owner,
    string? InstanceVersion = null, string? ToolsetVersion = null, string? System = null)
{
    public string? Toolset => Version.TryParse(ToolsetVersion, out var v) && v.Major == 14 ? v.Minor switch
    {
        >= 30 and <= 49 => "v143",
        >= 20 and <= 29 => "v142",
        >= 10 and <= 19 => "v141",
        _ => null
    } : null;

    public string? Channel => Family == "Clang" && Owner == "Standalone LLVM" && Host == Target &&
        Target is "x64" or "x86" or "arm64" ? $"llvm-windows-{Target}" : null;
}

public sealed record CppConfiguration(string Name, string? Target, string? Toolset, string? Sdk,
    string? Compiler, string? Generator, bool Uncertain)
{
    public string Rule => $"{Name} · " + (Generator == null ? "" : Generator + " ") +
        $"{Toolset ?? Compiler ?? "compiler unknown"} · target {Target ?? "unspecified"}" +
        (Sdk == null ? "" : $" · Windows SDK {Sdk} (unverified)") + (Uncertain ? " · unsupported configuration" : "");

    // Compare a simulated replacement independently of the observed version.
    public bool? Allows(CppInstallation proposed)
    {
        if (Uncertain || proposed.Host != proposed.Target) return null;
        if (Target != null && Target != proposed.Target) return false;
        if (Toolset != null)
        {
            if (proposed.Family != "MSVC") return false;
            if (proposed.Toolset == null) return null;
            if (Toolset != proposed.Toolset) return false;
            if (Generator != null && (!Version.TryParse(proposed.InstanceVersion, out var vs) ||
                vs.Major != (Generator == "Visual Studio 17 2022" ? 17 : 16))) return null;
            return Target == null ? null : true;
        }
        if (Compiler == null) return null;
        return Path.GetFileName(Compiler).ToLowerInvariant() switch
        {
            "clang.exe" => proposed.Family == "Clang",
            "gcc.exe" => proposed.Family == "GCC",
            "cl.exe" => proposed.Family == "MSVC",
            _ => null
        };
    }

    // A reviewer can supply a hypothetical kit without enabling a VS servicing feed.
    public UpdateRow SimulateReplacement(string projectPath, InstallationId installation, string? currentKit,
        CppInstallation proposed)
    {
        var kit = proposed.Toolset;
        var allowed = kit == null ? null : Allows(proposed);
        var verdict = new VersionVerdict(allowed == false ? VersionStatus.Incompatible : VersionStatus.Unknown,
            kit, allowed == true ? kit : null);
        return new(new(CppProject.Id, "simulated-toolset"), installation.CanonicalLocation, currentKit,
            Rule, verdict, "Simulation only · toolset family", null)
        {
            Target = installation, ProjectPath = projectPath,
            Impact = UpdateImpact.Explain(CppProject.Id, Rule, kit, _ => allowed)
        };
    }

    internal SdkMatch Match(string owner, IEnumerable<Installation> inventory)
    {
        var ids = inventory.Where(i => i.Evidence.Select(e => e.Cpp).Distinct().ToArray() is [CppInstallation build]
            && Allows(build) == true && (Compiler == null || i.Evidence.Any(e =>
                StringComparer.OrdinalIgnoreCase.Equals(e.ObservedLocation, Compiler) ||
                StringComparer.OrdinalIgnoreCase.Equals(e.Id.CanonicalLocation, Compiler))))
            .Select(i => i.Id).ToArray();
        return ids.Length switch
        {
            1 => new(SdkMatchStatus.Inferred, Rule, ids, new(owner, ids[0], Rule)),
            0 => new(SdkMatchStatus.Unavailable, Rule + " · no verified choice", [], null),
            _ => new(SdkMatchStatus.Ambiguous, Rule + " · multiple kits", ids, null)
        };
    }
}

public sealed record CppProject(IReadOnlyList<CppConfiguration> Configurations, IReadOnlyList<string> Declarations,
    IReadOnlyList<string> Observations)
{
    public const string Id = "cpp";
    public static bool Stable(string? text) => text is { Length: <= 48 } &&
        Regex.IsMatch(text, @"\A[1-9][0-9]*\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\z") && Version.TryParse(text, out _);

    public ProjectResult Resolve(ProjectManifest project, IEnumerable<InstallationObservation> rows, string environment)
    {
        var inventory = Inventory.FromObservations(rows.Where(r => r.Id.TechnologyId == Id && r.Id.EnvironmentId == environment));
        var matches = Configurations.Select(c => c.Match(project.ProjectPath, inventory)).ToArray();
        return new(project, matches.FirstOrDefault() ?? new(SdkMatchStatus.MissingPin, "No compiler selection", [], null))
            { AdditionalCppMatches = matches.Skip(1).ToArray() };
    }
}
