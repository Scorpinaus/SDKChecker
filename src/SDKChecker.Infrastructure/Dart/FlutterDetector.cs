using System.Text.Json;
using System.Text.RegularExpressions;
using SDKChecker.Core;
using SDKChecker.Infrastructure.Java;
using SDKChecker.Infrastructure.Maven;

namespace SDKChecker.Infrastructure.Dart;

internal sealed class FlutterDetector(Func<string, string?> env,
    Func<string, (string? Architecture, string? Version)> inspect) : IInstallationDetector
{
    public Task<IReadOnlyList<InstallationObservation>> DetectAsync(string environmentId, CancellationToken token) =>
        DetectAsync(environmentId, token, _ => { });

    public async Task<IReadOnlyList<InstallationObservation>> DetectAsync(string environmentId, CancellationToken token, Action<string> warn)
    {
        token.ThrowIfCancellationRequested();
        var rows = new List<InstallationObservation>();
        var homes = new Dictionary<string, InstallationObservation>(StringComparer.OrdinalIgnoreCase);
        var first = true;
        var order = 0;
        foreach (var entry in (env("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            token.ThrowIfCancellationRequested();
            order++;
            if (JavaMetadata.LocalPath(entry) is not { } path) { first = false; continue; }
            try
            {
                var dir = JavaMetadata.ResolveLocal(path);
                foreach (var name in new[] { "flutter.com", "flutter.exe", "flutter.bat", "flutter.cmd", "flutter.ps1" })
                {
                    try { if (File.GetAttributes(Path.Combine(dir, name)).HasFlag(FileAttributes.Directory)) continue; }
                    catch (FileNotFoundException) { continue; }
                    var selected = first;
                    first = false;
                    var source = $"{(selected ? "First" : "Shadowed")} PATH #{order} · {name}";
                    var count = rows.Count;
                    if (name == "flutter.bat" && Path.GetFileName(dir).Equals("bin", StringComparison.OrdinalIgnoreCase))
                        await Probe(Path.GetDirectoryName(dir)!, source, Path.Combine(path, name), selected);
                    if (rows.Count == count) warn(source + " · unverified launcher");
                    break;
                }
            }
            catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { }
            catch (Exception e) when (MavenFiles.Unreadable(e)) { first = false; warn("Flutter PATH unavailable."); }
        }
        foreach (var key in new[] { "FLUTTER_ROOT", "FLUTTER_HOME" })
            if (JavaMetadata.LocalPath(env(key)) is { } root) await Probe(root, key);

        var cache = JavaMetadata.LocalPath(env("FVM_CACHE_PATH")) ??
            (JavaMetadata.LocalPath(env("USERPROFILE")) is { } user ? Path.Combine(user, "fvm", "versions") : null);
        if (cache != null)
        {
            try
            {
                foreach (var sdk in Directory.EnumerateDirectories(JavaMetadata.ResolveLocal(cache)).Take(256))
                {
                    token.ThrowIfCancellationRequested();
                    if ((File.GetAttributes(sdk) & MavenFiles.Blocked) == 0) await Probe(sdk, "FVM");
                }
            }
            catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { }
            catch (Exception e) when (MavenFiles.Unreadable(e)) { warn("Flutter FVM cache unavailable."); }
        }
        return rows;

        async Task Probe(string path, string source, string? alias = null, bool selected = false)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                var home = JavaMetadata.ResolveLocal(path);
                if (!homes.TryGetValue(home, out var row))
                {
                    var tools = Path.Combine(home, "packages", "flutter_tools");
                    MavenFiles.CheckUnlinked(tools, home);
                    var bat = Path.Combine(home, "bin", "flutter.bat");
                    MavenFiles.CheckUnlinked(bat, home);
                    if (!Directory.Exists(tools) || !File.Exists(bat)) return;
                    var dart = Path.Combine(home, "bin", "cache", "dart-sdk");
                    InstallationObservation? bundle = null;
                    try
                    {
                        MavenFiles.CheckUnlinked(dart, home);
                        var detector = new DartDetector(k => k == "DART_HOME" ? dart : null, inspect);
                        bundle = (await detector.DetectAsync(environmentId, token, warn)).SingleOrDefault();
                        if (bundle != null) rows.Add(bundle with { Source = "Flutter bundle" });
                    }
                    catch (Exception e) when (MavenFiles.Unreadable(e)) { warn("Flutter bundle unavailable."); }
                    var metadata = Read(home, bundle, warn);
                    homes[home] = row = new(new(environmentId, FlutterProject.Id, home), metadata.Framework, home, source)
                        { ComponentName = "Flutter", Architecture = bundle?.Architecture, Flutter = metadata };
                }
                rows.Add(row with { Source = source, ObservedLocation = alias ?? path,
                    Flutter = row.Flutter! with { Fvm = source == "FVM", FirstOnPath = selected, PathOrder = alias == null ? null : order } });
            }
            catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { }
            catch (Exception e) when (MavenFiles.Unreadable(e)) { warn("Flutter root unavailable."); }
        }
    }

    private static FlutterInstallation Read(string home, InstallationObservation? bundle, Action<string> warn)
    {
        try
        {
            var file = Path.Combine(home, "bin", "cache", "flutter.version.json");
            MavenFiles.CheckUnlinked(file, home);
            using var doc = JsonDocument.Parse(JavaMetadata.Read(file), new() { MaxDepth = 12 });
            var root = doc.RootElement;
            if (root.EnumerateObject().GroupBy(p => p.Name).Any(g => g.Count() > 1)) throw new InvalidDataException();
            string? Field(string key) => root.TryGetProperty(key, out var p) && p.GetString() is { Length: <= 96 } s &&
                Regex.IsMatch(s, @"\A[a-zA-Z0-9.+_-]+\z") ? s : null;
            var version = Field("frameworkVersion");
            var dart = Field("dartSdkVersion");
            var official = !root.TryGetProperty("repositoryUrl", out var url) ||
                url.GetString() is "https://github.com/flutter/flutter.git" or "https://github.com/flutter/flutter";
            var consistent = official && (!root.TryGetProperty("flutterVersion", out _) || Field("flutterVersion") == version)
                && dart != null && dart == bundle?.Version;
            if (!consistent) warn("Flutter cache conflict or custom repository.");
            return new(version, Field("channel"), Field("frameworkRevision"), dart, bundle?.Id, consistent);
        }
        catch (Exception e) when (MavenFiles.Unreadable(e) || e is JsonException or InvalidOperationException)
        {
            warn("Flutter version cache unavailable or invalid.");
            return new(null, null, null, null, bundle?.Id, false);
        }
    }
}
