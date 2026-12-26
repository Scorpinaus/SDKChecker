using System.Text;
using System.Text.RegularExpressions;
using SDKChecker.Core;

namespace SDKChecker.Infrastructure.Java;

internal sealed class JavaProjects(CancellationToken token)
{
    private static readonly StringComparer Paths = StringComparer.OrdinalIgnoreCase;
    private static readonly string[] BuildMarkers = ["pom.xml", "settings.gradle", "settings.gradle.kts", "build.gradle", "build.gradle.kts"];
    private static readonly HashSet<string> Generated = new(Paths) { "target", "build", "out", ".gradle", ".m2" };
    private const string Identifier = @"[\p{L}\p{Nl}_$][\p{L}\p{Nl}\p{Nd}\p{Mn}\p{Mc}\p{Pc}$]*";
    private const string Qualified = Identifier + @"(?:\s*\.\s*" + Identifier + ")*";
    private static readonly Regex Module = new($@"\A\s*(?:open\s+)?module\s+(?<name>{Qualified})\s*\{{(?<body>[^{{}}]*)\}}\s*\z",
        RegexOptions.NonBacktracking);
    private static readonly Regex Requires = new($@"\Arequires\s+(?<mods>(?:(?:static|transitive)\s+)*)(?<name>{Qualified})\s*\z",
        RegexOptions.NonBacktracking);
    private static readonly Regex Comments = new(@"//[^\r\n]*|/\*[^*]*\*+(?:[^/*][^*]*\*+)*/", RegexOptions.NonBacktracking);
    private static readonly Regex PinAssignment = new(@"\Ajava\s*=", RegexOptions.NonBacktracking);
    private static readonly Regex SafeLiteral = new(@"\A[0-9][a-zA-Z0-9.+_-]{0,95}\z", RegexOptions.NonBacktracking);
    private readonly Dictionary<string, string> buildRoots = new(Paths);
    private readonly Dictionary<string, string> sources = new(Paths);
    private readonly Dictionary<string, Source> descriptors = new(Paths);
    private readonly Dictionary<string, (string Path, bool Blocked)> pinFiles = new(Paths);
    private readonly Dictionary<string, PinFile> readPins = new(Paths);
    private readonly Dictionary<string, bool> localRoots = new(Paths);
    private readonly Dictionary<string, string> boundaries = new(Paths);

    private sealed record Source(string Path, string Boundary);
    private sealed record PinFile(JavaPin[] Pins, string? Issue);

    internal static bool IsDescriptor(string path) => Paths.Equals(Path.GetFileName(path), "module-info.java");

    internal void Observe(FileSystemInfo file, string boundary, bool excluded)
    {
        var name = file.Name;
        var marker = Array.FindIndex(BuildMarkers, m => Paths.Equals(m, name));
        var sdkman = Paths.Equals(name, ".sdkmanrc");
        if (marker < 0 && !sdkman && !Paths.Equals(file.Extension, ".java")) return;
        if (!localRoots.TryGetValue(boundary, out var local))
            localRoots[boundary] = local = JavaMetadata.LocalPath(boundary) != null &&
                new DriveInfo(Path.GetPathRoot(boundary)!).DriveType != DriveType.Network;
        if (!local) return;
        var directory = Path.GetDirectoryName(file.FullName)!;
        if (Path.GetRelativePath(boundary, directory).Split(Path.DirectorySeparatorChar).Any(Generated.Contains) ||
            Generated.Contains(Path.GetFileName(boundary))) return;
        var linked = (file.Attributes & (FileAttributes.ReparsePoint | FileAttributes.Offline)) != 0;
        if (sdkman)
        {
            pinFiles[directory] = (file.FullName, excluded || linked);
            return;
        }
        if (excluded || linked) return;
        if (marker >= 0)
        {
            if (!buildRoots.TryGetValue(directory, out var old) ||
                marker < Array.FindIndex(BuildMarkers, m => Paths.Equals(m, Path.GetFileName(old))))
                buildRoots[directory] = file.FullName;
        }
        else
        {
            boundaries[directory] = boundary;
            if (IsDescriptor(name)) descriptors[file.FullName] = new(file.FullName, boundary);
            else if (!sources.TryGetValue(directory, out var other) || Paths.Compare(file.FullName, other) < 0)
                sources[directory] = file.FullName;
        }
    }

    internal void Pin(string file, Func<string, bool> excluded)
    {
        if (descriptors.ContainsKey(file)) return;
        var directory = Path.GetDirectoryName(file)!;
        var info = new FileInfo(file);
        if (JavaMetadata.LocalPath(file) == null || new DriveInfo(Path.GetPathRoot(directory)!).DriveType == DriveType.Network)
            throw new IOException("Java pins require a local file.");
        if ((info.Attributes & (FileAttributes.ReparsePoint | FileAttributes.Offline | FileAttributes.Directory)) != 0)
            throw new IOException("Linked or offline Java descriptor.");
        // An explicit pin outside the selected roots authorizes the descriptor itself, plus its adjacent pin.
        var adjacent = Path.Combine(directory, ".sdkmanrc");
        pinFiles.TryAdd(directory, (adjacent, excluded(adjacent)));
        descriptors.TryAdd(file, new(file, directory));
    }

