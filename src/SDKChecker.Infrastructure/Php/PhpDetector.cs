using System.Diagnostics;
using System.Reflection.PortableExecutable;
using System.Text;
using System.Text.RegularExpressions;
using SDKChecker.Core;
using SDKChecker.Infrastructure.Java;
using SDKChecker.Infrastructure.Maven;

namespace SDKChecker.Infrastructure.Php;

internal sealed record PhpBinary(string? Version, string? Architecture, string? Safety, string? Compiler);

internal sealed class PhpDetector(Func<string, string?> env, Func<string, PhpBinary?> inspect,
    string? standard = null) : IPhpInventory
{
    internal static PhpDetector Windows() => new(Environment.GetEnvironmentVariable, Inspect, @"C:\php");

    private static bool Failed(Exception e) => MavenFiles.Unreadable(e) || e is BadImageFormatException or System.ComponentModel.Win32Exception;

    internal static PhpBinary? Inspect(string file)
    {
        if (new FileInfo(file).Length > 32 * 1024 * 1024 ||
            !JavaMetadata.TryExecutableArchitecture(file, out var arch)) return null;
        var info = FileVersionInfo.GetVersionInfo(file);
        if (!string.Equals(info.ProductName?.Trim(), "PHP", StringComparison.OrdinalIgnoreCase) ||
            info.OriginalFilename is { Length: > 0 } original && !original.Equals("php.exe", StringComparison.OrdinalIgnoreCase)) return null;
        var version = info.ProductVersion?.Trim();
        if (!Regex.IsMatch(version ?? "", @"\A[0-9]{1,5}(\.[0-9]{1,5}){2}(?:(?:RC|beta|alpha|-dev)[0-9]*)?\z", RegexOptions.IgnoreCase))
            version = null;
        PhpBinary unknown = new(version, arch, null, null);
        if (PhpVersion.Stable(version) is not { } v || arch == null) return unknown;
        // Look for the extension build ID in the matching core library as data only.
        var home = Path.GetDirectoryName(file)!;
        try
        {
            var safety = ImportedCore(file, v.Major);
            if (safety == null) return unknown;
            unknown = unknown with { Safety = safety };
            var core = Path.Combine(home, safety == "TS" ? $"php{v.Major}ts.dll" : $"php{v.Major}.dll");
            MavenFiles.CheckUnlinked(core, home);
            using var stream = File.OpenRead(core);
            if (stream.Length > 32 * 1024 * 1024 || FileVersionInfo.GetVersionInfo(core).ProductVersion?.Trim() != version) return unknown;
            using var pe = new PEReader(stream, PEStreamOptions.LeaveOpen);
            if (!pe.PEHeaders.CoffHeader.Characteristics.HasFlag(Characteristics.Dll) ||
                (pe.PEHeaders.CoffHeader.Machine, arch) is not ((Machine.Amd64, "x64") or (Machine.I386, "x86"))) return unknown;
            stream.Position = 0;
            var bytes = new byte[stream.Length];
            stream.ReadExactly(bytes);
            return BuildId(Encoding.ASCII.GetString(bytes), safety) is { } compiler
                ? new(version, arch, safety, compiler) : unknown;
        }
        catch (Exception e) when (Failed(e)) { return unknown; }
    }

    // IMAGE_IMPORT_DESCRIPTOR.Name is an RVA, never a path to open.
    internal static string? ImportedCore(string file, int major)
    {
        using var stream = File.OpenRead(file);
        using var pe = new PEReader(stream);
        var table = pe.PEHeaders.PEHeader!.ImportTableDirectory;
        if (table.RelativeVirtualAddress <= 0 || table.Size is < 20 or > 65536) return null;
        var reader = pe.GetSectionData(table.RelativeVirtualAddress).GetReader();
        string? found = null;
        for (var offset = 0; offset + 20 <= table.Size && reader.RemainingBytes >= 20; offset += 20)
        {
            reader.Offset = offset + 12;
            var address = reader.ReadInt32();
            reader.Offset = offset + 20;
            if (address == 0) return found;
            if (address < 0) return null;
            var name = pe.GetSectionData(address).GetReader();
            var text = name.ReadUTF8(Math.Min(32, name.RemainingBytes));
            if (!text.StartsWith($"php{major}.dll\0", StringComparison.OrdinalIgnoreCase) &&
                !text.StartsWith($"php{major}ts.dll\0", StringComparison.OrdinalIgnoreCase)) continue;
            if (found != null) return null;
            found = text.StartsWith($"php{major}ts", StringComparison.OrdinalIgnoreCase) ? "TS" : "NTS";
        }
        return null;
    }

    internal static string? BuildId(string data, string safety)
    {
        var ids = Regex.Matches(data, @"API[0-9]{8,10},(N?TS),(VS1[67])\x00")
            .Select(m => (m.Groups[1].Value, m.Groups[2].Value)).Distinct().Take(2).ToArray();
        return ids is [var id] && id.Item1 == safety ? id.Item2 : null;
    }

    // Only compare a site link's literal target to an independently discovered owner.
    // A matching basename or a secured site on its own proves nothing.
    public string? Isolation(string projectPath, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (JavaMetadata.LocalPath(env("USERPROFILE")) is not { } profile) return null;
        var owner = Path.GetDirectoryName(projectPath)!;
        var site = Path.GetFileName(owner);
        if (!Regex.IsMatch(site, @"\A[a-zA-Z0-9_-][a-zA-Z0-9_.-]{0,127}\z")) return null;
        var linked = false;
        try
        {
            var valet = Path.Combine(profile, ".config", "herd", "config", "valet");
            var sites = Path.Combine(valet, "Sites");
            MavenFiles.CheckUnlinked(sites, Path.GetPathRoot(profile)!);
            var target = new DirectoryInfo(Path.Combine(sites, site)).LinkTarget;
            if (!StringComparer.OrdinalIgnoreCase.Equals(JavaMetadata.LocalPath(target), owner)) return null;
            linked = true;
            var nginx = Path.Combine(valet, "Nginx", site + ".test");
            MavenFiles.CheckUnlinked(nginx, valet);
            using var stream = File.OpenRead(nginx);
            var line = MavenFiles.ReadText(stream, 128 * 1024).Split('\n', 2)[0].Trim();
            if (!line.StartsWith("# ISOLATED_PHP_VERSION=", StringComparison.Ordinal)) return null;
            var match = Regex.Match(line, @"^# ISOLATED_PHP_VERSION=([0-9]{1,2}\.[0-9]{1,2})$");
            return match.Success ? match.Groups[1].Value : "unknown";
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { return null; }
        catch (Exception e) when (Failed(e)) { return linked ? "unknown" : null; }
    }

    public Task<IReadOnlyList<InstallationObservation>> DetectAsync(string environment, CancellationToken token) =>
        DetectAsync(environment, token, _ => { }, "");

    public Task<IReadOnlyList<InstallationObservation>> DetectAsync(string environment, CancellationToken token,
        Action<string> warn) => DetectAsync(environment, token, warn, "");

    public Task<IReadOnlyList<InstallationObservation>> DetectAsync(string environment, CancellationToken token,
        Action<string> warn, string zipRoots)
    {
        token.ThrowIfCancellationRequested();
        var rows = new List<InstallationObservation>();
        var homes = new Dictionary<string, InstallationId>(StringComparer.OrdinalIgnoreCase);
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
                foreach (var name in new[] { "php.com", "php.exe", "php.bat", "php.cmd", "php.ps1" })
                {
                    try { if (File.GetAttributes(Path.Combine(dir, name)).HasFlag(FileAttributes.Directory)) continue; }
                    catch (FileNotFoundException) { continue; }
                    var selected = first;
                    first = false;
                    if (name != "php.exe" || !Probe(path, $"{(selected ? "First" : "Shadowed")} PATH #{order}", false, order, selected))
                        warn($"PHP PATH #{order} · unverified launcher");
                    break;
                }
            }
            catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { }
            catch (Exception e) when (Failed(e)) { first = false; warn("PHP PATH unavailable"); }
        }
        if (standard != null) Probe(standard, "Standard PHP root");
        foreach (var root in zipRoots.Split(';', StringSplitOptions.RemoveEmptyEntries)) Probe(root, "Configured ZIP");
        if (JavaMetadata.LocalPath(env("USERPROFILE")) is { } profile)
        {
            try
            {
                var bin = JavaMetadata.ResolveLocal(Path.Combine(profile, ".config", "herd", "bin"));
                foreach (var dir in Directory.EnumerateDirectories(bin, "php*").Take(256))
                    if (Regex.IsMatch(Path.GetFileName(dir), @"(?i)^php[0-9]{2,3}$")) Probe(dir, "Laravel Herd", true);
            }
            catch (Exception e) when (e is DirectoryNotFoundException or FileNotFoundException) { }
            catch (Exception e) when (Failed(e)) { warn("Herd inventory unavailable"); }
        }
        return Task.FromResult<IReadOnlyList<InstallationObservation>>(rows);

        bool Probe(string root, string source, bool herd = false, int? index = null, bool selected = false)
        {
            token.ThrowIfCancellationRequested();
            if (JavaMetadata.LocalPath(root) is not { } path) return false;
            try
            {
                var file = JavaMetadata.ResolveLocal(Path.Combine(path, "php.exe"));
                if (!Path.GetFileName(file).Equals("php.exe", StringComparison.OrdinalIgnoreCase) ||
                    inspect(file) is not { } binary) return false;
                var home = Path.GetDirectoryName(file)!;
                if (!homes.TryGetValue(home, out var id)) homes[home] = id = new(environment, PhpVersion.Id, home);
                var hints = new List<string>();
                var directives = new HashSet<string>();
                var dlls = new HashSet<string>();
                foreach (var key in new[] { "PHPRC", "PHP_INI_SCAN_DIR" })
                    if (!string.IsNullOrWhiteSpace(env(key))) hints.Add(key + " set");
                foreach (var name in new[] { "php.ini", "php-cli.ini" })
                {
                    try
                    {
                        var ini = Path.Combine(home, name);
                        MavenFiles.CheckUnlinked(ini, home);
                        using var stream = File.OpenRead(ini);
                        ReadIni(MavenFiles.ReadText(stream, 256 * 1024), directives, token);
                        hints.Add(name);
                    }
                    catch (FileNotFoundException) { }
                    catch (Exception e) when (Failed(e)) { hints.Add(name + " unavailable"); }
                }
                try
                {
                    var ext = Path.Combine(home, "ext");
                    MavenFiles.CheckUnlinked(ext, home);
                    foreach (var dll in Directory.EnumerateFiles(ext, "php_*.dll").Take(512))
                    {
                        token.ThrowIfCancellationRequested();
                        var name = Path.GetFileName(dll).ToLowerInvariant();
                        if (Regex.IsMatch(name, @"\Aphp_[a-z0-9_]{1,64}\.dll\z") &&
                            (File.GetAttributes(dll) & MavenFiles.Blocked) == 0) dlls.Add(name);
                    }
                }
                catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { }
                catch (Exception e) when (Failed(e)) { hints.Add("extension directory unavailable"); }
                rows.Add(new(id, binary.Version, path, source)
                {
                    ComponentName = "PHP CLI", Architecture = binary.Architecture,
                    Php = new(binary.Safety, binary.Compiler, herd, index, selected, [.. hints], [.. directives], [.. dlls])
                });
                return true;
            }
            catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { }
            catch (Exception e) when (Failed(e)) { warn("PHP metadata unavailable"); }
            return false;
        }
    }

    private static void ReadIni(string text, HashSet<string> directives, CancellationToken token)
    {
        // Stop at an unterminated quoted value. Later lines may be part of that value.
        foreach (var line in text.Split('\n'))
        {
            token.ThrowIfCancellationRequested();
            var trimmed = line.AsSpan().TrimStart();
            if (trimmed.IsEmpty || trimmed[0] is ';' or '#') continue;
            var assignment = trimmed.IndexOf('=');
            if (assignment < 0) continue;
            var value = trimmed[(assignment + 1)..].TrimStart();
            if (!value.IsEmpty && value[0] is '"' or '\'' && !value[1..].Contains(value[0])) break;
            var match = Regex.Match(line, """^\s*((?:zend_)?extension)\s*=\s*(['"]?)([a-zA-Z][a-zA-Z0-9_]{0,63}(?:\.dll)?)\2\s*(?:;.*)?$""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            if (match.Success) directives.Add($"{match.Groups[1].Value}={match.Groups[3].Value}".ToLowerInvariant());
        }
    }
}
