using System.Text.RegularExpressions;

namespace SDKChecker.Core;

public sealed record MavenDependency(string? Group, string? Artifact, string? Version, string? Scope, bool Managed);
public sealed record MavenJdkRequest(string? Version, string? Vendor, bool Unsupported);
public sealed record MavenToolchain(string Home, string? Version, string? Vendor);

public sealed record MavenProject(string? WrapperVersion, string? SdkmanVersion, IReadOnlyList<string> EnforcerRules,
    bool UncertainVersionRules, bool UncertainSelection, IReadOnlyList<string> Modules, IReadOnlyList<string> Aggregators,
    IReadOnlyList<MavenDependency> Dependencies, IReadOnlyList<string> CompilerReleases,
    IReadOnlyList<MavenJdkRequest> JdkRequests, IReadOnlyList<string> Issues)
{
    public string? VersionRule => string.Join(" & ", new[]
        {
            WrapperVersion == null ? null : $"wrapper {WrapperVersion}",
            SdkmanVersion == null ? null : $"SDKMAN! {SdkmanVersion}"
        }.OfType<string>().Concat(EnforcerRules.Select(rule => $"Enforcer {rule}"))
        .Concat(UncertainSelection || UncertainVersionRules ? ["unresolved Maven configuration"] : [])) is { Length: > 0 } value
            ? value : null;

    public bool? Allows(string version)
    {
        if (MavenVersion.Stable(version) is not { } candidate) return null;
        var pins = new[] { WrapperVersion, SdkmanVersion }.OfType<string>().ToArray();
        var numericPins = pins.Select(MavenVersion.Stable).ToArray();
        if (numericPins.OfType<Version>().Any(pin => pin != candidate)) return false;
        var enforcer = EnforcerRules.Select(rule => MavenVersion.InRange(rule, candidate)).ToArray();
        if (enforcer.Contains(false)) return false;
        return UncertainSelection || UncertainVersionRules || numericPins.Contains(null) || enforcer.Contains(null) ? null : true;
    }
}

public static class MavenVersion
{
    public const string TechnologyId = "maven";
    public const string FirstPath = "First PATH mvn.cmd";
    public const string WrapperCache = "Extracted Maven wrapper cache";
    public const string ReleaseSource = "apache-maven";
    public static ReleaseKey Stable3 { get; } = new(ReleaseSource, "maven-3");

    private static readonly Regex Distribution = new(@"\A[0-9]{1,6}(?:\.[0-9]{1,6}){2}(?:-[A-Za-z0-9][A-Za-z0-9.-]{0,63})?\z",
        RegexOptions.NonBacktracking);
    private static readonly Regex Numeric = new(@"\A[0-9]{1,6}(?:\.[0-9]{1,6}){0,2}\z", RegexOptions.NonBacktracking);

    public static bool IsDistribution(string? text) => text is { Length: <= 90 } && Distribution.IsMatch(text);
    public static Version? Stable(string? text) => IsDistribution(text) && Version.TryParse(text, out var version) ? version : null;
    private static Version? Bound(string text) => Numeric.IsMatch(text) &&
        Version.TryParse(text + string.Concat(Enumerable.Repeat(".0", 2 - text.Count(c => c == '.'))), out var value) ? value : null;

    internal static bool? InRange(string rule, Version candidate)
    {
        if (Bound(rule) is { } minimum) return candidate >= minimum;
        if (rule.Length < 3 || rule[0] is not ('[' or '(') || rule[^1] is not (']' or ')')) return null;
        var parts = rule[1..^1].Split(',', StringSplitOptions.TrimEntries);
        if (parts is [var single] && rule[0] == '[' && rule[^1] == ']' && Bound(single) is { } exact)
            return candidate == exact;
        if (parts is not [var lower, var upper]) return null;
        var low = Bound(lower);
        var high = Bound(upper);
        if (low == null && (lower != "" || rule[0] != '(') || high == null && (upper != "" || rule[^1] != ')') ||
            low == null && high == null || low != null && high != null &&
            (low > high || low == high && (rule[0] != '[' || rule[^1] != ']'))) return null;
        return (low == null || (rule[0] == '[' ? candidate >= low : candidate > low)) &&
            (high == null || (rule[^1] == ']' ? candidate <= high : candidate < high));
    }

    internal static VersionVerdict Compare(string? installed, IEnumerable<string> releases, Func<string, bool?>? constraint)
    {
        var stable = releases.Select(v => (Text: v, Number: Stable(v)))
            .Where(v => v.Number?.Major == 3).OrderByDescending(v => v.Number).ToArray();
        var latest = stable.FirstOrDefault();
        var current = Stable(installed);
        bool? Allows(string value) => constraint == null ? true : constraint(value);
        var compatible = stable.FirstOrDefault(v => Allows(v.Text) == true).Text;
        var status = current == null && IsDistribution(installed) ? VersionStatus.Prerelease :
            latest.Number == null || current?.Major != 3 ? VersionStatus.Unknown :
            Allows(latest.Text) == false || Allows(installed!) == false ? VersionStatus.Incompatible :
            Allows(latest.Text) == null || Allows(installed!) == null ? VersionStatus.Unknown :
            current < latest.Number ? VersionStatus.Outdated : current == latest.Number ? VersionStatus.Current : VersionStatus.Unknown;
        return new(status, latest.Text, compatible);
    }
}
