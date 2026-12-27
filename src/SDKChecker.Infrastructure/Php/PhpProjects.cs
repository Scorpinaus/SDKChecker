using System.Text.Json;
using System.Text.RegularExpressions;
using SDKChecker.Core;
using SDKChecker.Infrastructure.Maven;
using SDKChecker.Infrastructure.Composer;

namespace SDKChecker.Infrastructure.Php;

// Ownership depends only on observed files within this scan. Never open a manifest-supplied path.
internal sealed class PhpProjects(Func<string, bool> excluded, CancellationToken token)
{
    private static readonly StringComparer Paths = StringComparer.OrdinalIgnoreCase;
    private readonly Dictionary<string, string> manifests = new(Paths);
    private readonly Dictionary<string, string> sources = new(Paths);
    internal static bool Marker(string file) => Paths.Equals(Path.GetFileName(file), "composer.json") ||
        Paths.Equals(Path.GetExtension(file), ".php");

    internal void Observe(string file, string boundary)
    {
        if (file.Split('\\', '/').Any(p => Paths.Equals(p.TrimEnd(' ', '.'), "vendor"))) return;
        if (Paths.Equals(Path.GetExtension(file), ".php")) sources.TryAdd(file, boundary);
        else manifests.TryAdd(file, boundary);
    }

    private static IEnumerable<string> Ancestors(string file, string boundary)
    {
        for (var dir = Path.GetDirectoryName(file); dir != null; dir = Path.GetDirectoryName(dir))
        {
            yield return dir;
            if (Paths.Equals(dir, boundary)) yield break;
        }
    }

    internal void Collect(Dictionary<string, ProjectManifest> found, Action<string, string> skip)
    {
        var owners = new Dictionary<string, (string File, string Boundary, int Count)>(Paths);
        foreach (var (file, boundary) in manifests)
            owners[Path.GetDirectoryName(file)!] = (file, boundary, 0);
        foreach (var (file, boundary) in sources.OrderBy(p => Path.GetDirectoryName(p.Key)!.Length).ThenBy(p => p.Key, Paths))
        {
            token.ThrowIfCancellationRequested();
            var dir = Ancestors(file, boundary).FirstOrDefault(owners.ContainsKey) ?? Path.GetDirectoryName(file)!;
            if (!owners.TryGetValue(dir, out var owner)) owner = (file, boundary, 0);
            owners[dir] = (owner.File, owner.Boundary, owner.Count + 1);
        }
        foreach (var (file, boundary, count) in owners.Values)
        {
            token.ThrowIfCancellationRequested();
            var weak = !manifests.ContainsKey(file);
            var branch = Site(file, boundary);
            PhpProject project = new(null, null, null, [], branch, count, weak, false);
            try
            {
                MavenFiles.CheckUnlinked(file, boundary, excluded);
                if (!weak)
                {
                    using var stream = File.OpenRead(file);
                    project = Parse(MavenFiles.ReadText(stream, 256 * 1024), project);
                    project = project with { Composer = ComposerMetadata.Read(project.Composer!,
                        Path.GetDirectoryName(file)!, excluded, token, skip) };
                }
            }
            catch (Exception e) when (MavenFiles.Unreadable(e) || e is JsonException or InvalidOperationException)
            {
                skip(file, "PHP project metadata unavailable or malformed");
                project = project with { Invalid = true };
            }
            found[file] = new(file, [], null, null) { Php = project };
        }
    }

    private string? Site(string file, string boundary)
    {
        foreach (var dir in Ancestors(file, boundary))
        {
            token.ThrowIfCancellationRequested();
            var config = Path.Combine(dir, "herd.yml");
            if (excluded(config)) return "unknown";
            try
            {
                MavenFiles.CheckUnlinked(config, boundary, excluded);
                using var stream = File.OpenRead(config);
                var lines = MavenFiles.ReadText(stream, 65536).Split('\n')
                    .Where(s => Regex.IsMatch(s, @"^php\s*:")).ToArray();
                if (lines.Length == 0) return null;
                var match = Regex.Match(lines[0], """^php:\s*(['"]?)([0-9]{1,2}\.[0-9]{1,2})\1\s*(?:#.*)?$""");
                return lines.Length == 1 && match.Success ? match.Groups[2].Value : "unknown";
            }
            catch (FileNotFoundException) { }
            catch (Exception e) when (MavenFiles.Unreadable(e)) { return "unknown"; }
        }
        return null;
    }

    internal static PhpProject Parse(string text, PhpProject project)
    {
        using var json = JsonDocument.Parse(text, new JsonDocumentOptions { MaxDepth = 32, AllowDuplicateProperties = false });
        var root = json.RootElement;
        var extensions = new List<string>();
        static string Literal(JsonElement element)
        {
            if (element.ValueKind != JsonValueKind.String || element.GetString() is not { Length: > 0 and <= 256 } s)
                return "unsupported";
            var normalized = Regex.Replace(s.Trim(), @"(?<![0-9.])[vV](?=[0-9])", "");
            return Regex.IsMatch(normalized, @"\A[0-9. <>=^|,*~!+-]+\z") ? normalized : "unsupported";
        }
        string? Section(string key)
        {
            if (!root.TryGetProperty(key, out var section)) return null;
            if (section.ValueKind != JsonValueKind.Object) return "unsupported";
            string? rule = null;
            foreach (var p in section.EnumerateObject())
            {
                var name = p.Name.ToLowerInvariant();
                if (name == "php") rule = rule == null ? Literal(p.Value) : "unsupported";
                if (Regex.IsMatch(name, @"\Aext-[a-z0-9_][-a-z0-9_.]{0,63}\z"))
                    extensions.Add($"{key} · {name} {Literal(p.Value)}");
            }
            return rule;
        }
        var require = Section("require");
        var dev = Section("require-dev");
        string? platform = null;
        if (root.TryGetProperty("config", out var config))
        {
            if (config.ValueKind != JsonValueKind.Object) platform = "unsupported";
            else if (config.TryGetProperty("platform", out var values))
            {
                if (values.ValueKind != JsonValueKind.Object) platform = "unsupported";
                else if (values.TryGetProperty("php", out var php)) platform = Literal(php);
            }
        }
        var composer = ComposerMetadata.Manifest(root, Literal);
        var conflicts = composer.Rules.Where(r => r.Section == "conflict" && r.Name == "php").ToArray();
        return project with { Require = require, Dev = dev, Extensions = extensions.ToArray(), Platform = platform,
            Composer = composer, Conflict = conflicts.Length > 1 ? "unsupported" : conflicts.FirstOrDefault()?.Value };
    }
}
