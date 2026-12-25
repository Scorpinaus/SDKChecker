using System.ComponentModel;
using System.Diagnostics;
using System.Reflection.PortableExecutable;
using System.Runtime.Versioning;
using SDKChecker.Core;
using SDKChecker.Infrastructure.DotNet;

namespace SDKChecker.Infrastructure.Node;

internal sealed record NodeBinary(string Path, string Version, string Architecture);

internal sealed class NodeDetector(Func<string, string?> variable, IEnumerable<string> standard,
    Func<string, NodeBinary?> inspect) : IInstallationDetector
{
    [SupportedOSPlatform("windows")]
    public static NodeDetector Windows() => new(Environment.GetEnvironmentVariable,
        new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86,
            Environment.SpecialFolder.LocalApplicationData }
            .Select(Environment.GetFolderPath).Where(p => p.Length != 0).Select(p => Path.Combine(p, "nodejs")), Inspect);

    [SupportedOSPlatform("windows")]
    internal static NodeBinary? Inspect(string path)
    {
        var final = WindowsHosts.CanonicalPath(path);
        var info = FileVersionInfo.GetVersionInfo(final);
        if (info.ProductName != "Node.js" || info.ProductVersion is not { Length: > 0 } version)
            return null;
        using var stream = File.OpenRead(final);
        using var pe = new PEReader(stream);
        var arch = pe.PEHeaders.CoffHeader.Machine switch
        {
            Machine.Amd64 => "x64", Machine.I386 => "x86", Machine.Arm64 => "arm64",
            Machine.ArmThumb2 => "arm", _ => "Unknown"
        };
        return new(final, version.TrimStart('v'), arch);
    }

    public Task<IReadOnlyList<InstallationObservation>> DetectAsync(string environmentId, CancellationToken token)
        => DetectAsync(environmentId, token, _ => { });

    public Task<IReadOnlyList<InstallationObservation>> DetectAsync(string environmentId,
        CancellationToken token, Action<string> warn)
    {
        token.ThrowIfCancellationRequested();
        var rows = new List<InstallationObservation>();
        var identities = new Dictionary<string, InstallationId>(StringComparer.OrdinalIgnoreCase);
        var homes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        static bool Recoverable(Exception e) => e is IOException or UnauthorizedAccessException or
            ArgumentException or NotSupportedException or Win32Exception or BadImageFormatException or System.Security.SecurityException;

        static string? Local(string? value)
        {
            var path = value?.Trim().Trim('"');
            return path is { Length: >= 3 } && char.IsAsciiLetter(path[0]) && path[1] == ':'
                && Path.IsPathFullyQualified(path) && !path.Contains('\0') ? path : null;
        }

        bool Probe(string? directory, string source, string name = "node.exe", bool required = false)
        {
            token.ThrowIfCancellationRequested();
            if (Local(directory) is not { } folder) return false;
            var path = Path.Combine(folder, name);
            try
            {
                if (!File.Exists(path))
                {
                    if (required) warn($"{source} · Missing or inaccessible {path}");
                    return false;
                }
                if (inspect(path) is not { } binary)
                {
                    warn($"Unrecognized Node.js metadata · {path}");
                    return true;
                }
                if (!identities.TryGetValue(binary.Path, out var id))
                    identities[binary.Path] = id = new(environmentId, "nodejs", binary.Path);
                rows.Add(new(id, binary.Version, path, source + " · PE product version")
                    { ComponentName = "Node.js", Architecture = binary.Architecture });
            }
            catch (Exception e) when (Recoverable(e)) { warn($"{path} · {e.Message}"); }
            return true;
        }

        var first = true;
        foreach (var entry in (variable("PATH") ?? "").Split(';'))
            if (Probe(entry, first ? "Active on process PATH (first node.exe)" : "PATH")) first = false;
        foreach (var path in standard) Probe(path, "Standard location");
        Probe(variable("NODE_HOME"), "NODE_HOME");
        if (Local(variable("NVM_SYMLINK")) is { } link)
        {
            try
            {
                var source = new DirectoryInfo(link).LinkTarget != null
                    ? "Selected by NVM_SYMLINK" : "NVM_SYMLINK path (selection unverified)";
                Probe(link, source, required: true);
            }
            catch (Exception e) when (Recoverable(e)) { warn($"{link} · {e.Message}"); }
        }

        void AddHome(string? home)
        {
            if (Local(home) is { } path) homes.Add(path);
        }
        foreach (var key in new[] { "NVM_HOME", "NVM_DIR" })
        {
            if (variable(key) is not { Length: > 0 } path) continue;
            if (Local(path) is not { } folder || !Directory.Exists(folder))
                warn($"{key} · Invalid, missing or inaccessible NVM directory.");
            else AddHome(folder);
        }
        foreach (var key in new[] { "APPDATA", "LOCALAPPDATA", "USERPROFILE" })
            if (Local(variable(key)) is { } parent) AddHome(Path.Combine(parent, key == "USERPROFILE" ? ".nvm" : "nvm"));

        foreach (var home in homes.ToArray())
        {
            token.ThrowIfCancellationRequested();
            var settings = Path.Combine(home, "settings.txt");
            if (!File.Exists(settings)) continue;
            try
            {
                var file = new FileInfo(settings);
                if (file.Length > 65536 || file.Attributes.HasFlag(FileAttributes.ReparsePoint))
                {
                    warn($"Unsupported NVM settings · {settings}");
                    continue;
                }
                foreach (var line in File.ReadLines(settings))
                {
                    token.ThrowIfCancellationRequested();
                    var parts = line.Split(':', 2);
                    var key = parts[0].Trim().ToLowerInvariant();
                    if (key is not ("root" or "path")) continue;
                    if (parts.Length != 2 || Local(Environment.ExpandEnvironmentVariables(parts[1])) is not { } path)
                        warn($"Invalid NVM {key} · {settings}");
                    else if (key == "root") AddHome(path);
                    else Probe(path, $"NVM configured path · {settings}");
                }
            }
            catch (Exception e) when (Recoverable(e)) { warn($"{settings} · {e.Message}"); }
        }
        foreach (var home in homes)
        foreach (var root in new[] { home, Path.Combine(home, "versions", "node") })
        {
            token.ThrowIfCancellationRequested();
            try
            {
                if (!Directory.Exists(root)) continue;
                foreach (var folder in Directory.EnumerateDirectories(root, "v*"))
                {
                    token.ThrowIfCancellationRequested();
                    if (!Version.TryParse(Path.GetFileName(folder).AsSpan(1), out var version) || version.Build < 0) continue;
                    var any = false;
                    foreach (var name in new[] { "node.exe", "node32.exe", "node64.exe" })
                        any |= Probe(folder, $"NVM · {root}", name);
                    if (!any) warn($"NVM · No Windows Node.js executable in {folder}");
                }
            }
            catch (Exception e) when (Recoverable(e)) { warn($"{root} · {e.Message}"); }
        }
        return Task.FromResult<IReadOnlyList<InstallationObservation>>(rows.Distinct().ToArray());
    }
}
