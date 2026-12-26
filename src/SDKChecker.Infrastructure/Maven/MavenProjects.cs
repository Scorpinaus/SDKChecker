using System.Text.RegularExpressions;
using System.Xml.Linq;
using SDKChecker.Core;
using SDKChecker.Infrastructure.Java;

namespace SDKChecker.Infrastructure.Maven;

internal sealed class MavenProjects(Func<string, bool> excluded, CancellationToken token)
{
    private static readonly StringComparer Paths = StringComparer.OrdinalIgnoreCase;
    private static readonly HashSet<string> Generated = new(Paths) { "target", "build", "out", ".gradle", ".m2", ".mvn" };
    private static readonly Regex SafeAtom = new(@"\A(?:[A-Za-z0-9_][A-Za-z0-9_.+ -]{0,127}|\$\{[A-Za-z0-9_.-]{1,120}\})\z",
        RegexOptions.NonBacktracking);
    private static readonly Regex SafeRule = new(@"\A[ A-Za-z0-9.,_()\[\]+\-]{1,128}\z", RegexOptions.NonBacktracking);
    private static readonly Regex DependencyVersion = new(@"\A(?:[ A-Za-z0-9.,_()\[\]+\-]|\$\{[A-Za-z0-9_.-]+\})+\z",
        RegexOptions.NonBacktracking);
    private static readonly Regex ModuleSegment = new(@"\A[ A-Za-z0-9_.-]{1,128}\z", RegexOptions.NonBacktracking);
    private readonly Dictionary<string, (string? Version, bool Uncertain)> pins = new(Paths);

    internal static bool IsMarker(string path) => Paths.Equals(Path.GetFileName(path), "pom.xml");

    internal static bool InScope(string file, string boundary) => MavenFiles.Local(file) &&
        !Generated.Contains(Path.GetFileName(boundary)) &&
        !Path.GetRelativePath(boundary, file).Split(Path.DirectorySeparatorChar).Any(Generated.Contains);

    internal ProjectManifest Read(string file, string boundary)
    {
        var folder = Path.GetDirectoryName(file)!;
        XElement root;
        try
        {
            root = MavenFiles.Xml(file, boundary, excluded, 1024 * 1024, token);
            if (root.Name.LocalName != "project" || root.Name.NamespaceName is not ("" or "http://maven.apache.org/POM/4.0.0"))
                throw new InvalidDataException();
        }
        catch (Exception error) when (MavenFiles.Unreadable(error))
        {
            return new(file, [], null, null, "Unsupported, blocked or unreadable Maven POM.")
                { Maven = new(null, null, [], true, true, [], [], [], [], [], []) };
        }

        var ns = root.Name.Namespace;
        var issues = new List<string>();
        var uncertainRules = root.Element(ns + "parent") != null || root.Element(ns + "profiles") != null ||
            root.Element(ns + "build")?.Element(ns + "pluginManagement") != null;
        if (uncertainRules) issues.Add("Parent, profiles or plugin management present. Effective Maven configuration is unknown.");
        var wrapper = Wrapper(folder);
        var sdkman = Sdkman(folder, boundary);
        if (wrapper.Uncertain) issues.Add("Unsupported, blocked or conflicting Maven wrapper properties.");
        if (sdkman.Uncertain) issues.Add("Unsupported, blocked or conflicting SDKMAN! Maven pin.");

        var modules = new List<string>();
        foreach (var module in root.Elements(ns + "modules").Elements(ns + "module"))
        {
            token.ThrowIfCancellationRequested();
            var value = module.Value.Trim();
            if (module.HasElements || value.Length > 260 || !value.Split('/', '\\').All(SafeModuleSegment))
            {
                if (!issues.Contains("A module path is unsupported.")) issues.Add("A module path is unsupported.");
                continue;
            }
            modules.Add(Path.Combine(folder, value, "pom.xml"));
        }

        var enforcer = new List<string>();
        var compiler = new List<string>();
        var jdk = new List<MavenJdkRequest>();
        compiler.AddRange(root.Elements(ns + "properties").Elements(ns + "maven.compiler.release")
            .Select(e => Atom(e) ?? "unresolved"));
        foreach (var plugin in root.Elements(ns + "build").Elements(ns + "plugins").Elements(ns + "plugin"))
        {
            token.ThrowIfCancellationRequested();
            if (plugin.Element(ns + "groupId") is { } group && Atom(group) != "org.apache.maven.plugins") continue;
            var configurations = plugin.Elements(ns + "configuration").Concat(
                plugin.Elements(ns + "executions").Elements(ns + "execution").Elements(ns + "configuration"));
            switch (Atom(plugin.Element(ns + "artifactId")))
            {
                case "maven-enforcer-plugin":
                    enforcer.AddRange(configurations.Elements(ns + "rules").Elements(ns + "requireMavenVersion")
                        .Select(r => Rule(r.Element(ns + "version"))));
                    break;
                case "maven-compiler-plugin":
                    compiler.AddRange(configurations.Elements(ns + "release").Select(e => Atom(e) ?? "unresolved"));
                    jdk.AddRange(configurations.Elements(ns + "jdkToolchain").Select(Request));
                    break;
                case "maven-toolchains-plugin":
                    jdk.AddRange(configurations.Elements(ns + "toolchains").Elements(ns + "jdk").Select(Request));
                    if (plugin.Elements(ns + "executions").Elements(ns + "execution").Elements(ns + "goals")
                        .Elements(ns + "goal").Any(e => Atom(e) == "select-jdk-toolchain")) jdk.Add(new(null, null, true));
                    break;
            }
        }
        var dependencies = root.Elements(ns + "dependencies").Elements(ns + "dependency").Select(e => Dependency(e, false))
            .Concat(root.Elements(ns + "dependencyManagement").Elements(ns + "dependencies").Elements(ns + "dependency")
                .Select(e => Dependency(e, true))).ToArray();
        return new(file, [], null, null)
        {
            Maven = new(wrapper.Version, sdkman.Version, enforcer.Distinct().ToArray(), uncertainRules,
                wrapper.Uncertain || sdkman.Uncertain, modules.Distinct(Paths).ToArray(), [], dependencies,
                compiler.Distinct().ToArray(), jdk.Distinct().ToArray(), issues.ToArray())
        };
    }

