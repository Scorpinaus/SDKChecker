using System.Security.Cryptography;
using System.Text.RegularExpressions;
using SDKChecker.Core;
using SDKChecker.Infrastructure.Java;
using SDKChecker.Infrastructure.Maven;

namespace SDKChecker.Infrastructure.Composer;

internal sealed class ComposerDetector(Func<string, string?> env, IReadOnlyDictionary<string, string> digests)
    : IInstallationDetector
{
    internal static ComposerDetector Windows() => new(Environment.GetEnvironmentVariable, StableDigests.Versions);
    internal const int Limit = 8 * 1024 * 1024;

    private string? Identify(string file, CancellationToken token)
    {
        using var stream = File.OpenRead(file);
        if (stream.Length is 0 or > Limit) return null;
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[65536];
        var total = 0;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            var count = stream.Read(buffer);
            if (count == 0) break;
            if ((total += count) > Limit) return null;
            hash.AppendData(buffer, 0, count);
        }
        var version = digests.GetValueOrDefault(Convert.ToHexStringLower(hash.GetHashAndReset()));
        return PhpVersion.Stable(version) == null ? null : version;
    }

    internal InstallationObservation? Local(string file, string boundary, Func<string, bool> excluded,
        CancellationToken token, Action<string, string> skip)
    {
        try
        {
            token.ThrowIfCancellationRequested();
            if (excluded(file)) return null;
            MavenFiles.CheckUnlinked(file, boundary, excluded);
            if (File.GetAttributes(file).HasFlag(FileAttributes.Directory)) return null;
            return new(new("windows", ComposerProject.Id, file), Identify(file, token), file, "Project-local PHAR")
                { Composer = new(true, null, false, true), ComponentName = "Composer" };
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { return null; }
        catch (Exception e) when (MavenFiles.Unreadable(e)) { skip(file, "Composer archive unavailable"); return null; }
    }

    // Recognize only the literal adjacent-PHAR launcher. Never interpret arguments or follow script paths.
    private static bool Adjacent(string file)
    {
        try
        {
            using var stream = File.OpenRead(file);
            return Regex.IsMatch(MavenFiles.ReadText(stream, 4096).Trim(),
                """\A(?:@?echo[ \t]+off[ \t]*\r?\n)?[ \t]*@?php[ \t]+"%~dp0composer\.phar"[ \t]+%\*\z""",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        }
        catch (Exception e) when (MavenFiles.Unreadable(e)) { return false; }
    }

    public Task<IReadOnlyList<InstallationObservation>> DetectAsync(string environment, CancellationToken token) =>
        DetectAsync(environment, token, _ => { });

    public Task<IReadOnlyList<InstallationObservation>> DetectAsync(string environment, CancellationToken token, Action<string> warn)
    {
        token.ThrowIfCancellationRequested();
        var rows = new List<InstallationObservation>();
        var archives = new Dictionary<string, (InstallationId Id, string? Version)>(StringComparer.OrdinalIgnoreCase);
        var launchers = new Dictionary<string, InstallationId>(StringComparer.OrdinalIgnoreCase);
        var first = true;
        var index = 0;
        foreach (var entry in (env("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries).Take(512))
        {
            index++;
            if (JavaMetadata.LocalPath(entry) is { } dir) Probe(dir, index);
            else first = false;
        }
        foreach (var key in new[] { "ProgramData", "LOCALAPPDATA" })
            if (JavaMetadata.LocalPath(env(key)) is { } root) Probe(Path.Combine(root, "ComposerSetup", "bin"), null);
        return Task.FromResult<IReadOnlyList<InstallationObservation>>(rows);

        void Probe(string directory, int? order)
        {
            token.ThrowIfCancellationRequested();
            bool Vendor(string path)
            {
                if (!path.Split('\\').Any(s => s.Equals("vendor", StringComparison.OrdinalIgnoreCase))) return false;
                if (order != null) first = false;
                return true;
            }
            if (Vendor(directory)) return;
            try
            {
                var dir = JavaMetadata.ResolveLocal(directory);
                if (Vendor(dir)) return;
                var archive = Path.Combine(dir, "composer.phar");
                (InstallationId Id, string? Version)? phar = null;
                try
                {
                    MavenFiles.CheckUnlinked(archive, dir);
                    if (!File.GetAttributes(archive).HasFlag(FileAttributes.Directory))
                    {
                        if (!archives.TryGetValue(archive, out var data))
                            archives[archive] = data = (new(environment, ComposerProject.Id, archive), Identify(archive, token));
                        phar = data;
                        rows.Add(new(data.Id, data.Version, Path.Combine(directory, "composer.phar"),
                            order == null ? "ComposerSetup PHAR" : $"Adjacent PHAR · PATH folder #{order}")
                            { Composer = new(true, null, false, false), ComponentName = "Composer" });
                    }
                }
                catch (FileNotFoundException) { }
                catch (Exception e) when (MavenFiles.Unreadable(e)) { warn("Composer archive unavailable"); }
                foreach (var name in new[] { "composer.com", "composer.exe", "composer.bat", "composer.cmd", "composer.ps1" })
                {
                    var file = Path.Combine(dir, name);
                    try { if (File.GetAttributes(file).HasFlag(FileAttributes.Directory)) continue; }
                    catch (FileNotFoundException) { continue; }
                    var selected = order != null && first;
                    if (order != null) first = false;
                    var canonical = JavaMetadata.ResolveLocal(file);
                    if (Vendor(canonical)) continue;
                    var alias = phar != null && name is ("composer.bat" or "composer.cmd") &&
                        canonical.Equals(file, StringComparison.OrdinalIgnoreCase) && Adjacent(file);
                    if (!launchers.TryGetValue(canonical, out var id))
                        launchers[canonical] = id = new(environment, ComposerProject.Id, canonical);
                    if (alias) id = phar!.Value.Id;
                    rows.Add(new(id, alias ? phar!.Value.Version : null, Path.Combine(directory, name),
                        order == null ? "ComposerSetup launcher" : $"{(selected ? "First" : "Shadowed")} PATH #{order}")
                        { Composer = new(alias, order, selected, false), ComponentName = "Composer" });
                }
            }
            catch (Exception e) when (e is DirectoryNotFoundException or FileNotFoundException) { }
            catch (Exception e) when (MavenFiles.Unreadable(e))
            {
                if (order != null) first = false;
                warn("Composer location unavailable");
            }
        }
    }
}
