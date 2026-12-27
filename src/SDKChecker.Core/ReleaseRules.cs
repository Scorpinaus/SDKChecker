using System.Text.RegularExpressions;
using SemRange = SemanticVersioning.Range;
using SemVersion = SemanticVersioning.Version;

namespace SDKChecker.Core;

public enum VersionStatus { Unknown, Current, Outdated, Incompatible, Prerelease }
public sealed record VersionVerdict(VersionStatus Status, string? LatestStable, string? Compatible);

public static class ReleaseRules
{
    private static Version? Numeric(string value)
    {
        if (value.Length > 64 || !Regex.IsMatch(value, @"\A[0-9]+(\.[0-9]+){0,3}\z")) return null;
        return Version.TryParse(value + string.Concat(Enumerable.Repeat(".0", 3 - value.Count(c => c == '.'))),
            out var parsed) ? parsed : null;
    }

    private static Version? Stable(string source, string text)
    {
        if (text.Length > 128) return null;
        if (source is "npm" or "nodejs")
            return SemVersion.TryParse(text, out _) && !text.Split('+')[0].Contains('-')
                ? Numeric(text.Split('+')[0]) : null;
        if (source is "pypi" or "python") return Numeric(text);
        return Numeric(Regex.Replace(text, @"\+[A-Za-z0-9.-]+\z", ""));
    }

    private static bool Preview(string source, string value) => value.Length <= 128 &&
        (source is "pypi" or "python"
            ? Regex.IsMatch(value, @"\A\d+(\.\d+){0,3}(a|b|rc|\.dev)\d+\z", RegexOptions.IgnoreCase)
            : value.Split('+')[0].Contains('-') && SemVersion.TryParse(value, out _));

    public static VersionVerdict Compare(string source, string? installed, string? declaration,
        IEnumerable<string> releases, Func<string, bool?>? constraint = null)
    {
        if (source == CppProject.Id) releases = releases.Where(CppProject.Stable);
        if (source == ComposerProject.Id)
        {
            releases = releases.Where(v => PhpVersion.Stable(v) != null);
            if (declaration != null) constraint ??= v => ComposerProject.Accepts(declaration, v);
        }
        if (source == PhpVersion.Id)
        {
            releases = releases.Where(v => PhpVersion.Stable(v) != null);
            if (declaration != null) constraint ??= v => PhpVersion.Accepts(declaration, v);
        }
        if (source == DartProject.Id)
        {
            releases = releases.Where(v => DartProject.Stable(v) != null);
            if (declaration != null) constraint ??= v => DartProject.Accepts(declaration, v);
        }
        if (source == RustVersion.Id)
        {
            releases = releases.Where(v => RustVersion.Parse(v) != null);
            if (RustVersion.Parse(installed) == null) installed = null;
        }
        if (source == JavaReleaseChannel.Source) return JavaReleaseChannel.Compare(installed, releases, constraint);
        if (source == GoVersion.Id) return GoVersion.Compare(installed, releases, constraint);
        if (source == GradleVersion.Id) return GradleVersion.Compare(installed, releases, constraint);
        if (source == MavenVersion.ReleaseSource) return MavenVersion.Compare(installed, releases, constraint);
        var stable = releases.Select(v => (Text: v, Number: Stable(source, v)))
            .Where(v => v.Number != null).OrderByDescending(v => v.Number).ToArray();
        var latest = stable.FirstOrDefault().Text;
        bool? Allows(string v) => constraint != null ? constraint(v) : Allowed(source, declaration, v);
        var compatible = stable.FirstOrDefault(v => Allows(v.Text) == true).Text;
        var status = installed != null && Preview(source, installed) ? VersionStatus.Prerelease :
            latest == null || installed == null || Stable(source, installed) is not { } current ||
            Allows(latest) == null ? VersionStatus.Unknown :
            Allows(installed) == false || Allows(latest) == false ? VersionStatus.Incompatible :
            current < stable[0].Number ? VersionStatus.Outdated :
            current == stable[0].Number ? VersionStatus.Current : VersionStatus.Unknown;
        return new(status, latest, compatible);
    }

    internal static bool? Allowed(string source, string? declaration, string value)
    {
        if (declaration == null) return true;
        var rule = declaration.Trim();
        if (rule.Length is 0 or > 256 || rule.Contains(" | ")) return null;
        if (source is "npm" or "nodejs")
        {
            if (rule.StartsWith('v')) rule = rule[1..];
            return !rule.Split("||").Any(string.IsNullOrWhiteSpace) && SemRange.TryParse(rule, out var range)
                && SemVersion.TryParse(value, out var v) ? range.IsSatisfied(v) : null;
        }
        var number = Stable(source, value)!;
        if (source == "nuget")
        {
            if (Numeric(rule) is { } minimum) return number >= minimum;
            if (rule.Length < 3 || rule[0] is not ('[' or '(') || rule[^1] is not (']' or ')')) return null;
            var parts = rule[1..^1].Split(',', StringSplitOptions.TrimEntries);
            if (parts.Length == 1 && rule[0] == '[' && rule[^1] == ']' && Numeric(parts[0]) is { } exact)
                return number == exact;
            if (parts.Length != 2) return null;
            var low = Numeric(parts[0]);
            var high = Numeric(parts[1]);
            if (low == null && (parts[0] != "" || rule[0] != '(') ||
                high == null && (parts[1] != "" || rule[^1] != ')') || low == null && high == null) return null;
            return (low == null || (rule[0] == '[' ? number >= low : number > low)) &&
                   (high == null || (rule[^1] == ']' ? number <= high : number < high));
        }
        if (source != "pypi") return null;
        if (rule == "any") return true;
        var allowed = true;
        foreach (var clause in rule.Split(',', StringSplitOptions.TrimEntries))
        {
            var op = Regex.Match(clause, @"^(>=|<=|==|!=|~=|>|<)").Value;
            var operand = clause[op.Length..].Trim();
            if (op == "" || Numeric(operand) is not { } bound) return null;
            var dots = operand.Count(c => c == '.');
            if (op == "~=" && dots == 0) return null;
            allowed &= op switch
            {
                "==" => number == bound, "!=" => number != bound,
                ">=" => number >= bound, "<=" => number <= bound,
                ">" => number > bound, "<" => number < bound,
                _ => number >= bound && number.Major == bound.Major &&
                     (dots < 2 || number.Minor == bound.Minor) && (dots < 3 || number.Build == bound.Build)
            };
        }
        return allowed;
    }
}
