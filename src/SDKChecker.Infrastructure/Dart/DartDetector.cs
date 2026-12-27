using System.Diagnostics;
using System.Text.RegularExpressions;
using SDKChecker.Core;
using SDKChecker.Infrastructure.Java;
using SDKChecker.Infrastructure.Maven;

namespace SDKChecker.Infrastructure.Dart;

internal sealed class DartDetector(Func<string, string?> env,
    Func<string, (string? Architecture, string? Version)> inspect) : IInstallationDetector
{
    internal static DartDetector Windows() => new(Environment.GetEnvironmentVariable, Inspect);

    internal static (string? Architecture, string? Version) Inspect(string file)
    {
        if (!JavaMetadata.TryExecutableArchitecture(file, out var arch)) return default;
        var info = FileVersionInfo.GetVersionInfo(file);
        return (arch == "x86" ? "ia32" : arch,
            info.ProductName?.Contains("Dart", StringComparison.OrdinalIgnoreCase) == true ? info.ProductVersion : null);
    }

    public Task<IReadOnlyList<InstallationObservation>> DetectAsync(string environmentId, CancellationToken token) =>
        DetectAsync(environmentId, token, _ => { });

    public Task<IReadOnlyList<InstallationObservation>> DetectAsync(string environmentId, CancellationToken token, Action<string> warn)
    {
        token.ThrowIfCancellationRequested();
        var rows = new List<InstallationObservation>();
        var ids = new Dictionary<string, InstallationId>(StringComparer.OrdinalIgnoreCase);
        var first = true;
        var order = 0;
        foreach (var entry in (env("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            order++;
            token.ThrowIfCancellationRequested();
            if (JavaMetadata.LocalPath(entry) is not { } path) { first = false; continue; }
            try
            {
                var dir = JavaMetadata.ResolveLocal(path);
                foreach (var name in new[] { "dart.com", "dart.exe", "dart.bat", "dart.cmd", "dart.ps1" })
                {
                    var file = Path.Combine(dir, name);
                    try { if (File.GetAttributes(file).HasFlag(FileAttributes.Directory)) continue; }
                    catch (FileNotFoundException) { continue; }
                    var selected = first;
                    var source = $"{(first ? "First" : "Shadowed")} PATH #{order} · {name}";
                    first = false;
                    var target = JavaMetadata.ResolveLocal(file);
                    var bin = Path.GetDirectoryName(target)!;
                    var count = rows.Count;
                    if (Path.GetFileName(bin).Equals("bin", StringComparison.OrdinalIgnoreCase) &&
                        Path.GetFileName(target).Equals("dart.exe", StringComparison.OrdinalIgnoreCase))
                        Probe(Path.GetDirectoryName(bin)!, source, Path.Combine(path, name), selected);
                    else if (name == "dart.bat" && Path.GetFileName(bin).Equals("bin", StringComparison.OrdinalIgnoreCase))
                        Probe(Path.Combine(bin, "cache", "dart-sdk"), source + " · wrapper unverified", Path.Combine(path, name));
                    if (rows.Count == count) warn(source + " · unverified launcher");
                    break;
                }
            }
            catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { }
            catch (Exception e) when (MavenFiles.Unreadable(e)) { first = false; warn("Dart PATH unavailable."); }
        }
        foreach (var key in new[] { "DART_SDK", "DART_HOME", "FLUTTER_ROOT", "FLUTTER_HOME", "ChocolateyInstall", "ChocolateyToolsLocation" })
        {
            if (JavaMetadata.LocalPath(env(key)) is not { } home) continue;
            Probe(key switch
            {
                "ChocolateyInstall" => Path.Combine(home, "lib", "dart-sdk", "tools", "dart-sdk"),
                "ChocolateyToolsLocation" => Path.Combine(home, "dart-sdk"),
                "FLUTTER_ROOT" or "FLUTTER_HOME" => Path.Combine(home, "bin", "cache", "dart-sdk"),
                _ => home
            }, key);
        }
        if (JavaMetadata.LocalPath(env("SystemDrive") + @"\tools\dart-sdk") is { } tools) Probe(tools, "Chocolatey layout");
        if (JavaMetadata.LocalPath(env("FVM_CACHE_PATH")) is { } versions)
        {
            try
            {
                var directory = JavaMetadata.ResolveLocal(versions);
                foreach (var sdk in Directory.EnumerateDirectories(directory).Take(256))
                {
                    token.ThrowIfCancellationRequested();
                    if ((File.GetAttributes(sdk) & MavenFiles.Blocked) == 0)
                        Probe(Path.Combine(sdk, "bin", "cache", "dart-sdk"), "FVM_CACHE_PATH");
                }
            }
            catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { }
            catch (Exception e) when (MavenFiles.Unreadable(e)) { warn("Dart FVM cache unavailable."); }
        }
        return Task.FromResult<IReadOnlyList<InstallationObservation>>(rows.Distinct().ToArray());

        void Probe(string path, string source, string? alias = null, bool selected = false)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                var home = JavaMetadata.ResolveLocal(path);
                var exe = Path.Combine(home, "bin", "dart.exe");
                MavenFiles.CheckUnlinked(exe, home);
                var (arch, version) = inspect(exe);
                if (!DartProject.Architecture(arch)) throw new InvalidDataException();
                var file = Path.Combine(home, "version");
                try
                {
                    MavenFiles.CheckUnlinked(file, home);
                    version = JavaMetadata.Read(file).Trim();
                }
                catch (FileNotFoundException) { }
                if (version is not { Length: <= 96 } || DartProject.Stable(version.Split('-')[0]) == null ||
                    !Regex.IsMatch(version, @"\A[0-9.]+(?:-[0-9A-Za-z]+(?:\.[0-9A-Za-z]+)*)?\z")) throw new InvalidDataException();
                string? flutter = null;
                var fvm = false;
                if (home.EndsWith(@"\bin\cache\dart-sdk", StringComparison.OrdinalIgnoreCase))
                {
                    flutter = home[..^@"\bin\cache\dart-sdk".Length];
                    fvm = source == "FVM_CACHE_PATH" || Regex.IsMatch(flutter, @"(?i)\\(?:\.?fvm)\\(?:versions\\|flutter_sdk$)") ||
                        JavaMetadata.LocalPath(env("FVM_CACHE_PATH")) is { } cache &&
                        flutter.StartsWith(cache + "\\", StringComparison.OrdinalIgnoreCase);
                }
                if (!ids.TryGetValue(home, out var id)) ids[home] = id = new(environmentId, DartProject.Id, home);
                rows.Add(new(id, version, alias ?? path, source) {
                    Architecture = arch, ComponentName = "Dart",
                    Dart = new(flutter, fvm, alias == null ? null : order, selected)
                });
            }
            catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { }
            catch (Exception e) when (MavenFiles.Unreadable(e) || e is BadImageFormatException or System.ComponentModel.Win32Exception)
            { warn("Invalid or unavailable Dart SDK metadata."); }
        }
    }
}
