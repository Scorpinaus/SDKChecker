using System.Text.RegularExpressions;
using SDKChecker.Core;

namespace SDKChecker.Infrastructure.Gradle;

// Read a small literal subset. Quoted text is opaque except in supported argument positions.
internal sealed class GradleScripts(CancellationToken token)
{
    private static Regex Pattern(string pattern) => new(pattern, RegexOptions.NonBacktracking);
    private static readonly Regex Tokens = Pattern("""//[^\r\n]*|/\*(?:[^*]|\*+[^*/])*\*+/|"(?:\\.|[^"\\\r\n])*"|'(?:\\.|[^'\\\r\n])*'|/\*|["']|[^/"'{};\r\n]+|[\s\S]""");
    private static readonly Regex Include = Pattern("""\Ainclude\s*(?:\((?<args>[^()]*)\)|\s+(?<args>.+))\z""");
    private static readonly Regex Module = Pattern(@"\A:?[a-zA-Z0-9_-]+(?::[a-zA-Z0-9_-]+)*\z");
    private static readonly Regex Toolchain = Pattern(@"\A(?:java\.toolchain\.|toolchain\.)?languageVersion\s*(?:=\s*JavaLanguageVersion\.of\(\s*(?<j>[1-9][0-9]?)\s*\)|\.set\(\s*JavaLanguageVersion\.of\(\s*(?<j>[1-9][0-9]?)\s*\)\s*\))\z");
    private static readonly Regex Declaration = Pattern(@"\A(?<config>[a-zA-Z][a-zA-Z0-9_]*)\s*(?:\(\s*(?<args>.+)\s*\)|\s+(?<args>.+))\z");
    private static readonly Regex Coordinate = Pattern(@"\A(?<module>[a-zA-Z0-9_.-]+:[a-zA-Z0-9_.-]+):(?<version>[a-zA-Z0-9][a-zA-Z0-9_.-]*)\z");
    private static readonly Regex Configuration = Pattern(@"\A[a-zA-Z][a-zA-Z0-9_]*\z");
    internal readonly HashSet<string> Issues = [];
    internal readonly HashSet<string> Includes = [];
    internal readonly HashSet<int> Compilers = [];
    internal readonly List<GradleDependency> Dependencies = [];
    internal bool UnknownCompiler;

    internal void Parse(string text, bool settings)
    {
        var stack = new Stack<string>();
        var line = new System.Text.StringBuilder();
        if (text.Contains("\"\"\"") || text.Contains("'''") || text.Contains("$/"))
        {
            if (!settings) UnknownCompiler = true;
            Issues.Add("Unsupported multiline or slashy string. Script unresolved.");
            return;
        }
        foreach (Match part in Tokens.Matches(text.Replace('\r', '\n') + "\n"))
        {
            token.ThrowIfCancellationRequested();
            var value = part.Value;
            if (value is "/*" or "'" or "\"") {
                if (!settings) UnknownCompiler = true;
                Issues.Add("Malformed Gradle script.");
                return;
            }
            if (value.StartsWith("//") || value.StartsWith("/*")) { line.Append(' '); continue; }
            if (value is not ("{" or "}" or ";" or "\n")) { line.Append(value); continue; }
            var statement = line.ToString().Trim();
            line.Clear();
            if (settings && statement.StartsWith("include", StringComparison.Ordinal))
            {
                var include = Include.Match(statement);
                if (stack.Count != 0 || !include.Success) Issues.Add("Dynamic include unresolved.");
                else foreach (var arg in include.Groups["args"].Value.Split(','))
                {
                    if (Literal(arg.Trim()) is { } name && Module.IsMatch(name)) Includes.Add(":" + name.TrimStart(':'));
                    else Issues.Add("Dynamic include unresolved.");
                }
            }
            if (!settings && statement.Contains("JavaLanguageVersion.of", StringComparison.Ordinal))
            {
                var request = Toolchain.Match(statement);
                if (request.Success && stack.Count <= 2 && stack.All(b => b is "java" or "toolchain"))
                    Compilers.Add(int.Parse(request.Groups["j"].Value));
                else { UnknownCompiler = true; Issues.Add("Computed or conditional compiler request unresolved."); }
            }
            if (!settings && stack.TryPeek(out var parent) && parent == "dependencies" && statement.Length > 0)
            {
                var call = Declaration.Match(statement);
                if (call.Success) Add(call.Groups["config"].Value, Literal(call.Groups["args"].Value.Trim()), false);
                else Issues.Add("Unsupported dependency expression.");
            }
            if (value == "{") stack.Push(statement);
            if (value == "}" && !stack.TryPop(out _)) Issues.Add("Unbalanced Gradle block.");
        }
        if (stack.Count != 0) Issues.Add("Unbalanced Gradle block.");
        if (!settings && Issues.Contains("Unbalanced Gradle block.")) UnknownCompiler = true;
    }

    internal void Locks(string text)
    {
        using var reader = new StringReader(text);
        while (reader.ReadLine() is { } raw)
        {
            token.ThrowIfCancellationRequested();
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#') || line.StartsWith("empty=")) continue;
            if (line.Length > 8192 || line.Split('=') is not [var module, var configs] || module.Length > 512)
            {
                Issues.Add("Malformed Gradle lock entry.");
                continue;
            }
            foreach (var config in configs.Split(',', StringSplitOptions.TrimEntries))
                Add(config, module, true);
        }
    }

    private void Add(string config, string? coordinate, bool locked)
    {
        token.ThrowIfCancellationRequested();
        if (Dependencies.Count >= 4096)
        {
            Issues.Add("Dependency evidence truncated at 4096 entries.");
            return;
        }
        if (config.Length > 128 || !Configuration.IsMatch(config)) { Issues.Add("Unknown dependency configuration."); return; }
        var match = Coordinate.Match(coordinate ?? "");
        var version = match.Groups["version"].Value;
        if (!match.Success || version.StartsWith("latest.", StringComparison.OrdinalIgnoreCase) ||
            version.EndsWith("-SNAPSHOT", StringComparison.OrdinalIgnoreCase))
        {
            Issues.Add("Computed, changing or unsupported dependency unresolved.");
            Dependencies.Add(new(config, null, null, locked));
        }
        else Dependencies.Add(new(config, match.Groups["module"].Value, version, locked));
    }

    private static string? Literal(string value) => value.Length >= 2 && value[0] is '\'' or '"' && value[^1] == value[0]
        ? value[1..^1] : null;
}
