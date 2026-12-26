using System.Text.RegularExpressions;

namespace SDKChecker.Core;

public enum DependencyStatus { Unverified, Observed, Missing, Conflicting }

public sealed record Dependency(string Name, string? Declared, string? Locked, string? Observed,
    DependencyStatus Status, bool Framework, string Evidence)
{
    public bool Private { get; init; }
}

public sealed record DependencyReport(IReadOnlyList<string> Frameworks, IReadOnlyList<Dependency> Packages,
    IReadOnlyList<string> Notes);

public static class DependencyRules
{
    public static bool IsFramework(string ecosystem, string name) => (ecosystem, name.ToLowerInvariant()) switch
    {
        ("npm", "react" or "vue" or "next" or "nuxt" or "@angular/core" or "express" or "svelte" or "@nestjs/core") => true,
        ("Python", "django" or "flask" or "fastapi" or "starlette" or "pytest" or "pyramid") => true,
        ("NuGet", "microsoft.entityframeworkcore" or "microsoft.aspnetcore.app" or "avalonia" or "xunit" or "nunit") => true,
        _ => false
    };

    // Unsupported constraints carry no verdict. NuGet bare versions are minimums.
    public static bool Conflicts(string ecosystem, string rule, string version)
    {
        if (rule.Length > 256 || version.Length > 128) return false;
        if (ecosystem == "npm")
            return SemanticVersioning.Range.TryParse(rule, out var range) &&
                SemanticVersioning.Version.TryParse(version, out var actual) && !range.IsSatisfied(actual);

        static Version? Numeric(string value)
        {
            if (!Regex.IsMatch(value, @"^[0-9]+(\.[0-9]+){0,3}$")) return null;
            return Version.TryParse(value + string.Concat(Enumerable.Repeat(".0", 3 - value.Count(c => c == '.'))),
                out var parsed) ? parsed : null;
        }
        if (Numeric(version) is not { } selected) return false;
        if (ecosystem == "NuGet")
        {
            if (rule.StartsWith('[') && rule.EndsWith(']') && Numeric(rule[1..^1]) is { } exact)
                return selected != exact;
            return Numeric(rule) is { } minimum && selected < minimum;
        }
        if (rule.Contains(';') || rule.Contains('|')) return false;
        foreach (var part in rule.Split(',', StringSplitOptions.TrimEntries))
        {
            var op = Regex.Match(part, @"^(>=|<=|==|!=|>|<)").Value;
            if (Numeric(part[op.Length..].Trim()) is not { } bound) continue;
            if (op switch
            {
                "==" => selected != bound, "!=" => selected == bound,
                ">=" => selected < bound, "<=" => selected > bound,
                ">" => selected <= bound, "<" => selected >= bound, _ => false
            }) return true;
        }
        return false;
    }
}