    internal void Relate(Dictionary<string, ProjectManifest> found)
    {
        var projects = found.Values.Where(p => p.Maven != null).ToArray();
        var scanned = projects.Where(p => p.ReadError == null).ToDictionary(p => p.ProjectPath, p => p.ProjectPath, Paths);
        var modules = projects.ToDictionary(p => p.ProjectPath,
            p => p.Maven!.Modules.Select(m => scanned.GetValueOrDefault(m)).OfType<string>().Distinct(Paths).ToArray(), Paths);
        var parents = modules.SelectMany(p => p.Value.Select(m => (Module: m, Aggregator: p.Key)))
            .ToLookup(p => p.Module, p => p.Aggregator, Paths);
        foreach (var project in projects)
        {
            token.ThrowIfCancellationRequested();
            var path = project.ProjectPath;
            var maven = project.Maven!;
            found[path] = project with
            {
                Maven = maven with
                {
                    Modules = modules[path], Aggregators = parents[path].ToArray(),
                    Issues = modules[path].Length == maven.Modules.Count ? maven.Issues : [.. maven.Issues, "Some literal modules have no scanned POM."]
                }
            };
        }
    }

    internal IReadOnlyList<MavenToolchain> ReadToolchains(string? path, Action<string> warn)
    {
        if (string.IsNullOrWhiteSpace(path)) return [];
        try
        {
            if (JavaMetadata.LocalPath(path) is not { } file || !Paths.Equals(Path.GetFileName(file), "toolchains.xml"))
                throw new InvalidDataException();
            var root = MavenFiles.Xml(file, Path.GetPathRoot(file)!, excluded, 128 * 1024, token);
            if (root.Name.LocalName != "toolchains" || root.Name.NamespaceName is not ("" or
                "http://maven.apache.org/TOOLCHAINS/1.0.0" or "http://maven.apache.org/TOOLCHAINS/1.1.0"))
                throw new InvalidDataException();
            var ns = root.Name.Namespace;
            var toolchains = new List<MavenToolchain>();
            foreach (var item in root.Elements(ns + "toolchain"))
            {
                token.ThrowIfCancellationRequested();
                if (Atom(item.Element(ns + "type")) != "jdk") continue;
                var provides = item.Element(ns + "provides");
                if (provides == null) continue;
                var request = Request(provides);
                var home = item.Elements(ns + "configuration").Elements(ns + "jdkHome").ToArray();
                if (request.Unsupported || home is not [{ HasElements: false } location] ||
                    JavaMetadata.LocalPath(location.Value) is not { } canonical) continue;
                toolchains.Add(new(canonical, request.Version, request.Vendor));
            }
            return toolchains;
        }
        catch (Exception error) when (MavenFiles.Unreadable(error))
        {
            warn("Approved Maven toolchains.xml is unsupported, excluded or unreadable.");
            return [];
        }
    }

