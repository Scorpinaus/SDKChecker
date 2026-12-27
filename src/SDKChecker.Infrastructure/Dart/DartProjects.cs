using System.Text.Json;
using System.Text.RegularExpressions;
using SDKChecker.Core;
using SDKChecker.Infrastructure.Maven;

namespace SDKChecker.Infrastructure.Dart;

internal sealed class DartProjects(Func<string, bool> excluded, CancellationToken token)
{
    private static readonly StringComparer Paths = StringComparer.OrdinalIgnoreCase;
    private readonly Dictionary<string, string> files = new(Paths);
    internal static bool Marker(string path) => Paths.Equals(Path.GetFileName(path), "pubspec.yaml");
    internal void Observe(string file, string boundary) => files.TryAdd(file, boundary);

    private sealed class Spec(string path)
    {
        public string Path => path;
        public string Home => System.IO.Path.GetDirectoryName(path)!;
        public Dictionary<string, string> Fields = [];
        public List<string> Members = [];
        public List<DartPackage> Packages = [];
        public List<string> Issues = [];
        public Spec? Root;
        public bool Invalid;
        public bool Flutter;
        public string? Name => Identifier(Fields.GetValueOrDefault("name"));
        public string? Version => Release(Fields.GetValueOrDefault("version"));
        public string? Sdk => Constraint(Fields.GetValueOrDefault("environment.sdk"));
    }

    private static string? Identifier(string? s) => s is { Length: <= 128 } && Regex.IsMatch(s, @"\A[a-zA-Z_]\w*\z") ? s : null;
    private static string? Release(string? s) => s is { Length: <= 96 } && Regex.IsMatch(s, @"\A[0-9]+\.[0-9]+\.[0-9]+(?:[-+][a-zA-Z0-9.+-]+)?\z") ? s : null;
    private static string? Constraint(string? s) => s is { Length: <= 256 } && (s == "any" ||
        Regex.IsMatch(s, @"\A[0-9.<>^= ]+\z")) ? s : null;

