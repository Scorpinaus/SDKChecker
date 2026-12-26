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
            var candidates = new List<InstallationId>();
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
                    candidates.Add(row.Id);
                }
                catch (Exception error) when (PythonDetector.Recoverable(error)) { issues.Add($"{file} · {error.Message}"); }
            }
            found[marker] = found[marker] with { Python = new(candidates, issues) };
        }

        return local;
    }
}
