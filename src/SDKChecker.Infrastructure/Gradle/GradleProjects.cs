using System.Text.RegularExpressions;
using SDKChecker.Core;
using SDKChecker.Infrastructure.Java;
using SDKChecker.Infrastructure.Maven;

namespace SDKChecker.Infrastructure.Gradle;

internal sealed class GradleProjects(Func<string, bool> excluded, CancellationToken token)
{
    private static readonly StringComparer Paths = StringComparer.OrdinalIgnoreCase;
    private static readonly string[] Names = ["settings.gradle", "settings.gradle.kts", "build.gradle", "build.gradle.kts"];
    private static readonly Regex Wrapper = new(@"\Ahttps://(?:services|downloads)\.gradle\.org/distributions/gradle-([0-9.]+)-(bin|all)\.zip\z",
        RegexOptions.NonBacktracking);
    private readonly Dictionary<string, string> roots = new(Paths);

    internal static bool IsMarker(string path) => Names.Contains(Path.GetFileName(path), Paths);

    internal void Observe(string path, string boundary)
    {
        if (!MavenFiles.Local(path) || path.Split(Path.DirectorySeparatorChar).Any(part =>
            part.ToLowerInvariant() is "build" or "out" or ".gradle" or "node_modules" or "target" or "vendor")) return;
        roots.TryAdd(Path.GetDirectoryName(path)!, boundary);
    }

    internal void Collect(Dictionary<string, ProjectManifest> found, Action<string, string> skip)
    {
        var owners = new Dictionary<string, string>(Paths);
        foreach (var (directory, boundary) in roots)
        {
            token.ThrowIfCancellationRequested();
            var gradle = Read(directory, boundary);
            if (gradle.Files.Count == 0) { skip(directory, "Gradle scripts unavailable."); continue; }
            var owner = gradle.Files[0];
            owners[directory] = owner;
            found[owner] = new(owner, [], null, null) { Gradle = gradle };
        }

        // Only relate literal includes to already scanned directories. Never open a declared path.
        var parents = new Dictionary<string, List<string>>(Paths);
        foreach (var (directory, owner) in owners)
        {
            foreach (var include in found[owner].Gradle!.Includes)
            {
                token.ThrowIfCancellationRequested();
                var path = Path.Combine(directory, include[1..].Replace(':', Path.DirectorySeparatorChar));
                if (!owners.TryGetValue(path, out var child)) continue;
                if (!parents.TryGetValue(child, out var list)) parents[child] = list = [];
                list.Add(owner);
            }
        }
        foreach (var (child, list) in parents)
        {
            var project = found[child];
            var g = project.Gradle!;
            if (list.Count != 1 || g.Files.Any(f => Path.GetFileName(f).StartsWith("settings.", StringComparison.OrdinalIgnoreCase)))
                continue;
            var root = found[list[0]].Gradle!;
            var conflict = g.WrapperVersion != null && root.WrapperVersion != null &&
                (g.WrapperVersion != root.WrapperVersion || g.Distribution != root.Distribution);
            var inherited = g with
            {
                IncludedBy = list[0],
                WrapperVersion = g.WrapperVersion ?? root.WrapperVersion,
                Distribution = g.Distribution ?? root.Distribution,
                UnknownWrapper = g.UnknownWrapper || root.UnknownWrapper || conflict,
                Issues = conflict ? [.. g.Issues, "Child and root wrapper declarations conflict."] : g.Issues,
                UnknownRuntime = g.UnknownRuntime || g.JavaHome == null && root.UnknownRuntime,
                JavaHome = g.UnknownRuntime ? null : g.JavaHome ?? root.JavaHome
            };
            found[child] = project with { Gradle = inherited };
        }
    }

    private static bool IsRegularFile(string path)
    {
        try { return (File.GetAttributes(path) & (MavenFiles.Blocked | FileAttributes.Directory)) == 0; }
        catch (Exception e) when (MavenFiles.Unreadable(e)) { return false; }
    }

    private GradleProject Read(string directory, string boundary)
    {
        var scripts = new GradleScripts(token);
        var files = new List<string>();
        var issues = scripts.Issues;
        foreach (var name in Names)
        {
            var path = Path.Combine(directory, name);
            if (excluded(path)) continue;
            var script = ReadFile(path, out var blocked);
            if (script != null || blocked && IsRegularFile(path)) files.Add(path);
            if (script != null) scripts.Parse(script, name.StartsWith("settings", StringComparison.Ordinal));
            else if (blocked && name.StartsWith("build", StringComparison.Ordinal)) scripts.UnknownCompiler = true;
        }

        string? version = null, kind = null, hint = null, home = null;
        var wrapper = ReadFile(Path.Combine(directory, "gradle", "wrapper", "gradle-wrapper.properties"), out var unknown);
        if (wrapper != null)
        {
            var urls = MavenFiles.Properties(wrapper, token)["distributionUrl"].ToArray();
            if (urls is [var url] && Wrapper.Match(url.Replace(@"https\:", "https:")) is { Success: true } match &&
                GradleVersion.Stable(match.Groups[1].Value) != null)
            {
                version = match.Groups[1].Value;
                kind = match.Groups[2].Value;
            }
            else { unknown = true; issues.Add("Custom, changing or conflicting wrapper URL unresolved (redacted)."); }
        }
        if (ReadFile(Path.Combine(directory, "gradle.properties"), out var unknownRuntime) is { } properties)
        {
            var values = MavenFiles.Properties(properties, token)["org.gradle.java.home"].ToArray();
            if (values is [var value] && !value.Contains('@') && !value.Contains('$') && !value.Contains('='))
                home = JavaMetadata.LocalPath(value.Replace(@"\\", @"\").Replace(@"\:", ":"));
            if (values.Length > 0 && home == null)
            {
                unknownRuntime = true;
                issues.Add("Unsupported org.gradle.java.home (redacted).");
            }
        }
        for (var current = directory; current != null; current = Path.GetDirectoryName(current))
        {
            token.ThrowIfCancellationRequested();
            var sdk = ReadFile(Path.Combine(current, ".sdkmanrc"), out var blocked);
            if (sdk != null)
            {
                var pins = MavenFiles.Properties(sdk, token)["gradle"].ToArray();
                if (pins is [var pin] && GradleVersion.Stable(pin) != null) hint = pin;
                else if (pins.Length != 0) issues.Add("Invalid or conflicting SDKMAN! hints.");
                break;
            }
            if (blocked || Paths.Equals(current, boundary)) break;
        }
        if (ReadFile(Path.Combine(directory, "gradle.lockfile"), out _) is { } locks) scripts.Locks(locks);
        return new(files, scripts.Includes.ToArray(), version, kind, unknown, hint, home,
            scripts.Compilers.ToArray(), scripts.UnknownCompiler, scripts.Dependencies, issues.ToArray()) { UnknownRuntime = unknownRuntime };

        string? ReadFile(string path, out bool blocked)
        {
            token.ThrowIfCancellationRequested();
            blocked = false;
            try
            {
                MavenFiles.CheckUnlinked(path, boundary, excluded);
                using var stream = File.OpenRead(path);
                if (stream.Length > 256 * 1024) throw new InvalidDataException();
                return MavenFiles.ReadText(stream, (int)stream.Length);
            }
            catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { return null; }
            catch (Exception e) when (MavenFiles.Unreadable(e))
            {
                blocked = true;
                issues.Add($"{Path.GetFileName(path)} excluded, linked, unreadable or oversized.");
                return null;
            }
        }
    }
}
