using System.Text.RegularExpressions;
using SDKChecker.Core;
using SDKChecker.Infrastructure.Maven;
using static SDKChecker.Infrastructure.Rust.RustMetadata;

namespace SDKChecker.Infrastructure.Rust;

internal sealed class RustProjects(Func<string, bool> excluded, CancellationToken token)
{
    private static readonly StringComparer Paths = StringComparer.OrdinalIgnoreCase;
    private readonly Dictionary<string, string> files = new(Paths);
    private readonly Dictionary<string, Section[]> tables = new(Paths);
    private readonly Dictionary<string, ILookup<string, CargoDependency>> locks = new(Paths);
    internal static bool Marker(string path) => Paths.Equals(Path.GetFileName(path), "Cargo.toml");
    internal void Observe(string path, string boundary)
    {
        if (!path.Split('\\', '/').Any(p => Paths.Equals(p, "target") || Paths.Equals(p, "registry") && path.Contains(@"\registry\src\", StringComparison.OrdinalIgnoreCase)))
            files.TryAdd(path, boundary);
    }

    internal void Collect(Dictionary<string, ProjectManifest> found, Action<string, string> skip)
    {
        foreach (var file in files.Keys)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                tables[file] = Tables(Read(file, excluded, 512 * 1024) ?? throw new IOException(), token).ToArray();
            }
            catch (Exception e) when (MavenFiles.Unreadable(e)) { skip(file, "Cargo manifest unavailable, linked or oversized"); }
        }
        foreach (var (file, sections) in tables)
        {
            token.ThrowIfCancellationRequested();
            var project = Parse(file, sections);
            found[file] = new(file, [], null, null) { Rust = project };
        }
        var members = tables.Keys.Where(f => found[f].Rust!.Workspace != null)
            .ToLookup(f => found[f].Rust!.Workspace!, Paths);
        foreach (var group in members)
        {
            token.ThrowIfCancellationRequested();
            var owner = found[group.Key];
            found[group.Key] = owner with { Rust = owner.Rust! with { Members = group.Where(f => !Paths.Equals(f, group.Key)).ToArray() } };
        }
    }

    private static bool Matches(string? list, string relative)
    {
        if (list == null) return false;
        foreach (var item in list.Trim('[', ']').Split(',', StringSplitOptions.TrimEntries))
        {
            if (Literal(item) is not { } pattern) continue;
            if (pattern.StartsWith("./")) pattern = pattern[2..];
            var parts = pattern.TrimEnd('/').Split('/');
            var actual = relative.Split('/');
            if (parts.Length == actual.Length && parts.Zip(actual).All(p => p.First == "*" || Paths.Equals(p.First, p.Second)))
                return true;
        }
        return false;
    }

    private RustProject Parse(string file, Section[] sections)
    {
        var issues = new HashSet<string>();
        var package = sections.FirstOrDefault(s => s.Name == "package");
        var name = SafeName(package?.Get("name"));
        if (sections.Any(s => s.Fields.ContainsKey("?")) || name == null && !sections.Any(s => s.Name == "workspace"))
            issues.Add("Incomplete or unsupported Cargo manifest");
        var directory = Path.GetDirectoryName(file)!;
        var boundary = files[file];
        string? workspace = null, tool = null, declared = null, lockFile = null;
        var components = false;
        for (var dir = directory; dir != null; dir = Path.GetDirectoryName(dir))
        {
            token.ThrowIfCancellationRequested();
            var candidate = Path.Combine(dir, "Cargo.toml");
            if (workspace == null && tables.TryGetValue(candidate, out var parent) &&
                parent.FirstOrDefault(s => s.Name == "workspace") is { } ws)
            {
                var relative = Path.GetRelativePath(dir, directory).Replace('\\', '/');
                if (relative == "." || Matches(ws.Fields.GetValueOrDefault("members"), relative) &&
                    !Matches(ws.Fields.GetValueOrDefault("exclude"), relative)) workspace = candidate;
            }
            if (tool == null)
            {
                foreach (var marker in new[] { "rust-toolchain", "rust-toolchain.toml" })
                {
                    var path = Path.Combine(dir, marker);
                    try
                    {
                        if (Read(path, excluded, 64 * 1024) is not { } text) continue;
                        if (tool != null) { issues.Add("Both toolchain files present · legacy takes precedence"); break; }
                        tool = path;
                        var config = Tables(text, token).FirstOrDefault(s => s.Name == "toolchain");
                        var value = config?.Get("channel") ?? (marker == "rust-toolchain" ? text.Trim() : null);
                        if (RustVersion.Split(value).Channel != null) declared = value;
                        else issues.Add("Unsupported toolchain selection");
                        components = config?.Fields.Keys.Any(k => k is "components" or "targets") == true;
                    }
                    catch (Exception e) when (MavenFiles.Unreadable(e))
                    { tool = path; issues.Add("Toolchain file unavailable"); break; }
                }
            }
            if (Paths.Equals(dir, boundary)) break;
        }
        var shared = workspace == null ? [] : tables[workspace];
        var minimum = package?.Get("rust-version");
        if (package?.Fields.GetValueOrDefault("rust-version.workspace") == "true" ||
            package?.Fields.GetValueOrDefault("rust-version")?.Contains("workspace") == true)
        {
            minimum = shared.FirstOrDefault(s => s.Name == "workspace.package")?.Get("rust-version");
            if (minimum == null) issues.Add("Unresolved workspace minimum");
        }
        if (minimum == null && package?.Fields.ContainsKey("rust-version") == true) issues.Add("Unsupported rust-version");
        if (minimum != null && RustVersion.Minimum(minimum) == null) { minimum = null; issues.Add("Invalid rust-version"); }

        var deps = new List<CargoDependency>();
        var lockPath = Path.Combine(Path.GetDirectoryName(workspace ?? file)!, "Cargo.lock");
        try
        {
            if (!locks.ContainsKey(lockPath) && Read(lockPath, excluded) is { } text)
                locks[lockPath] = Locked(text).ToLookup(d => d.Name);
            if (locks.ContainsKey(lockPath)) lockFile = lockPath;
        }
        catch (Exception e) when (MavenFiles.Unreadable(e)) { issues.Add("Lockfile unavailable or oversized"); }
        var locked = locks.GetValueOrDefault(lockPath);
        foreach (var section in sections)
        {
            token.ThrowIfCancellationRequested();
            var target = section.Name.StartsWith("target.");
            var parts = section.Name.Split('.');
            var index = Array.FindIndex(parts, p => p is "dependencies" or "dev-dependencies" or "build-dependencies");
            if (index < 0 || index > 0 && !target) continue;
            var kind = parts[index];
            if (index + 1 < parts.Length)
                Add(parts[index + 1], "{ " + string.Join(", ", section.Fields.Select(p => p.Key + "=" + p.Value)) + " }");
            else foreach (var (key, value) in section.Fields) Add(key, value);

            void Add(string key, string value)
            {
                token.ThrowIfCancellationRequested();
                if (deps.Count >= 10000) { issues.Add("Dependency evidence truncated"); return; }
                if (SafeName(Literal(key) ?? key) is not { } crate) { issues.Add("Unsupported dependency key"); return; }
                if (Field(value, "workspace") == "true")
                    value = shared.FirstOrDefault(s => s.Name == "workspace.dependencies")?.Fields.GetValueOrDefault(key) ?? "";
                crate = SafeName(Literal(Field(value, "package"))) ?? crate;
                var requirement = Literal(value) ?? Literal(Field(value, "version"));
                if (requirement == null || !Regex.IsMatch(requirement, @"\A[=^]?[0-9]+(\.[0-9]+){0,2}\z")) requirement = null;
                var source = Field(value, "git") != null ? "git" : Field(value, "path") != null ? "path" :
                    Field(value, "registry") != null ? "other registry" : "crates.io";
                if (target) source += " · target conditional";
                var dep = new CargoDependency(crate, kind, requirement, source);
                deps.Add(dep);
                if (locked == null || source != "crates.io") return;
                foreach (var row in locked[crate].Where(l => l.Source == source))
                {
                    if (deps.Count >= 10000) { issues.Add("Dependency evidence truncated"); break; }
                    deps.Add(dep with { Locked = row.Locked, Satisfies = RustVersion.Accepts(requirement, row.Locked!) });
                }
            }
        }
        if (locked != null)
        {
            var seen = deps.Where(d => d.Locked != null).Select(d => (d.Name, d.Source, d.Locked)).ToHashSet();
            foreach (var row in locked.SelectMany(g => g))
            {
                token.ThrowIfCancellationRequested();
                if (deps.Count >= 10000) { issues.Add("Dependency evidence truncated"); break; }
                if (!seen.Contains((row.Name, row.Source, row.Locked))) deps.Add(row);
            }
        }
        return new(boundary, name, workspace, minimum, tool, declared, components, deps, issues.ToArray()) { LockFile = lockFile };
    }

    private static string? Field(string value, string name) => value.Trim('{', '}').Split(',')
        .Select(p => p.Split('=', 2, StringSplitOptions.TrimEntries))
        .FirstOrDefault(p => p.Length == 2 && p[0] == name)?[1];

    private static string? SafeName(string? value) => value is { Length: <= 128 } &&
        Regex.IsMatch(value, @"\A[a-zA-Z0-9_-]+\z") ? value : null;

    private IEnumerable<CargoDependency> Locked(string text)
    {
        foreach (var section in Tables(text, token))
        {
            if (section.Name != "[package]" || SafeName(section.Get("name")) is not { } name ||
                section.Get("version") is not { } version || RustVersion.Parse(version) == null) continue;
            var source = section.Get("source") switch
            {
                "registry+https://github.com/rust-lang/crates.io-index" or "sparse+https://index.crates.io/" => "crates.io",
                null => "local or unspecified",
                { } s when s.StartsWith("git+") => "git",
                _ => "other registry"
            };
            yield return new(name, "lock only", null, source, version);
        }
    }
}
