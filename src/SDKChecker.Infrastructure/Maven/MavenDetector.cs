using System.IO.Compression;
using System.Runtime.Versioning;
using System.Text.RegularExpressions;
using SDKChecker.Core;
using SDKChecker.Infrastructure.Java;

namespace SDKChecker.Infrastructure.Maven;

internal sealed class MavenDetector(Func<string, string?> environment, string? userHome) : IInstallationDetector
{
    private static readonly StringComparer Paths = StringComparer.OrdinalIgnoreCase;
    private static readonly Regex CacheKey = new(@"\A[a-zA-Z0-9]{1,64}\z", RegexOptions.NonBacktracking);

    [SupportedOSPlatform("windows")]
    internal static MavenDetector Windows() => new(Environment.GetEnvironmentVariable,
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));

    public Task<IReadOnlyList<InstallationObservation>> DetectAsync(string environmentId, CancellationToken token) =>
        DetectAsync(environmentId, token, _ => { });

    public Task<IReadOnlyList<InstallationObservation>> DetectAsync(string environmentId, CancellationToken token, Action<string> warn)
    {
        token.ThrowIfCancellationRequested();
        var rows = new List<InstallationObservation>();
        var homes = new Dictionary<string, (InstallationId Id, string? Version)>(Paths);
        foreach (var variable in new[] { "MAVEN_HOME", "M2_HOME" })
        {
            token.ThrowIfCancellationRequested();
            if (JavaMetadata.LocalPath(environment(variable)) is { } home)
                Probe(home, home, $"Configured {variable}");
        }

        var first = true;
        foreach (var entry in (environment("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            token.ThrowIfCancellationRequested();
            if (JavaMetadata.LocalPath(entry) is not { } bin)
            {
                first = false;
                continue;
            }
            var launcher = Path.Combine(bin, "mvn.cmd");
            try
            {
                if (new DriveInfo(Path.GetPathRoot(bin)!).DriveType == DriveType.Network)
                {
                    first = false;
                    continue;
                }
                var localBin = JavaMetadata.ResolveLocal(bin);
                if (File.GetAttributes(Path.Combine(localBin, "mvn.cmd")).HasFlag(FileAttributes.Directory)) continue;
            }
            catch (Exception error) when (Missing(error)) { continue; }
            catch (Exception error) when (MavenFiles.Unreadable(error))
            {
                if (first) warn("First PATH Maven command is unresolved.");
                first = false;
                continue;
            }
            var identified = false;
            try
            {
                var actual = JavaMetadata.ResolveLocal(launcher);
                var directory = Path.GetDirectoryName(actual)!;
                if (Paths.Equals(Path.GetFileName(actual), "mvn.cmd") && Paths.Equals(Path.GetFileName(directory), "bin"))
                    identified = Probe(Path.GetDirectoryName(directory)!, launcher, first ? MavenVersion.FirstPath : "Later PATH mvn.cmd");
            }
            catch (Exception error) when (MavenFiles.Unreadable(error)) { }
            if (first && !identified) warn("First PATH Maven command does not identify a verified distribution.");
            first = false;
        }

        if (JavaMetadata.LocalPath(userHome) is { } profile)
        {
            var cache = Path.Combine(profile, ".m2", "wrapper", "dists");
            try
            {
                // Do not follow aliases from the default cache into unrelated locations.
                MavenFiles.CheckUnlinked(cache, Path.GetPathRoot(cache)!);
                foreach (var distribution in Directories(cache, token))
                {
                    const string prefix = "apache-maven-";
                    if (!distribution.Name.StartsWith(prefix, StringComparison.Ordinal)) continue;
                    var version = distribution.Name[prefix.Length..];
                    if (version.EndsWith("-bin", StringComparison.Ordinal)) version = version[..^4];
                    if (!MavenVersion.IsDistribution(version)) continue;
                    foreach (var key in Directories(distribution.FullName, token).Where(d => CacheKey.IsMatch(d.Name)))
                    {
                        Probe(key.FullName, key.FullName, MavenVersion.WrapperCache, version);
                        foreach (var extracted in Directories(key.FullName, token).Where(d => Paths.Equals(d.Name, prefix + version)))
                            Probe(extracted.FullName, extracted.FullName, MavenVersion.WrapperCache, version);
                    }
                }
            }
            catch (Exception error) when (MavenFiles.Unreadable(error))
            {
                if (!Missing(error)) warn("Default Maven wrapper cache is unavailable or linked.");
            }
        }
        return Task.FromResult<IReadOnlyList<InstallationObservation>>(rows.Distinct().ToArray());

        bool Probe(string home, string observed, string role, string? expected = null)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                var canonical = expected == null ? JavaMetadata.ResolveLocal(home) : home;
                if (!homes.TryGetValue(canonical, out var item))
                    homes[canonical] = item = (new(environmentId, MavenVersion.TechnologyId, canonical), ReadVersion(canonical, token));
                if (item.Version == null || expected != null && item.Version != expected) return false;
                rows.Add(new(item.Id, item.Version, observed, role) { ComponentName = "Apache Maven" });
                return true;
            }
            catch (Exception error) when (MavenFiles.Unreadable(error))
            {
                if (expected == null && !Missing(error)) warn($"Maven distribution metadata unavailable · {home}");
                return false;
            }
        }
    }

    private static bool Missing(Exception error) => error is DirectoryNotFoundException or FileNotFoundException;

    private static IEnumerable<DirectoryInfo> Directories(string path, CancellationToken token)
    {
        foreach (var directory in new DirectoryInfo(path).EnumerateDirectories())
        {
            token.ThrowIfCancellationRequested();
            if ((directory.Attributes & MavenFiles.Blocked) == 0) yield return directory;
        }
    }

    private static string? ReadVersion(string home, CancellationToken token)
    {
        var launcher = Path.Combine(home, "bin", "mvn.cmd");
        var lib = Path.Combine(home, "lib");
        MavenFiles.CheckUnlinked(launcher, home);
        MavenFiles.CheckUnlinked(lib, home);
        if ((File.GetAttributes(launcher) & FileAttributes.Directory) != 0) return null;
        string? version = null;
        foreach (var jar in new DirectoryInfo(lib).EnumerateFiles("maven-core-*.jar"))
        {
            token.ThrowIfCancellationRequested();
            if (!jar.Name.StartsWith("maven-core-", StringComparison.Ordinal) || !jar.Name.EndsWith(".jar", StringComparison.Ordinal)) continue;
            var literal = jar.Name["maven-core-".Length..^4];
            if (version != null || !MavenVersion.IsDistribution(literal) || (jar.Attributes & MavenFiles.Blocked) != 0) return null;
            using var file = jar.OpenRead();
            if (file.Length > 16 * 1024 * 1024) return null;
            using var zip = new ZipArchive(file, ZipArchiveMode.Read);
            var entry = zip.GetEntry("META-INF/maven/org.apache.maven/maven-core/pom.properties");
            if (entry == null || entry.Length > 8192) return null;
            using var stream = entry.Open();
            var properties = MavenFiles.Properties(MavenFiles.ReadText(stream, 8192), token);
            if (!MavenFiles.IsOnly(properties, "groupId", "org.apache.maven") ||
                !MavenFiles.IsOnly(properties, "artifactId", "maven-core") || !MavenFiles.IsOnly(properties, "version", literal)) return null;
            version = literal;
        }
        return version;
    }
}
