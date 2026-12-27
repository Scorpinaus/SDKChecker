using System.Text.Json.Serialization;

namespace SDKChecker.Core;

public sealed record ComposerInstallation(bool Archive, int? PathOrder, bool FirstOnPath, bool Local);

public sealed record ComposerRule(string Section, string Name, string Value)
{
    public override string ToString() => $"{Section}.{Name} {Value}";
}

public sealed record ComposerPackage(string Name, string Version, bool Dev);

public sealed record ComposerDependency(string Name, ComposerRule[] Rules, ComposerPackage[] Locked,
    ComposerPackage[] Observed, string Status);

public sealed record ComposerProject(ComposerRule[] Rules, ComposerPackage[] Locked, ComposerPackage[] Observed,
    string LockState, string InstalledState, bool? DevMode, bool Indirect, bool Invalid)
{
    public bool CustomVendor { get; init; }
    public string[] VirtualPackages { get; init; } = [];
    public const string Id = "composer";
    public static bool? Accepts(string rule, string version) => PhpVersion.Accepts(rule, version, true);

    private static bool? Evaluate(IEnumerable<ComposerRule> rules, string version, bool requireCli = false)
    {
        var positive = false;
        var unknown = false;
        foreach (var rule in rules)
        {
            if (rule.Section == "config.platform") continue;
            if (rule.Section == "require" || !requireCli && rule.Section == "require-dev") positive = true;
            var match = Accepts(rule.Value, version);
            if (match == null) unknown = true;
            else if (match == (rule.Section == "conflict")) return false;
        }
        return positive && !unknown ? true : null;
    }

    [JsonIgnore]
    public string Rule => string.Join(" · ", Rules.Where(r => r.Name == Id && r.Section != "config.platform")
        .Select(r => r.ToString()).DefaultIfEmpty("no explicit Composer CLI requirement"));

    public bool? Allows(string version) => Invalid ? null : Evaluate(Rules.Where(r => r.Name == Id), version, true);

    public SdkMatch Match(string path, IEnumerable<InstallationObservation> observations, string environment)
    {
        var homes = Inventory.FromObservations(observations.Where(o => o.Id.EnvironmentId == environment &&
            o.Id.TechnologyId == Id && (o.Composer?.Local != true ||
            string.Equals(Path.GetDirectoryName(o.Id.CanonicalLocation), Path.GetDirectoryName(path), StringComparison.OrdinalIgnoreCase))));
        var candidates = new List<InstallationId>();
        var known = false;
        var evidence = Rule;
        foreach (var home in homes)
        {
            var versions = home.Evidence.Select(e => e.Version).Distinct().ToArray();
            var version = versions is [var only] && home.Evidence.All(e => e.Composer?.Archive == true) ? only : null;
            var allowed = version == null ? null : Allows(version);
            if (home.Evidence.Any(e => e.Composer?.FirstOnPath == true))
                evidence += $" · first PATH {home.Id.CanonicalLocation} ({version ?? "unknown"})";
            if (allowed == false)
            {
                evidence += $" · {version} excluded";
                continue;
            }
            known = allowed == true;
            candidates.Add(home.Id);
        }
        var status = Invalid ? SdkMatchStatus.InvalidManifest : candidates.Count switch
        {
            0 => SdkMatchStatus.Unavailable, > 1 => SdkMatchStatus.Ambiguous,
            _ => known ? SdkMatchStatus.Inferred : SdkMatchStatus.Unsupported
        };
        evidence += $" · {status} · launcher PHP unknown";
        return new(status, evidence, candidates, status == SdkMatchStatus.Inferred ? new(path, candidates[0], evidence) : null);
    }

    public IEnumerable<ComposerDependency> Dependencies()
    {
        var virtualPackages = VirtualPackages.ToHashSet();
        var declared = Rules.Where(r => r.Name.Contains('/')).ToLookup(r => r.Name);
        var locked = Locked.ToLookup(p => p.Name);
        var observed = Observed.ToLookup(p => p.Name);
        foreach (var name in declared.Select(g => g.Key).Concat(locked.Select(g => g.Key)).Concat(observed.Select(g => g.Key)).Distinct())
        {
            var rules = declared[name].ToArray();
            var selections = locked[name].ToArray();
            var actual = observed[name].ToArray();
            var versions = selections.Concat(actual).Select(p => p.Version).ToArray();
            var expected = selections.Any(p => !p.Dev || DevMode == true) ||
                rules.Any(r => r.Section == "require" || r.Section == "require-dev" && DevMode == true);
            var status = versions.Any(v => Evaluate(rules, v) == false) ||
                versions.Where(v => v != "unknown").Distinct().Count() > 1 ? "Conflict" :
                Indirect || virtualPackages.Contains(name) || Invalid || versions.Contains("unknown") || selections.Length > 1 || actual.Length > 1 ||
                rules.Any(r => Accepts(r.Value, "1.0.0") == null) ? "Unresolved" :
                actual.Length > 0 ? "Observed" :
                InstalledState is "v1" or "v2" && expected ? "Missing" : "Unverified";
            yield return new(name, rules, selections, actual, status);
        }
    }
}
