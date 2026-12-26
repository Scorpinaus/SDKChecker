using System.ComponentModel;
using System.Diagnostics;
using System.Reflection.PortableExecutable;
using System.Runtime.Versioning;
using Microsoft.Win32;
using SDKChecker.Core;
using SDKChecker.Infrastructure.DotNet;

namespace SDKChecker.Infrastructure.Python;

internal sealed class PythonDetector(string? path, string? activeEnvironment,
    Action<Action<string>, Action<string>>? registered = null) : IInstallationDetector
{
    [SupportedOSPlatform("windows")]
    internal static PythonDetector Windows() => new(Environment.GetEnvironmentVariable("PATH"),
        Environment.GetEnvironmentVariable("VIRTUAL_ENV"), Registered);

    public Task<IReadOnlyList<InstallationObservation>> DetectAsync(string environmentId, CancellationToken token)
        => DetectAsync(environmentId, token, _ => { });

    public Task<IReadOnlyList<InstallationObservation>> DetectAsync(string environmentId,
        CancellationToken token, Action<string> warn)
    {
        token.ThrowIfCancellationRequested();
        var rows = new List<InstallationObservation>();
        bool first = true;
        void Probe(string file, string source, bool onPath = false)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                if (!Path.IsPathFullyQualified(file) || (OperatingSystem.IsWindows() &&
                    (file.Length < 3 || !char.IsAsciiLetter(file[0]) || file[1] != ':'))) return;
                file = Path.GetFullPath(file);
                if (onPath)
                {
                    if (!File.Exists(file)) return;
                    // An unknown shim still shadows all later interpreters.
                    if (first) source = "Active on process PATH (first python.exe)";
                    first = false;
                }
                rows.Add(Inspect(environmentId, file, source));
            }
            catch (Exception e) when (Recoverable(e)) { warn($"{source} · {file} · {e.Message}"); }
        }

        foreach (var folder in (path ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            Probe(Path.Combine(folder.Trim('"'), "python.exe"), "PATH", true);
        if (!string.IsNullOrWhiteSpace(activeEnvironment))
            Probe(Path.Combine(activeEnvironment, "Scripts", "python.exe"), "VIRTUAL_ENV hint");
        registered?.Invoke(file => Probe(file, "PEP 514 registry"), warn);
        return Task.FromResult<IReadOnlyList<InstallationObservation>>(rows.Distinct().ToArray());
    }

    internal static bool Recoverable(Exception e) => e is IOException or UnauthorizedAccessException or
        ArgumentException or NotSupportedException or Win32Exception or BadImageFormatException or System.Security.SecurityException;

    internal static InstallationObservation Inspect(string environment, string file, string source, bool local = false)
    {
        if (!File.Exists(file)) throw new IOException("Missing or inaccessible Python interpreter.");
        var folder = new DirectoryInfo(Path.GetDirectoryName(file)!);
        var config = folder.Name.Equals("Scripts", StringComparison.OrdinalIgnoreCase) && folder.Parent != null
            ? Path.Combine(folder.Parent.FullName, "pyvenv.cfg") : null;
        bool venv = config != null && File.Exists(config);
        if (local && !venv) throw new IOException("Missing or inaccessible pyvenv.cfg.");
        // Preserve the environment even if its executable redirects to a shared base.
        string Canonical(string path) => OperatingSystem.IsWindows() ? WindowsHosts.CanonicalPath(path) : Path.GetFullPath(path);
        var location = venv ? Path.Combine(Canonical(folder.FullName), "python.exe") : Canonical(file);
        using var stream = File.OpenRead(file);
        using var pe = new PEReader(stream);
        if (pe.PEHeaders.PEHeader == null || pe.PEHeaders.IsDll)
            throw new IOException("Expected a Windows executable.");
        var architecture = pe.PEHeaders.CoffHeader.Machine switch
        {
            Machine.Amd64 => "x64", Machine.I386 => "x86", Machine.Arm64 => "arm64", _ => "Unknown"
        };
        string version;
        if (venv)
        {
            version = ReadVersion(config!);
            source += $" · version from {config}";
        }
        else
        {
            var info = FileVersionInfo.GetVersionInfo(location);
            if (info.ProductName != "Python" || info.ProductVersion is not { Length: > 0 } productVersion)
                throw new IOException("Unrecognized Python metadata or launcher.");
            version = productVersion;
        }
        return new(new(environment, "python", location), version, file, source)
        {
            ComponentName = venv ? "Python virtual environment" : "Python system interpreter",
            Architecture = architecture
        };
    }

    private static string ReadVersion(string config)
    {
        using var stream = File.OpenRead(config);
        if (stream.Length > 65536) throw new IOException("Oversized pyvenv.cfg.");
        using var reader = new StreamReader(stream);
        while (reader.ReadLine() is { } line)
        {
            var pair = line.Split('=', 2, StringSplitOptions.TrimEntries);
            if (pair.Length == 2 && pair[0] is "version" or "version_info" && Version.TryParse(pair[1], out _))
                return pair[1];
        }
        throw new IOException("No recognized version in pyvenv.cfg.");
    }

    [SupportedOSPlatform("windows")]
    private static void Registered(Action<string> probe, Action<string> warn)
    {
        foreach (var hive in new[] { RegistryHive.CurrentUser, RegistryHive.LocalMachine })
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            try
            {
                using var root = RegistryKey.OpenBaseKey(hive, view);
                using var python = root.OpenSubKey(@"SOFTWARE\Python");
                if (python == null) continue;
                foreach (var company in python.GetSubKeyNames())
                {
                    using var vendor = python.OpenSubKey(company);
                    if (vendor == null) continue;
                    foreach (var tag in vendor.GetSubKeyNames())
                    {
                        using var install = vendor.OpenSubKey($@"{tag}\InstallPath");
                        if (install?.GetValue("ExecutablePath") is string file) probe(file);
                        else if (install?.GetValue(null) is string folder) probe(Path.Combine(folder, "python.exe"));
                    }
                }
            }
            catch (Exception e) when (Recoverable(e)) { warn($"Python registry · {hive} · {view} · {e.Message}"); }
        }
    }
}