    private string? Read(Spec spec, string relative)
    {
        token.ThrowIfCancellationRequested();
        var path = Path.Combine(spec.Home, relative);
        try
        {
            MavenFiles.CheckUnlinked(path, spec.Home, excluded);
            using var stream = File.OpenRead(path);
            return MavenFiles.ReadText(stream, 512 * 1024);
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { return null; }
    }

    // Literal block maps and a workspace list only. Never resolve tags, merges or aliases.
    private Dictionary<string, string> Parse(string text, List<string>? members = null)
    {
        var fields = new Dictionary<string, string>();
        var stack = new Stack<(int Indent, string Path)>();
        using var reader = new StringReader(text);
        while (reader.ReadLine() is { } raw)
        {
            token.ThrowIfCancellationRequested();
            if (raw.Length > 4096 || raw.Contains('\t')) throw new InvalidDataException();
            var line = raw.Split('#', 2)[0].TrimEnd();
            if (line.Length == 0) continue;
            var indent = line.Length - line.TrimStart().Length;
            line = line.TrimStart();
            while (stack.Count > 0 && stack.Peek().Indent >= indent) stack.Pop();
            if (stack.Count > 12 || fields.Count > 16000 || members?.Count > 256 ||
                Regex.IsMatch(line, @"(?:^|[\s:[{,])[&*!]|^<<:")) throw new InvalidDataException();
            var parent = stack.Count == 0 ? "" : stack.Peek().Path;
            if (indent > 0 && stack.Count == 0) throw new InvalidDataException();
            if (line.StartsWith("- "))
            {
                if (parent == "workspace") members?.Add(Unquote(line[2..].Trim()));
                else if (parent is "environment" or "dependencies" or "dev_dependencies" or "dependency_overrides")
                    throw new InvalidDataException();
                continue;
            }
            var pair = line.Split(':', 2, StringSplitOptions.TrimEntries);
            if (pair.Length != 2 || Identifier(Unquote(pair[0])) is not { } key)
            {
                if (parent.Length == 0 || parent == "environment") throw new InvalidDataException();
                continue;
            }
            var path = parent.Length == 0 ? key : parent + "." + key;
            var value = Unquote(pair[1]);
            if (!fields.TryAdd(path, value)) throw new InvalidDataException();
            if (value == "") stack.Push((indent, path));
            else if (path == "workspace" && value.StartsWith('[') && value.EndsWith(']'))
                members?.AddRange(value[1..^1].Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Select(Unquote));
            else if (path is "environment" or "workspace" or "dependencies" or "dev_dependencies" or "dependency_overrides" && value != "{}")
                throw new InvalidDataException();
        }
        return fields;

        static string Unquote(string s) => s.Length >= 2 && s[0] is '"' or '\'' && s[^1] == s[0] ? s[1..^1] : s;
    }

    private void Manifest(Spec spec)
    {
        var fields = Parse(Read(spec, "pubspec.yaml") ?? throw new IOException(), spec.Members);
        spec.Fields = fields;
        foreach (var (path, value) in fields)
        {
            if (path.Split('.') is not ["dependencies" or "dev_dependencies" or "dependency_overrides", var name]) continue;
            var source = new[] { "sdk", "path", "git", "hosted" }.FirstOrDefault(k => fields.ContainsKey(path + "." + k))
                ?? (value.StartsWith('{') ? "unknown" : "hosted");
            var flutter = fields.GetValueOrDefault(path + ".sdk") == "flutter" ||
                Regex.IsMatch(value, @"\A\{\s*sdk:\s*flutter\s*\}\z");
            if (source == "unknown" && !flutter) spec.Invalid = true;
            spec.Flutter |= flutter && !path.StartsWith("dependency_overrides.");
            spec.Packages.Add(new(name, "Declared · " + path.Split('.')[0], flutter ? "sdk flutter · bundled" : source,
                Constraint(fields.GetValueOrDefault(path + ".version") ?? value) ?? "unspecified or unsupported"));
        }
        if (fields.ContainsKey("environment.sdk") && spec.Sdk == null) spec.Invalid = true;
    }

    private (string? Pin, string? Issue) Selection(Spec spec)
    {
        for (var dir = spec.Home; dir != null; dir = Path.GetDirectoryName(dir))
        {
            token.ThrowIfCancellationRequested();
            try
            {
                var file = Path.Combine(dir, ".fvmrc");
                MavenFiles.CheckUnlinked(file, dir, excluded);
                using var stream = File.OpenRead(file);
                using var doc = JsonDocument.Parse(MavenFiles.ReadText(stream, 65536), new() { MaxDepth = 12 });
                var root = doc.RootElement;
                if (root.EnumerateObject().GroupBy(p => p.Name).Any(g => g.Count() > 1)) return (null, "invalid or unavailable .fvmrc");
                var pin = root.TryGetProperty("flutter", out var value) ? value.GetString() : null;
                var exact = DartProject.Stable(pin) != null;
                if (root.TryGetProperty("flavors", out _) || root.TryGetProperty("cachePath", out _) ||
                    root.TryGetProperty("flutterUrl", out _)) return (exact ? pin : null, ".fvmrc flavors or custom source");
                if (exact) return (pin, null);
                return (null, pin is "stable" or "beta" or "master" or "dev" ? $".fvmrc mutable channel {pin}" : "unsupported .fvmrc");
            }
            catch (FileNotFoundException) { }
            catch (Exception e) when (MavenFiles.Unreadable(e) || e is JsonException or InvalidOperationException)
            { return (null, "invalid or unavailable .fvmrc"); }
            if (Paths.Equals(dir, files[spec.Path])) break;
        }
        return (null, null);
    }

    private void Shared(Spec spec, Dictionary<string, Spec> specs)
    {
        try
        {
            if (Read(spec, "pubspec.lock") is { } text)
            {
                var fields = Parse(text);
                foreach (var (key, value) in fields)
                    if (key.Split('.') is ["packages", var name, "version"] && Release(value) is { } version)
                    {
                        var source = fields.GetValueOrDefault($"packages.{name}.source");
                        spec.Packages.Add(new(name, "Locked · installation unverified",
                            source == "sdk" && fields.GetValueOrDefault($"packages.{name}.description") == "flutter"
                                ? "sdk flutter · bundled" : source is "git" or "hosted" or "path" or "sdk" ? source : "unknown", version));
                    }
            }
        }
        catch (Exception e) when (MavenFiles.Unreadable(e)) { spec.Issues.Add("Lock unavailable or unsupported"); }
        try
        {
            if (Read(spec, ".dart_tool/package_config.json") is not { } json) return;
            using var doc = JsonDocument.Parse(json, new() { MaxDepth = 16 });
            var root = doc.RootElement;
            if (root.GetProperty("configVersion").GetInt32() != 2) throw new InvalidDataException();
            foreach (var entry in root.GetProperty("packages").EnumerateArray())
            {
                token.ThrowIfCancellationRequested();
                if (Identifier(entry.GetProperty("name").GetString()) is not { } name) continue;
                var uri = entry.GetProperty("rootUri").GetString();
                string? observed = null;
                string? mapping = null;
                // Resolve only against independently inspected manifests. Never open a URI.
                if (uri is { Length: <= 512 } && (uri == ".." || uri.StartsWith("../")) &&
                    uri.Split('/').Skip(1).All(p => Regex.IsMatch(p, @"\A[a-zA-Z0-9_-]*\z")))
                {
                    var path = Path.Combine(spec.Home, uri.Length > 3 ? uri[3..] : "", "pubspec.yaml");
                    if (specs.TryGetValue(Path.GetFullPath(path), out var local) && local.Name == name)
                    {
                        mapping = local.Path;
                        observed = local.Version;
                    }
                }
                spec.Packages.Add(new(name, observed == null ? "Mapped · unverified" : "Mapped · observed local pubspec",
                    "package_config", observed, mapping));
            }
        }
        catch (Exception e) when (MavenFiles.Unreadable(e) || e is JsonException or InvalidOperationException or KeyNotFoundException or FormatException)
        { spec.Issues.Add("Package configuration unavailable or unsupported"); }
    }

    internal void Collect(Dictionary<string, ProjectManifest> found, Action<string, string> skip)
    {
        var specs = files.Keys.ToDictionary(p => p, p => new Spec(p), Paths);
        foreach (var spec in specs.Values)
        {
            try { Manifest(spec); }
            catch (Exception e) when (MavenFiles.Unreadable(e))
            {
                spec.Invalid = true;
                spec.Issues.Add("Unreadable or unsupported pubspec");
                skip(spec.Path, spec.Issues[0]);
            }
        }
        foreach (var root in specs.Values.Where(s => s.Fields.ContainsKey("workspace")))
        {
            root.Root = root;
            foreach (var member in root.Members)
            {
                token.ThrowIfCancellationRequested();
                if (member.Length > 512 || !member.Split('/').All(p => Regex.IsMatch(p, @"\A[a-zA-Z0-9_-]+\z")) ||
                    !specs.TryGetValue(Path.GetFullPath(Path.Combine(root.Home, member, "pubspec.yaml")), out var child) ||
                    child.Fields.GetValueOrDefault("resolution") != "workspace" || child.Fields.ContainsKey("workspace"))
                { root.Invalid = true; continue; }
                if (child.Root != null) child.Root.Invalid = root.Invalid = true;
                child.Root = root;
            }
        }
        foreach (var group in specs.Values.GroupBy(s => (s.Root ?? s).Path, Paths))
        {
            var owner = specs[group.Key];
            Shared(owner, specs);
            var rules = group.Select(s => s.Sdk).OfType<string>().Distinct().ToArray();
            var invalid = group.Any(s => s.Invalid || s.Fields.ContainsKey("resolution") &&
                (s.Root == null || s.Root == s || s.Fields["resolution"] != "workspace"));
            var bundle = group.Any(s => s.Flutter);
            var selections = bundle ? group.Select(Selection).ToArray() : [];
            var pins = selections.Select(s => s.Pin).OfType<string>().Distinct().ToArray();
            var flutter = bundle ? new FlutterProject(group.Where(s => s.Fields.ContainsKey("environment.flutter"))
                .Select(s => new FlutterConstraint(Constraint(s.Fields["environment.flutter"]) ?? "unsupported", s.Sdk)).ToArray(),
                pins.Length == 1 ? pins[0] : null, pins.Length > 1 || selections.Any(s => s.Issue != null)) : null;
            foreach (var spec in group)
            {
                if (pins.Length > 1) spec.Issues.Add("Conflicting workspace .fvmrc pins");
                spec.Issues.AddRange(selections.Select(s => s.Issue).OfType<string>().Distinct());
                if (!bundle && (spec.Fields.ContainsKey("environment.flutter") ||
                    !excluded(Path.Combine(spec.Home, ".metadata")) && File.Exists(Path.Combine(spec.Home, ".metadata"))))
                    spec.Issues.Add("Flutter hint only · no SDK dependency");
                if (invalid) spec.Issues.Add("Incomplete workspace or SDK rules");
                found[spec.Path] = new(spec.Path, [], null, null)
                {
                    Dart = new(spec.Name, spec.Version, spec.Sdk, spec.Root?.Path, rules, bundle, invalid,
                        spec.Packages.ToArray(), spec.Issues.ToArray()) { Flutter = flutter }
                };
            }
        }
    }
}
