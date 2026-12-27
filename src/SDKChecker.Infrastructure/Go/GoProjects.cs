using System.Text.RegularExpressions;
using SDKChecker.Core;
using SDKChecker.Infrastructure.Maven;

namespace SDKChecker.Infrastructure.Go;

internal sealed class GoProjects(Func<string, bool> excluded, CancellationToken token)
{
    private static readonly StringComparer Paths = StringComparer.OrdinalIgnoreCase;
    private readonly Dictionary<string, string> files = new(Paths);
    private static readonly Regex Module = new(@"\A[a-zA-Z0-9_~.-]+(?:/[a-zA-Z0-9_~.-]+)*\z", RegexOptions.NonBacktracking);
    private static readonly Regex Version = new(@"\Av[0-9]+(?:\.[0-9]+){2}(?:[-+][a-zA-Z0-9.+-]+)?\z", RegexOptions.NonBacktracking);
    private static bool Name(string text) => text.Length <= 512 && Module.IsMatch(text) &&
        !text.Split('/').Any(part => part is "." or "..");
    private static bool Release(string text) => text.Length <= 128 && Version.IsMatch(text);

    internal static bool Marker(string path) => Path.GetFileName(path).ToLowerInvariant() is "go.mod" or "go.work";

    internal void Observe(string file, string boundary)
    {
        if (!file.Split('\\', '/').Any(s => Paths.Equals(s.TrimEnd(' ', '.'), "vendor")))
            files.TryAdd(file, boundary);
    }

