using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using SDKChecker.Core;

namespace SDKChecker.Infrastructure;

internal sealed partial class DependencyReader(ProjectManifest project, Func<string, bool> excluded, CancellationToken token)
{
    private readonly string folder = Path.GetDirectoryName(project.ProjectPath)!;
    private readonly string ecosystem = project.Node != null ? "npm" : project.Python != null ? "Python" : "NuGet";
    private readonly Dictionary<string, Package> packages = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> notes = [];
    private readonly HashSet<string> frameworks = [.. project.TargetFrameworks];

    private sealed class Package(string name)
    {
        public string Name => name;
        public HashSet<string> Declared { get; } = [];
        public HashSet<string> Locked { get; } = [];
        public HashSet<string> Restored { get; } = [];
        public HashSet<string> Observed { get; } = [];
        public HashSet<string> Sources { get; } = [];
        public bool Private;
        public bool Required;
        public bool Missing;

        public Dependency Result(string ecosystem)
        {
            static string? Join(HashSet<string> values) => values.Count == 0 ? null : string.Join(" | ", values.Order());
            var selections = Locked.Concat(Restored).Concat(Observed).Distinct().ToArray();
            var multiTarget = ecosystem == "NuGet" && (Locked.Count > 1 || Restored.Count > 1 || Declared.Count > 1);
            var conflict = !multiTarget && (selections.Length > 1 ||
                Declared.Any(d => selections.Any(v => DependencyRules.Conflicts(ecosystem, d, v))));
            var status = conflict ? DependencyStatus.Conflicting : Observed.Count > 0 ? DependencyStatus.Observed :
                Missing && Required ? DependencyStatus.Missing : DependencyStatus.Unverified;
            return new(Name, Join(Declared), Join(Locked), Join(Observed), status,
                DependencyRules.IsFramework(ecosystem, Name), string.Join(", ", Sources.Order())) { Private = Private };
        }
    }

    private Package Get(string name, string source)
    {
        token.ThrowIfCancellationRequested();
        if (name.Length is 0 or > 214 || !Regex.IsMatch(name, @"\A(?:@[a-zA-Z0-9_-][\w.-]*/)?[a-zA-Z0-9_-][\w.-]*\z")
            || name.Split('/').Any(s => s.EndsWith('.') || Regex.IsMatch(s, @"(?i)^(con|prn|aux|nul|com\d|lpt\d)(\.|$)")))
            throw new InvalidDataException();
        if (ecosystem == "Python") name = Regex.Replace(name, "[-_.]+", "-").ToLowerInvariant();
        if (!packages.TryGetValue(name, out var package))
        {
            if (packages.Count >= 4096) throw new InvalidDataException();
            packages.Add(name, package = new(name));
        }
        package.Sources.Add(source);
        return package;
    }

    private static string VersionText(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 128 || !Regex.IsMatch(value, @"\A[0-9][\w.+!-]*\z"))
            throw new InvalidDataException();
        return value;
    }

    public DependencyReport Read(bool sharedDotNetFolder)
    {
        token.ThrowIfCancellationRequested();
        if (project.Node != null) NodePackages();
        else if (project.Python != null) PythonPackages();
        else NuGetPackages(sharedDotNetFolder);
        return new(frameworks.Order().ToArray(), packages.Values.OrderBy(p => p.Name)
            .Select(p =>
            {
                token.ThrowIfCancellationRequested();
                return p.Result(ecosystem);
            }).ToArray(), notes.ToArray());
    }

    // Only relative, local evidence. Never follow paths supplied by lockfiles or restore data.
    private string? Local(string relative)
    {
        var path = folder;
        try
        {
            foreach (var part in relative.Split('/'))
            {
                token.ThrowIfCancellationRequested();
                if (part is "" or "." or ".." || part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                    throw new InvalidDataException();
                path = Path.Combine(path, part);
                if (excluded(path)) throw new IOException();
                if ((File.GetAttributes(path) & (FileAttributes.ReparsePoint | FileAttributes.Offline)) != 0)
                    throw new IOException();
            }
            return path;
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { return null; }
    }

    private bool Inspect(string source, Action action)
    {
        try { action(); return true; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException
            or JsonException or XmlException or InvalidOperationException or KeyNotFoundException or System.Security.SecurityException)
        {
            notes.Add($"{source} · Incomplete, invalid, excluded or inaccessible metadata.");
            return false;
        }
    }

    private void FileData(string relative, Action<string> parse) => Inspect(relative, () =>
    {
        if (Local(relative) is not { } path) return;
        using var stream = File.OpenRead(path);
        if (stream.Length > 8_000_000) throw new InvalidDataException();
        using var reader = new StreamReader(stream);
        parse(reader.ReadToEnd());
    });

    private void Json(string relative, Action<JsonElement> parse) => FileData(relative, text =>
    {
        using var doc = JsonDocument.Parse(text, new JsonDocumentOptions { AllowDuplicateProperties = false });
        parse(doc.RootElement);
    });
}