    internal IEnumerable<ProjectManifest> Collect(IReadOnlySet<string> pinned)
    {
        var groups = new Dictionary<string, (bool BuildContext, List<Source> Sources)>(Paths);
        foreach (var source in sources.Select(s => new Source(s.Value, boundaries[s.Key])).Concat(descriptors.Values))
        {
            token.ThrowIfCancellationRequested();
            var directory = Path.GetDirectoryName(source.Path)!;
            var parents = Parents(directory, source.Boundary).ToArray();
            var build = parents.Select(p => buildRoots.GetValueOrDefault(p)).FirstOrDefault(p => p != null);
            var convention = parents.FirstOrDefault(p => p.EndsWith(@"\src\main\java", StringComparison.OrdinalIgnoreCase));
            var owner = build ?? convention ?? directory;
            if (pinned.Contains(source.Path) && build == null && convention == null) owner = source.Path;
            if (!groups.TryGetValue(owner, out var group)) groups[owner] = group = (build != null || convention != null, []);
            group.Sources.Add(source);
        }

        foreach (var (owner, group) in groups.OrderBy(g => g.Key, Paths))
        {
            var modules = new List<JavaModule>();
            var pins = new HashSet<JavaPin>();
            var issues = new HashSet<string>();
            var uncertain = false;
            var missing = false;
            foreach (var source in group.Sources)
            {
                token.ThrowIfCancellationRequested();
                var directory = Path.GetDirectoryName(source.Path)!;
                var pin = Parents(directory, source.Boundary).Select(PinsAt).OfType<PinFile>().FirstOrDefault();
                if (pin == null || pin.Pins.Length == 0) missing = true;
                if (pin != null)
                {
                    pins.UnionWith(pin.Pins);
                    if (pin.Issue != null) { uncertain = true; issues.Add(pin.Issue); }
                }
                if (IsDescriptor(source.Path))
                {
                    try { modules.Add(ReadModule(source.Path)); }
                    catch (Exception error) when (Unreadable(error))
                    { issues.Add($"Unsupported or unreadable Java module descriptor · {source.Path}"); }
                }
            }
            if (missing && pins.Count > 0) issues.Add("Java pin covers only part of the scanned sources.");
            yield return new(owner, [], null, null)
            {
                Java = new(group.BuildContext, group.Sources.Select(s => s.Path).ToArray(), modules,
                    pins.OrderBy(p => p.Source, Paths).ThenBy(p => p.Literal, StringComparer.Ordinal).ToArray(), issues.ToArray(),
                    uncertain || (missing && pins.Count > 0))
            };
        }
    }

    private static IEnumerable<string> Parents(string directory, string boundary)
    {
        for (string? current = directory; current != null; current = Path.GetDirectoryName(current))
        {
            yield return current;
            if (Paths.Equals(current, boundary)) yield break;
        }
    }

    private PinFile? PinsAt(string directory)
    {
        if (!pinFiles.TryGetValue(directory, out var file)) return null;
        if (!readPins.TryGetValue(directory, out var pins))
        {
            pins = file.Blocked ? new([], $"Excluded, linked or offline .sdkmanrc · {file.Path}") : ReadPins(file.Path);
            readPins.Add(directory, pins);
        }
        return pins;
    }

    private PinFile ReadPins(string file)
    {
        var pins = new List<JavaPin>();
        string? issue = null;
        try
        {
            using var lines = new StringReader(ReadFile(file));
            while (lines.ReadLine() is { } line)
            {
                token.ThrowIfCancellationRequested();
                var text = line.Trim();
                if (!PinAssignment.IsMatch(text)) continue;
                var literal = text[(text.IndexOf('=') + 1)..].Trim();
                if (!SafeLiteral.IsMatch(literal) || JavaPin.Decode(literal) == null)
                    issue = $"Unsupported Java pin · {file}";
                else pins.Add(new(literal, file));
            }
            if (pins.Select(p => p.Literal).Distinct().Skip(1).Any()) issue = $"Conflicting Java pins · {file}";
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException) { }
        catch (Exception error) when (Unreadable(error)) { issue = $"Unreadable or oversized .sdkmanrc · {file}"; }
        return new(pins.Distinct().ToArray(), issue);
    }

    private static JavaModule ReadModule(string file)
    {
        var text = ReadFile(file);
        if (text.Contains(@"\u", StringComparison.Ordinal)) throw new InvalidDataException();
        text = Comments.Replace(text, " ");
        var match = Module.Match(text);
        if (!match.Success || text.Contains("/*", StringComparison.Ordinal)) throw new InvalidDataException();
        static string Name(Group group) => string.Concat(group.Value.Where(c => !char.IsWhiteSpace(c)));
        var requires = new List<JavaModuleRequirement>();
        var directives = match.Groups["body"].Value.Split(';', StringSplitOptions.TrimEntries);
        if (directives[^1].Length != 0) throw new InvalidDataException();
        foreach (var directive in directives[..^1])
        {
            if (!Regex.IsMatch(directive, @"\Arequires(?:\s|\z)")) continue;
            var edge = Requires.Match(directive);
            if (!edge.Success) throw new InvalidDataException();
            var mods = edge.Groups["mods"].Value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (mods.Distinct().Count() != mods.Length) throw new InvalidDataException();
            requires.Add(new(Name(edge.Groups["name"]), mods.Contains("static"), mods.Contains("transitive")));
        }
        return new(Name(match.Groups["name"]), file, requires.Distinct().ToArray());
    }

    private static string ReadFile(string path)
    {
        if ((File.GetAttributes(path) & (FileAttributes.ReparsePoint | FileAttributes.Offline)) != 0) throw new IOException();
        return JavaMetadata.Read(path);
    }

    private static bool Unreadable(Exception error) => error is IOException or InvalidDataException or UnauthorizedAccessException or
        DecoderFallbackException or System.Security.SecurityException;
}