    internal void Collect(Dictionary<string, ProjectManifest> found, Action<string, string> skip)
    {
        foreach (var (file, boundary) in files)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                var data = Parse(file, boundary);
                found.Add(file, new(file, [], null, null) { Go = data });
            }
            catch (Exception e) when (MavenFiles.Unreadable(e)) { skip(file, "Go metadata unavailable, linked or oversized"); }
        }
        // Resolve only independently read owners. Never follow a directive into the filesystem.
        foreach (var file in files.Keys)
        {
            token.ThrowIfCancellationRequested();
            if (!found.TryGetValue(file, out var manifest) || manifest.Go is not { } go) continue;
            var members = go.Members.Where(found.ContainsKey).ToArray();
            var dependencies = go.Dependencies.Where(d => d.Replacement == null ||
                !Path.IsPathRooted(d.Replacement) || found.ContainsKey(d.Replacement)).ToArray();
            if (members.Length != go.Members.Count || dependencies.Length != go.Dependencies.Count)
                found[file] = manifest with { Go = go with { Members = members, Dependencies = dependencies,
                    Declared = go.Declared with { Invalid = true }, Issues = [.. go.Issues, "Member or replacement unavailable"] } };
        }
    }

    private GoProject Parse(string file, string boundary)
    {
        var directory = Path.GetDirectoryName(file)!;
        var work = Paths.Equals(Path.GetFileName(file), "go.work");
        var dependencies = new List<GoDependency>();
        var members = new HashSet<string>(Paths);
        var issues = new HashSet<string>();
        string? module = null, minimum = null, suggestion = null, block = null, workspace = null;
        var invalid = false;

        void Invalid(string reason)
        {
            invalid = true;
            issues.Add(reason);
        }

        string? Member(string value)
        {
            if (value[0] is '"' or '\x60')
            {
                if (value.Length < 3 || value[^1] != value[0]) return null;
                value = value[1..^1];
            }
            var relative = value.Replace('\\', '/');
            if (relative.StartsWith("./", StringComparison.Ordinal)) relative = relative[2..];
            if (relative != "." && (!Name(relative) || relative.Split('/').Any(p => p.EndsWith('.')))) return null;
            var target = Path.GetFullPath(Path.Combine(directory, relative, "go.mod"));
            return files.TryGetValue(target, out var root) && Paths.Equals(boundary, root) ? target : null;
        }

        string Read(string path)
        {
            MavenFiles.CheckUnlinked(path, boundary, excluded);
            using var stream = File.OpenRead(path);
            return MavenFiles.ReadText(stream, 1024 * 1024);
        }

        foreach (var raw in Read(file).Split('\n'))
        {
            token.ThrowIfCancellationRequested();
            if (raw.Length > 4096) { Invalid("Oversized Go directive"); continue; }
            var comment = raw.IndexOf("//", StringComparison.Ordinal);
            if (comment > 0 && !char.IsWhiteSpace(raw[comment - 1]))
            { Invalid("Unsupported Go literal"); continue; }
            var split = raw.Split("//", 2);
            var fields = split[0].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (fields.Length == 0) continue;
            if (block != null && fields is [")"]) { block = null; continue; }
            if (block == null && fields is ["use" or "require" or "exclude" or "replace", "("])
            { block = fields[0]; continue; }
            var directive = block ?? fields[0];
            var args = block == null ? fields[1..] : fields;
            switch (directive)
            {
                case "module" when !work && module == null && args is [var name] && Name(name):
                    module = name;
                    break;
                case "go" when minimum == null && args is [var min] && GoVersion.Order(min) != null:
                    minimum = min;
                    break;
                case "toolchain" when suggestion == null && args is [var tool] &&
                    (tool == "default" || GoVersion.Named(tool) != null):
                    suggestion = tool;
                    break;
                case "use" when work && args is [var path] && Member(path) is { } member && members.Add(member):
                    break;
                case "require" or "exclude" when !work && args is [var id, var version] && Name(id) && Release(version):
                    var indirect = directive == "require" && split.Length == 2 && split[1].Trim() == "indirect";
                    dependencies.Add(new(indirect ? "require indirect" : directive, id, version));
                    break;
                case "replace":
                    var arrow = Array.IndexOf(args, "=>");
                    if (arrow is 1 or 2 && Name(args[0]) && (arrow == 1 || Release(args[1])))
                    {
                        var replacement = args[(arrow + 1)..];
                        var target = replacement switch
                        {
                            [var local] when local == "." || local.StartsWith("./") || local.StartsWith(@".\") => Member(local),
                            [var remote, var revision] when Name(remote) && Release(revision) => remote + " " + revision,
                            _ => null
                        };
                        if (target != null)
                        {
                            dependencies.Add(new("replace", args[0], arrow == 2 ? args[1] : null, target));
                            break;
                        }
                    }
                    Invalid("Rejected or unverified replace directive");
                    break;
                default:
                    Invalid("Unsupported, duplicate or out-of-scope Go directive");
                    break;
            }
        }
        if (GoVersion.Order(GoVersion.Named(suggestion)) is { } suggested && suggested < GoVersion.Order(minimum))
            Invalid("Suggested toolchain below declared minimum");
        if (block != null || !work && module == null) Invalid("Incomplete Go manifest");
        if (!work)
        {
            for (var current = directory; current != null; current = Path.GetDirectoryName(current))
            {
                var candidate = Path.Combine(current, "go.work");
                if (files.ContainsKey(candidate) || excluded(candidate)) { workspace = candidate; break; }
                if (Paths.Equals(current, boundary)) break;
            }
            Evidence("go.sum", false);
        }
        Evidence(Path.Combine("vendor", "modules.txt"), true);
        return new(module, new(minimum, suggestion, invalid), members.ToArray(), dependencies, issues.ToArray())
            { Workspace = workspace };

        void Evidence(string relative, bool vendor)
        {
            try
            {
                foreach (var raw in Read(Path.Combine(directory, relative)).Split('\n'))
                {
                    token.ThrowIfCancellationRequested();
                    if (raw.Length > 4096) { issues.Add("Oversized dependency entry"); continue; }
                    if (string.IsNullOrWhiteSpace(raw) || vendor && !raw.StartsWith("# ")) continue;
                    var fields = raw.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                    if (vendor && fields is ["#", var id, var version, ..] && Name(id) && Release(version))
                        dependencies.Add(new("vendor listing", id, version));
                    else if (!vendor && fields is [var name, var revision, var hash] && Name(name) &&
                        Release(revision.EndsWith("/go.mod") ? revision[..^7] : revision) &&
                        Regex.IsMatch(hash, @"\Ah1:[a-zA-Z0-9+/]+={0,2}\z"))
                        dependencies.Add(new("checksum only", name, revision));
                    else issues.Add("Unverified entry in " + relative);
                }
            }
            catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { }
            catch (Exception e) when (MavenFiles.Unreadable(e)) { issues.Add("Unavailable or oversized " + relative); }
        }
    }
}
