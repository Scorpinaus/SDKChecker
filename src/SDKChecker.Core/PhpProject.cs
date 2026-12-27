using System.Text.RegularExpressions;

namespace SDKChecker.Core;

public interface IPhpInventory : IInstallationDetector
{
    string? Isolation(string projectPath, CancellationToken token);
    Task<IReadOnlyList<InstallationObservation>> DetectAsync(string environment, CancellationToken token,
        Action<string> warn, string zipRoots);
}

public sealed record PhpInstallation(string? ThreadSafety, string? Compiler, bool Herd, int? PathOrder,
    bool FirstOnPath, string[] Hints, string[] Directives, string[] Dlls);

public static class PhpVersion
{
    public const string Id = "php";
    public static Version? Stable(string? value) =>
        value != null && Regex.IsMatch(value, @"\A(0|[1-9][0-9]{0,4})(\.(0|[1-9][0-9]{0,4})){2}\z")
        && Version.TryParse(value, out var v) ? v : null;

    public static Version? Numeric(string? value) => value is { Length: > 0 and <= 17 }
        ? Stable(value + (value.Count(c => c == '.') switch { 0 => ".0.0", 1 => ".0", _ => "" })) : null;

    public static bool? Accepts(string rule, string version) => Accepts(rule, version, false);

    internal static bool? Accepts(string rule, string version, bool composer)
    {
        if (Stable(version) is not { } v || rule.Length is 0 or > 256 || rule.Contains('|')) return null;
        var allowed = true;
        foreach (var group in rule.Split(','))
        {
            if (string.IsNullOrWhiteSpace(group)) return null;
            foreach (var term in Regex.Replace(group.Trim(), @"(>=?|<=?|==?|\^|~) +", "$1").Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                var number = term.TrimStart('>', '<', '=', '^', '~');
                if (Numeric(number) is not { } n) return null;
                switch (term[..^number.Length])
                {
                    case "": case "=": case "==": allowed &= v == n; break;
                    case ">=": allowed &= v >= n; break;
                    case "<=": allowed &= v <= n; break;
                    case ">": allowed &= v > n; break;
                    case "<": allowed &= v < n; break;
                    case "~" when composer:
                        allowed &= v >= n && v.Major == n.Major &&
                            (number.Count(c => c == '.') < 2 || v.Minor == n.Minor);
                        break;
                    case "^":
                        allowed &= v >= n && v.Major == n.Major &&
                            (n.Major > 0 || !number.Contains('.') || v.Minor == n.Minor &&
                            (n.Minor > 0 || number.Count(c => c == '.') < 2 || v.Build == n.Build));
                        break;
                    default: return null;
                }
            }
        }
        return allowed;
    }

    public static string Lifecycle(string? version, DateTimeOffset now)
    {
        if (Stable(version) is not { } v) return "unknown";
        if (v < new Version(8, 2)) return "end of life";
        if (v.Major != 8 || v.Minor > 5) return "unknown";
        var end = 2024 + v.Minor;
        return now.UtcDateTime.Year > end ? "end of life" :
            now.UtcDateTime.Year > end - 2 ? $"security only through {end}" : $"active through {end - 2}, security through {end}";
    }

    internal static string? Build(Installation item, DateTimeOffset now)
    {
        var row = item.Evidence[0];
        if (item.Id.EnvironmentId != "windows" || Stable(row.Version) is not { } v ||
            Lifecycle(row.Version, now) is "unknown" or "end of life" || row.Architecture is not ("x64" or "x86") ||
            row.Php is not { ThreadSafety: "TS" or "NTS", Compiler: "VS16" or "VS17" } build ||
            item.Evidence.Any(e => e.Version != row.Version || e.Architecture != row.Architecture ||
                e.Php?.ThreadSafety != build.ThreadSafety || e.Php.Compiler != build.Compiler)) return null;
        return $"{v.ToString(2)}-{build.ThreadSafety}-{build.Compiler}-{row.Architecture}".ToLowerInvariant();
    }
}

public sealed record PhpProject(string? Require, string? Dev, string? Platform, string[] Extensions,
    string? HerdBranch, int Sources, bool Weak, bool Invalid)
{
    public ComposerProject? Composer { get; init; }
    public string? Conflict { get; init; }
    public string? Isolation { get; init; }
    public bool PlatformConflict => PhpVersion.Numeric(Platform) is { } v && Allows(v.ToString()) == false;
    public string Rule => string.Join(" · ", new[] {
        Require == null ? null : $"require.php {Require}", Dev == null ? null : $"require-dev.php {Dev}",
        Conflict == null ? null : $"conflict.php {Conflict}", Invalid ? "invalid manifest" : null
    }.OfType<string>().DefaultIfEmpty(Weak ? "source only" : "no PHP constraint"));

    public bool? Allows(string version)
    {
        var results = new[] { Require, Dev }.OfType<string>().Select(r => ComposerProject.Accepts(r, version)).ToArray();
        var excluded = Conflict == null ? false : ComposerProject.Accepts(Conflict, version);
        if (results.Contains(false) || excluded == true) return false;
        return Invalid || results.Length == 0 || results.Contains(null) || excluded == null ? null : true;
    }

    public SdkMatch Match(string path, IEnumerable<InstallationObservation> observations, string environment)
    {
        var homes = Inventory.FromObservations(observations.Where(o => o.Id.EnvironmentId == environment && o.Id.TechnologyId == PhpVersion.Id));
        var first = homes.FirstOrDefault(i => i.Evidence.Any(e => e.Php?.FirstOnPath == true));
        var evidence = $"{Rule} · global PATH {first?.Id.CanonicalLocation ?? "unverified"}";
        var branch = Isolation ?? HerdBranch;
        if (Isolation != null && HerdBranch != null && Isolation != HerdBranch)
        {
            evidence += " · conflicting Herd selections";
            branch = "unknown";
        }
        var candidates = new List<InstallationId>();
        var certain = false;
        foreach (var home in homes)
        {
            var versions = home.Evidence.Select(e => e.Version).Distinct().ToArray();
            if (branch != null && !home.Evidence.Any(e => e.Php?.Herd == true)) continue;
            if (versions is [var version] && PhpVersion.Stable(version) is { } v)
            {
                if (branch != null && branch != "unknown" && v.ToString(2) != branch) continue;
                var allowed = Allows(version!);
                if (allowed == false)
                {
                    if (branch != null || first == home) evidence += $" · {version} outside declared rule";
                    continue;
                }
                certain = allowed == true && branch != "unknown" &&
                    home.Evidence.Select(e => e.Architecture).Distinct().Count() == 1;
            }
            else certain = false;
            candidates.Add(home.Id);
        }
        if (HerdBranch != null) evidence += $" · Herd site request {HerdBranch} (activation unverified)";
        if (Isolation != null) evidence += $" · Herd site isolation {Isolation} (runtime unverified)";
        var status = Invalid ? SdkMatchStatus.InvalidManifest : candidates.Count switch
        {
            0 => SdkMatchStatus.Unavailable, > 1 => SdkMatchStatus.Ambiguous,
            _ => certain ? SdkMatchStatus.Inferred : SdkMatchStatus.Unsupported
        };
        evidence += $" · {status}";
        return new(status, evidence, candidates, status == SdkMatchStatus.Inferred ? new(path, candidates[0], evidence) : null);
    }
}
