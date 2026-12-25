using System.IO.Enumeration;
using SDKChecker.Core;

namespace SDKChecker.Infrastructure.Node;

internal static class NodeWorkspaces
{
    // Resolve only against manifests already admitted by the walker. Patterns never open paths.
    public static async Task Resolve(Dictionary<string, ProjectManifest> found, HashSet<string> yaml,
        List<string> skipped, CancellationToken token)
    {
        var roots = new Dictionary<string, (string File, IReadOnlyList<string> Patterns, string Manager)>(
            StringComparer.OrdinalIgnoreCase);
        var projects = found.Values.Where(p => p.Node != null).OrderBy(p => p.ProjectPath.Length).ToArray();
        foreach (var p in projects)
        {
            token.ThrowIfCancellationRequested();
            var node = p.Node!;
            if (node.Patterns.Count != 0 && !node.Manager.StartsWith("pnpm"))
                roots[Path.GetDirectoryName(p.ProjectPath)!] = (p.ProjectPath, node.Patterns, node.Manager);
        }

        foreach (var file in yaml)
        {
            token.ThrowIfCancellationRequested();
            var folder = Path.GetDirectoryName(file)!;
            roots.Remove(folder);
            try
            {
                var patterns = ParseYaml(await NodeReader.Text(file, token).ConfigureAwait(false) ?? "");
                var manifest = Path.Combine(folder, "package.json");
                var manager = "pnpm";
                if (found.TryGetValue(manifest, out var p) && p.Node is { } node)
                {
                    if (node.Manager.StartsWith("pnpm")) manager = node.Manager;
                    found[manifest] = p with { Node = node with { Patterns = patterns } };
                }
                roots[folder] = (file, patterns, manager);
            }
            catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                skipped.Add($"{file} · {e.Message}");
            }
        }

        foreach (var (folder, root) in roots.ToArray())
        {
            if (root.Patterns.Count <= 256 && root.Patterns.All(Supported)) continue;
            skipped.Add($"Unsupported workspace patterns · {root.File}");
            roots.Remove(folder);
        }
        foreach (var project in projects)
        {
            token.ThrowIfCancellationRequested();
            var p = found[project.ProjectPath];
            var node = p.Node!;
            var folder = Path.GetDirectoryName(p.ProjectPath)!;
            var parents = new List<string>();
            for (var dir = Path.GetDirectoryName(folder); dir != null; dir = Path.GetDirectoryName(dir))
            {
                if (!roots.TryGetValue(dir, out var root)) continue;
                var parts = Path.GetRelativePath(dir, folder).Split(Path.DirectorySeparatorChar);
                var included = false;
                foreach (var pattern in root.Patterns)
                {
                    token.ThrowIfCancellationRequested();
                    if (!Matches(pattern.TrimStart('!').TrimEnd('/'), parts)) continue;
                    if (pattern.StartsWith('!')) { included = false; break; }
                    included = true;
                }
                if (!included) continue;
                parents.Add(root.File);
                if (parents.Count == 1 && node.Manager == "Unknown" && root.Manager != "Unknown")
                    node = node with { Manager = root.Manager, ManagerEvidence = [$"Workspace · {root.File}"] };
            }
            if (parents.Count != 0)
                found[p.ProjectPath] = p with { Node = node with { Workspaces = parents } };
        }
    }

    private static bool Supported(string pattern)
    {
        var body = pattern.TrimStart('!');
        return body.Length is > 0 and <= 256 && !body.StartsWith('/') &&
            body.IndexOfAny(['[', ']', '{', '}', '\\', '(', ')', ':', '!']) < 0 &&
            !body.Split('/').Contains("..");
    }

    private static bool Matches(string pattern, string[] path)
    {
        // Each slot represents a reachable path prefix after the preceding pattern segment.
        var reachable = new bool[path.Length + 1];
        reachable[0] = true;
        foreach (var segment in pattern.Split('/'))
        {
            if (segment == ".") continue;
            if (segment == "**")
            {
                for (var i = 1; i <= path.Length; i++) reachable[i] |= reachable[i - 1];
                continue;
            }
            for (var i = path.Length; i > 0; i--)
                reachable[i] = reachable[i - 1] && FileSystemName.MatchesSimpleExpression(segment, path[i - 1]);
            reachable[0] = false;
        }
        return reachable[^1];
    }

    private static string[] ParseYaml(string text)
    {
        var patterns = new List<string>();
        var reading = false;
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Split('#')[0].TrimEnd();
            if (line.Length == 0) continue;
            if (line.StartsWith("packages:", StringComparison.Ordinal))
            {
                reading = true;
                var rest = line[9..].Trim();
                if (rest.Length == 0) continue;
                if (!rest.StartsWith('[') || !rest.EndsWith(']')) throw new InvalidDataException("Unsupported pnpm packages.");
                patterns.AddRange(rest[1..^1].Split(',', StringSplitOptions.RemoveEmptyEntries));
                break;
            }
            if (!reading) continue;
            if (line.TrimStart().StartsWith("- ")) patterns.Add(line.Trim()[2..]);
            else if (!char.IsWhiteSpace(line[0])) break;
            else throw new InvalidDataException("Unsupported pnpm list.");
        }
        if (!reading) throw new InvalidDataException("No explicit pnpm packages list.");
        return patterns.Select(s => s.Trim().Trim('\'', '"')).ToArray();
    }
}
