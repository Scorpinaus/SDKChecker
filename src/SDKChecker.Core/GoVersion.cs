using System.Text.RegularExpressions;

namespace SDKChecker.Core;

public static class GoVersion
{
    public const string Id = "go";
    public const string FirstPath = "First PATH go.exe";
    public const string Launcher = "Versioned PATH launcher and SDK tree";
    private static readonly Regex Syntax = new(
        @"\A1\.(0|[1-9][0-9]{0,4})(?:\.(0|[1-9][0-9]{0,4})|(beta|rc)([1-9][0-9]{0,4}))?\z",
        RegexOptions.NonBacktracking);

    // Compare minor, stage, sequence. Before 1.21 the bare language version was the first release.
    public static Version? Order(string? value)
    {
        if (value == null || Syntax.Match(value) is not { Success: true } match) return null;
        var minor = int.Parse(match.Groups[1].Value);
        if (match.Groups[3].Success)
            return new(1, minor, match.Groups[3].Value == "beta" ? 1 : 2, int.Parse(match.Groups[4].Value));
        if (match.Groups[2].Success) return new(1, minor, 3, int.Parse(match.Groups[2].Value));
        return new(1, minor, minor >= 21 ? 0 : 3, 0);
    }

    public static bool Tool(string? value) => Order(value) is { Build: > 0 };
    public static string? Named(string? name) =>
        name?.StartsWith("go", StringComparison.Ordinal) == true && Tool(name[2..]) ? name[2..] : null;
    public static bool Stable(string? value) => Order(value) is { Build: 3 };
    public static bool Supported(string architecture) => architecture is "amd64" or "386" or "arm64";

    internal static VersionVerdict Compare(string? installed, IEnumerable<string> releases, Func<string, bool?>? constraint)
    {
        var stable = releases.Where(Stable).OrderByDescending(Order).ToArray();
        var latest = stable.FirstOrDefault();
        var compatible = stable.FirstOrDefault(v => constraint == null || constraint(v) == true);
        var status = Tool(installed) && !Stable(installed) ? VersionStatus.Prerelease :
            latest == null || !Stable(installed) ? VersionStatus.Unknown :
            constraint != null && constraint(latest) == false ? VersionStatus.Incompatible :
            compatible != latest ? VersionStatus.Unknown :
            Order(installed) < Order(latest) ? VersionStatus.Outdated :
            Order(installed) == Order(latest) ? VersionStatus.Current : VersionStatus.Unknown;
        return new(status, latest, compatible);
    }
}
