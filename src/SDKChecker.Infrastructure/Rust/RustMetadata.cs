using System.Text.RegularExpressions;
using SDKChecker.Core;
using SDKChecker.Infrastructure.Maven;

namespace SDKChecker.Infrastructure.Rust;

// Literal subset only. Never evaluate values or resolve a path taken from TOML.
internal static class RustMetadata
{
    internal static string? Read(string path, Func<string, bool>? excluded = null, int limit = 4 * 1024 * 1024)
    {
        try
        {
            MavenFiles.CheckUnlinked(path, Path.GetPathRoot(path)!, excluded);
            using var stream = File.OpenRead(path);
            return MavenFiles.ReadText(stream, limit);
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { return null; }
    }

    internal static string? Literal(string? value) =>
        value is { Length: >= 2 } && value[0] is '"' or '\'' && value[^1] == value[0] &&
        !value[1..^1].Contains(value[0]) ? value[1..^1] : null;

    internal sealed record Section(string Name, Dictionary<string, string> Fields)
    {
        public string? Get(string key) => Literal(Fields.GetValueOrDefault(key));
    }

    internal static IEnumerable<Section> Tables(string text, CancellationToken token)
    {
        var section = new Section("", []);
        using var lines = new StringReader(text);
        var array = new System.Text.StringBuilder();
        while (lines.ReadLine() is { } raw)
        {
            token.ThrowIfCancellationRequested();
            var quote = '\0';
            for (var i = 0; i < raw.Length; i++)
            {
                var c = raw[i];
                if (quote == '\0' && c == '#') { raw = raw[..i]; break; }
                if (quote == '"' && c == '\\') { i++; continue; }
                if (quote == c) quote = '\0';
                else if (quote == '\0' && c is '"' or '\'') quote = c;
            }
            var line = raw.Trim();
            if (line.Length == 0) continue;
            if (array.Length > 0)
            {
                array.Append(line);
                if (!line.EndsWith(']')) continue;
                line = array.ToString();
                array.Clear();
            }
            if (line.StartsWith('[') && line.EndsWith(']'))
            {
                yield return section;
                section = new(line[1..^1].Trim(), []);
                continue;
            }
            var pair = line.Split('=', 2, StringSplitOptions.TrimEntries);
            if (pair.Length != 2) { section.Fields["?"] = ""; continue; }
            if (pair[1].StartsWith('[') && !pair[1].EndsWith(']')) { array.Append(line); continue; }
            if (!section.Fields.TryAdd(pair[0], pair[1])) section.Fields[pair[0]] = "";
        }
        if (array.Length > 0) section.Fields["?"] = "";
        yield return section;
    }

    internal static (string? Version, string? Commit) Compiler(string text, string host, CancellationToken token, bool feed = false)
    {
        var sections = Tables(text, token).ToLookup(s => s.Name);
        if (sections[""].First().Get("manifest-version") != "2" ||
            sections["pkg.rustc"].ToArray() is not [var compiler]) return default;
        var targets = sections["pkg.rustc.target." + host].ToArray();
        if ((feed || sections.Any(g => g.Key.StartsWith("pkg.rustc.target."))) &&
            (targets is not [var target] || target.Fields.GetValueOrDefault("available") != "true")) return default;
        var version = compiler.Get("version")?.Split(' ')[0];
        if (version == null || RustVersion.Parse(version.Split('-')[0]) == null ||
            !Regex.IsMatch(version, @"\A[0-9.]+(-nightly|-beta(\.[0-9]+)?)?\z")) return default;
        var hash = compiler.Get("git_commit_hash") ?? compiler.Get("git-commit-hash");
        return (version, hash != null && Regex.IsMatch(hash, @"\A[0-9a-f]{7,64}\z") ? hash : null);
    }
}
