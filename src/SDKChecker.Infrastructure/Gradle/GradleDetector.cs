using System.Runtime.Versioning;
using System.Text.RegularExpressions;
using SDKChecker.Core;
using SDKChecker.Infrastructure.Java;
using SDKChecker.Infrastructure.Maven;

namespace SDKChecker.Infrastructure.Gradle;

internal sealed class GradleDetector(Func<string, string?> environment, string? profile) : IInstallationDetector
{
    [SupportedOSPlatform("windows")]
    internal static GradleDetector Windows() => new(Environment.GetEnvironmentVariable,
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));

    public Task<IReadOnlyList<InstallationObservation>> DetectAsync(string environmentId, CancellationToken token) =>
        DetectAsync(environmentId, token, _ => { });

    public Task<IReadOnlyList<InstallationObservation>> DetectAsync(string environmentId, CancellationToken token, Action<string> warn)
    {
        token.ThrowIfCancellationRequested();
        var rows = new List<InstallationObservation>();
        var versions = new Dictionary<string, (InstallationId Id, string? Version)>(StringComparer.OrdinalIgnoreCase);
        if (JavaMetadata.LocalPath(environment("GRADLE_HOME")) is { } configured)
            Probe(configured, configured, "Configured GRADLE_HOME");

        var first = true;
        foreach (var entry in (environment("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            token.ThrowIfCancellationRequested();
            if (JavaMetadata.LocalPath(entry) is not { } path) { first = false; continue; }
            try
            {
                var launcher = Path.Combine(JavaMetadata.ResolveLocal(path), "gradle.bat");
                if (File.GetAttributes(launcher).HasFlag(FileAttributes.Directory)) continue;
                var role = first ? GradleVersion.FirstPath : "Later PATH gradle.bat";
                first = false;
                var target = JavaMetadata.ResolveLocal(launcher);
                var bin = Path.GetDirectoryName(target)!;
                if (!StringComparer.OrdinalIgnoreCase.Equals(Path.GetFileName(bin), "bin") ||
                    !StringComparer.OrdinalIgnoreCase.Equals(Path.GetFileName(target), "gradle.bat") ||
                    !Probe(Path.GetDirectoryName(bin)!, Path.Combine(path, "gradle.bat"), role))
                    warn("PATH gradle.bat does not identify a verified Gradle distribution.");
            }
            catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { }
            catch (Exception e) when (MavenFiles.Unreadable(e)) { first = false; warn("Gradle PATH entry unavailable."); }
        }

        var userHome = environment("GRADLE_USER_HOME");
        var local = string.IsNullOrWhiteSpace(userHome) && JavaMetadata.LocalPath(profile) is { } home
            ? Path.Combine(home, ".gradle") : JavaMetadata.LocalPath(userHome);
        if (local != null)
        {
            var cache = Path.Combine(local, "wrapper", "dists");
            try
            {
                MavenFiles.CheckUnlinked(cache, Path.GetPathRoot(cache)!);
                foreach (var folder in Directories(cache, token))
                {
                    var parts = folder.Name.Split('-');
                    if (parts is not ["gradle", var version, "all" or "bin"] || GradleVersion.Stable(version) == null) continue;
                    foreach (var key in Directories(folder.FullName, token))
                    {
                        if (!Regex.IsMatch(key.Name, @"\A[a-zA-Z0-9]{1,64}\z")) continue;
                        var extracted = Path.Combine(key.FullName, "gradle-" + version);
                        Probe(extracted, extracted, GradleVersion.Cache + parts[2], version);
                    }
                }
            }
            catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { }
            catch (Exception e) when (MavenFiles.Unreadable(e)) { warn("Gradle wrapper cache unavailable or linked."); }
        }
        return Task.FromResult<IReadOnlyList<InstallationObservation>>(rows.Distinct().ToArray());

        bool Probe(string path, string observed, string source, string? expected = null)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                if (expected != null) MavenFiles.CheckUnlinked(path, Path.GetDirectoryName(path)!);
                var canonical = JavaMetadata.ResolveLocal(path);
                if (!versions.TryGetValue(canonical, out var item))
                    versions[canonical] = item = (new(environmentId, GradleVersion.Id, canonical), ReadVersion(canonical, token));
                if (item.Version == null || expected != null && expected != item.Version) return false;
                rows.Add(new(item.Id, item.Version, observed, source) { ComponentName = "Gradle" });
                return true;
            }
            catch (Exception e) when (MavenFiles.Unreadable(e)) { return false; }
        }
    }

    private static IEnumerable<DirectoryInfo> Directories(string path, CancellationToken token)
    {
        foreach (var folder in new DirectoryInfo(path).EnumerateDirectories())
        {
            token.ThrowIfCancellationRequested();
            if ((folder.Attributes & MavenFiles.Blocked) == 0) yield return folder;
        }
    }

    private static string? ReadVersion(string home, CancellationToken token)
    {
        var launcher = Path.Combine(home, "bin", "gradle.bat");
        var lib = Path.Combine(home, "lib");
        MavenFiles.CheckUnlinked(launcher, home);
        MavenFiles.CheckUnlinked(lib, home);
        if (File.GetAttributes(launcher).HasFlag(FileAttributes.Directory)) return null;
        string? version = null;
        const string prefix = "gradle-launcher-";
        foreach (var jar in new DirectoryInfo(lib).EnumerateFiles(prefix + "*.jar"))
        {
            token.ThrowIfCancellationRequested();
            if (version != null || (jar.Attributes & MavenFiles.Blocked) != 0 ||
                !jar.Name.StartsWith(prefix, StringComparison.Ordinal) || !jar.Name.EndsWith(".jar", StringComparison.Ordinal)) return null;
            version = jar.Name[prefix.Length..^4];
            if (!GradleVersion.Distribution(version)) return null;
        }
        return version;
    }
}
