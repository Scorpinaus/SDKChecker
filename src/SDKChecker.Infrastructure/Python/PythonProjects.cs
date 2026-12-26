using System.Text.Json;
using SDKChecker.Core;

namespace SDKChecker.Infrastructure.Python;

internal static class PythonProjects
{
    private static readonly StringComparer Paths = StringComparer.OrdinalIgnoreCase;

    public static bool IsMarker(string path) =>
        Paths.Equals(Path.GetFileName(path), "pyproject.toml") || Paths.Equals(Path.GetFileName(path), "requirements.txt");

    public static List<InstallationObservation> Resolve(Dictionary<string, ProjectManifest> found,
        HashSet<string> pins, Func<string, bool> excluded, CancellationToken token)
    {
        var local = new List<InstallationObservation>();
        foreach (var group in found.Keys.Where(IsMarker).GroupBy(f => Path.GetDirectoryName(f)!, Paths).ToArray())
        {
            token.ThrowIfCancellationRequested();
            var marker = group.OrderByDescending(pins.Contains)
                .ThenByDescending(f => Paths.Equals(Path.GetFileName(f), "pyproject.toml")).First();
            foreach (var other in group.Where(f => !Paths.Equals(f, marker))) found.Remove(other);
            var candidates = new Dictionary<string, InstallationId>(Paths);
            var issues = new List<string>();
            foreach (var name in new[] { ".venv", "venv" })
            {
                var folder = Path.Combine(group.Key, name);
                var config = Path.Combine(folder, "pyvenv.cfg");
                var scripts = Path.Combine(folder, "Scripts");
                var file = Path.Combine(scripts, "python.exe");
                if (excluded(file) || excluded(config) || !Directory.Exists(folder)) continue;
                try
                {
                    foreach (var path in new[] { folder, config, scripts, file })
                    {
                        if (!File.Exists(path) && !Directory.Exists(path)) continue;
                        if ((File.GetAttributes(path) & (FileAttributes.ReparsePoint | FileAttributes.Offline)) != 0)
                            throw new IOException("Linked or offline environment entry.");
                    }
                    var row = PythonDetector.Inspect("windows", file, $"Project · {marker}", local: true);
                    local.Add(row);
                    candidates.Add(name, row.Id);
                }
                catch (Exception error) when (PythonDetector.Recoverable(error)) { issues.Add($"{file} · {error.Message}"); }
            }
            InstallationId? configured = null;
            try
            {
                if (DefaultPath(group.Key, excluded) is { } path)
                {
                    // Compare only to already inspected neighbors. Never open a settings-supplied path.
                    foreach (var (name, id) in candidates)
                    {
                        var relative = $"{name}/Scripts/python.exe";
                        if (Paths.Equals(path, "${workspaceFolder}/" + relative) ||
                            Paths.Equals(path, group.Key.Replace('\\', '/') + "/" + relative))
                            configured = id;
                    }
                    if (configured == null) issues.Add("VS Code default interpreter is outside the verified local choices.");
                }
            }
            catch (Exception error) when (PythonDetector.Recoverable(error) || error is JsonException)
            {
                issues.Add("Cannot verify .vscode/settings.json.");
            }
            found[marker] = found[marker] with { Python = new([.. candidates.Values], issues) { ConfiguredDefault = configured } };
        }

        return local;
    }

    private static string? DefaultPath(string root, Func<string, bool> excluded)
    {
        var directory = Path.Combine(root, ".vscode");
        var file = Path.Combine(directory, "settings.json");
        if (excluded(file) || !Directory.Exists(directory)) return null;
        const FileAttributes skip = FileAttributes.ReparsePoint | FileAttributes.Offline;
        if ((File.GetAttributes(directory) & skip) != 0 || !File.Exists(file) ||
            (File.GetAttributes(file) & skip) != 0) return null;
        using var stream = File.OpenRead(file);
        if (stream.Length > 256_000) throw new IOException();
        using var settings = JsonDocument.Parse(stream, new JsonDocumentOptions
        {
            AllowDuplicateProperties = false, AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip
        });
        if (settings.RootElement.ValueKind != JsonValueKind.Object) throw new JsonException();
        if (!settings.RootElement.TryGetProperty("python.defaultInterpreterPath", out var value)) return null;
        if (value.ValueKind != JsonValueKind.String) throw new JsonException();
        return value.GetString()!.Replace('\\', '/');
    }
}