    private static bool SafeModuleSegment(string part) => ModuleSegment.IsMatch(part) &&
        !part.EndsWith('.') && !part.StartsWith(' ') && !part.EndsWith(' ') && !Generated.Contains(part);

    private static string? Atom(XElement? element) => element is { HasElements: false } &&
        element.Value.Trim() is { Length: <= 128 } value && SafeAtom.IsMatch(value) ? value : null;

    private static string Rule(XElement? element) => element is { HasElements: false } &&
        element.Value.Trim() is { Length: <= 128 } value && SafeRule.IsMatch(value) ? value : "unresolved";

    private static MavenDependency Dependency(XElement dependency, bool managed)
    {
        var ns = dependency.Name.Namespace;
        var version = dependency.Element(ns + "version");
        return new(Atom(dependency.Element(ns + "groupId")), Atom(dependency.Element(ns + "artifactId")),
            version is { HasElements: false } && version.Value.Trim() is { Length: <= 128 } literal &&
                DependencyVersion.IsMatch(literal) ? literal : null, Atom(dependency.Element(ns + "scope")), managed);
    }

    private static MavenJdkRequest Request(XElement element)
    {
        var ns = element.Name.Namespace;
        var fields = element.Elements().ToArray();
        var version = Atom(element.Element(ns + "version"));
        var vendor = Atom(element.Element(ns + "vendor"));
        var unsupported = fields.Any(e => e.Name != ns + "version" && e.Name != ns + "vendor" || Atom(e) is not { } literal ||
            literal.StartsWith('$')) || fields.GroupBy(e => e.Name).Any(g => g.Count() > 1) ||
            version != null && JavaVersion.Parse(version) is not { Prerelease: null };
        return new(version, vendor, unsupported);
    }

    private (string? Version, bool Uncertain) Wrapper(string folder)
    {
        try
        {
            var file = Path.Combine(folder, ".mvn", "wrapper", "maven-wrapper.properties");
            var entries = MavenFiles.Properties(file, folder, excluded, token);
            if (entries["distributionUrl"].ToArray() is [var value] && value.Length <= 2048 &&
                Uri.TryCreate(value.Replace(@"\:", ":", StringComparison.Ordinal), UriKind.Absolute, out var url) &&
                url.Scheme == "https" && url.UserInfo == "" && url.Query == "" && url.Fragment == "")
            {
                var name = url.Segments.LastOrDefault() ?? "";
                const string prefix = "apache-maven-";
                var suffix = name.EndsWith("-bin.zip", StringComparison.Ordinal) ? "-bin.zip" : "-bin.tar.gz";
                if (name.StartsWith(prefix, StringComparison.Ordinal) && name.EndsWith(suffix, StringComparison.Ordinal) &&
                    name.Length > prefix.Length + suffix.Length && name[prefix.Length..^suffix.Length] is { } version &&
                    MavenVersion.IsDistribution(version)) return (version, false);
            }
            return (null, true);
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException) { return (null, false); }
        catch (Exception error) when (MavenFiles.Unreadable(error)) { return (null, true); }
    }

    private (string? Version, bool Uncertain) Sdkman(string folder, string boundary)
    {
        if (pins.TryGetValue(boundary + "|" + folder, out var cached)) return cached;
        var examined = new List<string>();
        (string? Version, bool Uncertain) result = default;
        for (string? directory = folder; directory != null; directory = Path.GetDirectoryName(directory))
        {
            token.ThrowIfCancellationRequested();
            if (pins.TryGetValue(boundary + "|" + directory, out result)) break;
            examined.Add(directory);
            try
            {
                var file = Path.Combine(directory, ".sdkmanrc");
                var entries = MavenFiles.Properties(file, directory, excluded, token);
                var versions = entries["maven"].ToArray();
                if (versions.Length > 0)
                {
                    result = versions is [var version] && MavenVersion.IsDistribution(version) ? (version, false) : (null, true);
                    break;
                }
                // SDKMAN! chooses the nearest environment file as a unit.
                break;
            }
            catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException) { }
            catch (Exception error) when (MavenFiles.Unreadable(error)) { result = (null, true); break; }
            if (Paths.Equals(directory, boundary)) break;
        }
        foreach (var directory in examined) pins[boundary + "|" + directory] = result;
        return result;
    }
}
