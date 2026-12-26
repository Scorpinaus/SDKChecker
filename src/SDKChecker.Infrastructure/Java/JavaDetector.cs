using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using Microsoft.Win32.SafeHandles;
using SDKChecker.Core;
using SDKChecker.Infrastructure.DotNet;

namespace SDKChecker.Infrastructure.Java;

public sealed class JavaDetector : IInstallationDetector
{
    private static readonly StringComparer Paths = StringComparer.OrdinalIgnoreCase;
    private readonly Func<string, string?> variable;
    private readonly IEnumerable<string> programFiles;
    private readonly Func<string, string> resolve;
    private readonly Func<string, JavaBinary?> inspect;
    private readonly Func<string, (uint Volume, ulong File)?> identity;

    [SupportedOSPlatform("windows")]
    public static JavaDetector Windows() => new(Environment.GetEnvironmentVariable,
        new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 }
            .Select(Environment.GetFolderPath));

    [SupportedOSPlatform("windows")]
    public JavaDetector(Func<string, string?> variable, IEnumerable<string> programFiles)
        : this(variable, programFiles, path => WindowsHosts.CanonicalPath(JavaMetadata.ResolveLocal(path)),
            JavaMetadata.Inspect, FileIdentity) { }

    internal JavaDetector(Func<string, string?> variable, IEnumerable<string> programFiles, Func<string, string> resolve,
        Func<string, JavaBinary?> inspect, Func<string, (uint Volume, ulong File)?> identity)
        => (this.variable, this.programFiles, this.resolve, this.inspect, this.identity) =
            (variable, programFiles, resolve, inspect, identity);

    public Task<IReadOnlyList<InstallationObservation>> DetectAsync(string environmentId, CancellationToken token)
        => DetectAsync(environmentId, token, _ => { });

    public Task<IReadOnlyList<InstallationObservation>> DetectAsync(string environmentId, CancellationToken token, Action<string> warn)
    {
        token.ThrowIfCancellationRequested();
        var homes = new Dictionary<string, InstallationObservation?>(Paths);
        var launchers = new Dictionary<string, InstallationObservation>(Paths);
        var rows = new List<InstallationObservation>();
        var path = (variable("PATH") ?? "").Split(';').Select(JavaMetadata.LocalPath).OfType<string>().Distinct(Paths).ToArray();

        void ProbeHome(string folder, string source)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                var home = resolve(folder);
                if (JavaMetadata.LocalPath(home) == null) throw new IOException();
                if (!homes.TryGetValue(home, out var row))
                    homes.Add(home, row = ReadHome(home, environmentId, launchers, warn));
                if (row != null) rows.Add(row with { ObservedLocation = folder, Source = source + " · " + row.Source });
                else if (source == "JAVA_HOME") warn("JAVA_HOME · No recognized Java installation.");
            }
            catch (Exception error) when (Recoverable(error))
            {
                if (source == "JAVA_HOME" || !Missing(error)) warn($"{source} · Java home metadata unavailable · {folder}");
            }
        }

        var configured = variable("JAVA_HOME");
        if (JavaMetadata.LocalPath(configured) is { } javaHome) ProbeHome(javaHome, "JAVA_HOME");
        else if (!string.IsNullOrWhiteSpace(configured)) warn("JAVA_HOME · Expected an absolute local directory.");

        foreach (var root in programFiles.Select(JavaMetadata.LocalPath).OfType<string>().Distinct(Paths))
        foreach (var vendor in new[] { "Java", "Eclipse Adoptium" })
        {
            token.ThrowIfCancellationRequested();
            var folder = Path.Combine(root, vendor);
            try
            {
                var canonical = resolve(folder);
                if (JavaMetadata.LocalPath(canonical) == null) continue;
                foreach (var child in Directory.EnumerateDirectories(canonical))
                {
                    ProbeHome(child, $"Program Files · {vendor}");
                    if (!Paths.Equals(Path.GetFileName(child), "latest")) continue;
                    var latest = resolve(child);
                    if (JavaMetadata.LocalPath(latest) != null)
                        foreach (var alias in Directory.EnumerateDirectories(latest, "jdk-*")) ProbeHome(alias, "Oracle latest alias");
                }
            }
            catch (Exception error) when (Recoverable(error))
            {
                if (!Missing(error)) warn($"Java vendor directory unavailable · {folder}");
            }
        }

        foreach (var entry in path.Where(p => !IsOracleAlias(p)))
        {
            token.ThrowIfCancellationRequested();
            if (Paths.Equals(Path.GetFileName(entry), "bin") && Path.GetDirectoryName(entry) is { } parent)
                ProbeHome(parent, "PATH home");
            else
            {
                try
                {
                    var resolved = resolve(entry);
                    if (JavaMetadata.LocalPath(resolved) != null && Paths.Equals(Path.GetFileName(resolved), "bin") &&
                        Path.GetDirectoryName(resolved) is { } aliasHome) ProbeHome(aliasHome, "PATH alias home");
                }
                catch (Exception error) when (Recoverable(error)) { /* The PATH role pass reports unresolved launchers. */ }
            }
        }

        foreach (var (name, role) in new[] { ("java.exe", "runtime"), ("javac.exe", "compiler") })
        {
            var first = true;
            foreach (var directory in path)
            {
                token.ThrowIfCancellationRequested();
                var file = Path.Combine(directory, name);
                var source = first ? $"First process PATH {role} ({name})" : $"Process PATH ({name})";
                try
                {
                    var canonical = resolve(file);
                    var row = launchers.GetValueOrDefault(canonical);
                    if (row == null && JavaMetadata.LocalPath(canonical) != null && IsOracleAlias(directory) && identity(canonical) is { } signature)
                    {
                        var targets = launchers.Where(p => Paths.Equals(Path.GetFileName(p.Key), name) &&
                                p.Value.Java?.Vendor == "Oracle" && identity(p.Key) == signature)
                            .Select(p => p.Value).DistinctBy(p => p.Id).Take(2).ToArray();
                        if (targets is [var target]) row = target;
                    }
                    if (row != null) rows.Add(row with { ObservedLocation = file, Source = source + " · " + row.Source });
                    else if (first) warn($"{source} unresolved · {file}");
                    first = false;
                }
                catch (Exception error) when (Recoverable(error))
                {
                    if (Missing(error)) continue;
                    if (first) warn($"{source} unresolved · {file}");
                    first = false;
                }
            }
        }
        token.ThrowIfCancellationRequested();
        return Task.FromResult<IReadOnlyList<InstallationObservation>>(rows.Distinct().ToArray());
    }

    private InstallationObservation? ReadHome(string home, string environment, Dictionary<string, InstallationObservation> launchers,
        Action<string> warn)
    {
        string? Binary(string name)
        {
            var expected = Path.Combine(home, "bin", name);
            try
            {
                var actual = resolve(expected);
                return Paths.Equals(expected, actual) ? actual : null;
            }
            catch (Exception error) when (Missing(error)) { return null; }
        }

        if (Binary("java.exe") is not { } javaFile || inspect(javaFile) is not { } java) return null;
        var compilerFile = Binary("javac.exe");
        JavaBinary? compiler = null;
        if (compilerFile != null)
        {
            try { compiler = inspect(compilerFile); }
            catch (Exception error) when (Recoverable(error)) { warn($"Invalid Java compiler PE · {home}"); }
        }
        var releasePath = Path.Combine(home, "release");
        Dictionary<string, string> release = [];
        try
        {
            if (!Paths.Equals(resolve(releasePath), releasePath)) throw new InvalidDataException();
            release = JavaMetadata.Release(JavaMetadata.Read(releasePath));
        }
        catch (Exception error) when (Recoverable(error))
        {
            if (!Missing(error)) warn($"Invalid or unreadable Java release metadata · {home}");
        }
        var versionText = release.GetValueOrDefault("JAVA_VERSION");
        var version = JavaVersion.Parse(versionText);
        if (version == null && !java.Identified) return null;
        if (release.GetValueOrDefault("OS_NAME") is { } os && !os.StartsWith("Windows", StringComparison.OrdinalIgnoreCase)) return null;
        var runtimeText = release.GetValueOrDefault("JAVA_RUNTIME_VERSION");
        if (JavaVersion.Parse(runtimeText) is { } runtime && version is { } declared)
        {
            if (runtime.Number == declared.Number && runtime.Prerelease == declared.Prerelease &&
                (declared.Build == null || runtime.Build == declared.Build))
            {
                if (runtime.Build != null) versionText = runtimeText;
            }
            else
            {
                warn($"Conflicting Java release versions · {home}");
                version = null;
            }
        }
        var vendor = JavaMetadata.Vendor(release.GetValueOrDefault("IMPLEMENTOR")) ?? java.Vendor;
        var architecture = java.Architecture;
        var releaseArch = JavaMetadata.Architecture(release.GetValueOrDefault("OS_ARCH"));
        if ((releaseArch != null && architecture != releaseArch) || (compiler != null && compiler.Architecture != architecture))
        {
            warn($"Conflicting Java release or PE architecture · {home}");
            architecture = null;
        }
        var jvm = release.GetValueOrDefault("JVM_VARIANT")?.ToLowerInvariant() switch
        {
            "hotspot" => "hotspot", "openj9" => "openj9", null when vendor == "Eclipse Temurin" => "hotspot", _ => null
        };
        var row = new InstallationObservation(new(environment, "java", home), version == null ? null : versionText, home,
            version == null ? "PE · Java release version unknown" : "release file and PE")
        {
            Architecture = architecture,
            ComponentName = compiler == null ? "Java JRE" : "Java JDK",
            Java = new(compiler != null, vendor, jvm)
        };
        launchers[javaFile] = row;
        if (compiler != null) launchers[compilerFile!] = row;
        return row;
    }

    private static bool IsOracleAlias(string path) => path.Split(Path.DirectorySeparatorChar).Any(part =>
        Paths.Equals(part, "javapath") || Paths.Equals(part, "java8path") || part.StartsWith("javapath_target_", StringComparison.OrdinalIgnoreCase));

    private static bool Missing(Exception error) => error is FileNotFoundException or DirectoryNotFoundException;
    private static bool Recoverable(Exception error) => error is IOException or InvalidDataException or DecoderFallbackException or UnauthorizedAccessException or
        ArgumentException or NotSupportedException or BadImageFormatException or System.ComponentModel.Win32Exception or System.Security.SecurityException;

    [SupportedOSPlatform("windows")]
    private static (uint Volume, ulong File)? FileIdentity(string path)
    {
        using var handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return GetFileInformationByHandle(handle, out var info) ? (info.Volume, ((ulong)info.High << 32) | info.Low) : null;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileInformation
    {
        public uint Attributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME Created, Accessed, Written;
        public uint Volume, SizeHigh, SizeLow, Links, High, Low;
    }

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle handle, out FileInformation information);
}
