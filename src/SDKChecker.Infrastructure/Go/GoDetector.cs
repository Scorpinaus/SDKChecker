using System.Runtime.Versioning;
using SDKChecker.Core;
using SDKChecker.Infrastructure.Java;
using SDKChecker.Infrastructure.Maven;

namespace SDKChecker.Infrastructure.Go;

internal sealed class GoDetector(Func<string, string?> env, string? programFiles, string? profile,
    string? appData, Func<string, string?> architecture) : IInstallationDetector, IGoSettings
{
    [SupportedOSPlatform("windows")]
    internal static GoDetector Windows() => new(Environment.GetEnvironmentVariable,
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        path => JavaMetadata.TryExecutableArchitecture(path, out var arch) ? arch switch
        {
            "x64" => "amd64", "x86" => "386", "arm64" => "arm64", _ => null
        } : null);

    public Task<IReadOnlyList<InstallationObservation>> DetectAsync(string environmentId, CancellationToken token) =>
        DetectAsync(environmentId, token, _ => { });

    public Task<IReadOnlyList<InstallationObservation>> DetectAsync(string environmentId, CancellationToken token, Action<string> warn)
    {
        token.ThrowIfCancellationRequested();
        var rows = new List<InstallationObservation>();
        var ids = new Dictionary<string, InstallationId>(StringComparer.OrdinalIgnoreCase);
        if (JavaMetadata.LocalPath(programFiles) is { } programs)
            Probe(Path.Combine(programs, "Go"), "Program Files");
        if (JavaMetadata.LocalPath(env("GOROOT")) is { } hint) Probe(hint, "GOROOT hint");
        var first = true;
        foreach (var entry in (env("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            token.ThrowIfCancellationRequested();
            if (JavaMetadata.LocalPath(entry) is not { } path) { first = false; continue; }
            try
            {
                var directory = JavaMetadata.ResolveLocal(path);
                var exe = Path.Combine(directory, "go.exe");
                try
                {
                    if (!File.GetAttributes(exe).HasFlag(FileAttributes.Directory))
                    {
                        var source = first ? GoVersion.FirstPath : "Later PATH go.exe";
                        first = false;
                        var target = JavaMetadata.ResolveLocal(exe);
                        var bin = Path.GetDirectoryName(target)!;
                        if (Path.GetFileName(bin).Equals("bin", StringComparison.OrdinalIgnoreCase) &&
                            Path.GetFileName(target).Equals("go.exe", StringComparison.OrdinalIgnoreCase))
                            Probe(Path.GetDirectoryName(bin)!, source, Path.Combine(path, "go.exe"));
                        else warn("Go PATH launcher has no verified home.");
                    }
                }
                catch (FileNotFoundException) { }
                if (JavaMetadata.LocalPath(profile) is not { } user) continue;
                foreach (var launcher in new DirectoryInfo(directory).EnumerateFiles("go1.*.exe"))
                {
                    token.ThrowIfCancellationRequested();
                    var name = Path.GetFileNameWithoutExtension(launcher.Name);
                    if ((launcher.Attributes & MavenFiles.Blocked) == 0 && GoVersion.Named(name) is { } version)
                        Probe(Path.Combine(user, "sdk", name), GoVersion.Launcher, launcher.FullName, version);
                }
            }
            catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { }
            catch (Exception e) when (MavenFiles.Unreadable(e)) { first = false; warn("Go PATH entry unavailable."); }
        }
        return Task.FromResult<IReadOnlyList<InstallationObservation>>(rows.Distinct().ToArray());

        void Probe(string home, string source, string? observed = null, string? expected = null)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                var canonical = JavaMetadata.ResolveLocal(home);
                var metadata = Path.Combine(canonical, "VERSION");
                var exe = Path.Combine(canonical, "bin", "go.exe");
                MavenFiles.CheckUnlinked(metadata, canonical);
                MavenFiles.CheckUnlinked(exe, canonical);
                var version = GoVersion.Named(new StringReader(JavaMetadata.Read(metadata)).ReadLine());
                if (version == null || expected != null && version != expected ||
                    File.GetAttributes(exe).HasFlag(FileAttributes.Directory) || architecture(exe) is not { } arch) return;
                if (!ids.TryGetValue(canonical, out var id)) ids[canonical] = id = new(environmentId, GoVersion.Id, canonical);
                rows.Add(new(id, version, observed ?? home, source) { ComponentName = "Go", Architecture = arch });
            }
            catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { }
            catch (Exception e) when (MavenFiles.Unreadable(e) || e is BadImageFormatException)
            { warn("Go executable or VERSION metadata unavailable."); }
        }
    }

    public GoPolicy ReadPolicy(InstallationObservation? first, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var file = env("GOENV");
        var user = file == "off" ? [] : Read(string.IsNullOrEmpty(file)
            ? JavaMetadata.LocalPath(appData) is { } data ? Path.Combine(data, "go", "env") : null
            : JavaMetadata.LocalPath(file));
        var bundled = first == null ? [] : Read(Path.Combine(first.Id.CanonicalLocation, "go.env"));
        (string Value, string Source) Setting(string key, string fallback)
        {
            if (env(key) is { Length: > 0 } value) return (value, "process");
            if (user.TryGetValue(key, out var saved)) return (saved, "GOENV");
            return bundled.TryGetValue(key, out var packaged) ? (packaged, "go.env") : (fallback, "default");
        }
        var (tool, source) = Setting("GOTOOLCHAIN", "local");
        var (work, workSource) = Setting("GOWORK", "auto");
        var parts = tool.Split('+');
        if (tool is not ("auto" or "path") &&
            (parts.Length > 2 || parts.Length == 2 && parts[1] is not ("auto" or "path") ||
             parts[0] != "local" && GoVersion.Named(parts[0]) == null)) tool = "unknown";
        return new(tool, source, work is "off" or "auto" ? work : JavaMetadata.LocalPath(work) ?? "unknown", workSource);

        Dictionary<string, string> Read(string? path)
        {
            var values = new Dictionary<string, string>();
            try
            {
                if (path == null) throw new IOException();
                MavenFiles.CheckUnlinked(path, Path.GetPathRoot(path)!);
                foreach (var line in JavaMetadata.Read(path).Split('\n'))
                {
                    token.ThrowIfCancellationRequested();
                    if (line.TrimEnd().Split('=', 2) is [var key, { Length: > 0 } value] && key is "GOTOOLCHAIN" or "GOWORK")
                        values[key] = value;
                }
            }
            catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { }
            catch (Exception e) when (MavenFiles.Unreadable(e)) { values["GOTOOLCHAIN"] = values["GOWORK"] = "unknown"; }
            return values;
        }
    }
}
