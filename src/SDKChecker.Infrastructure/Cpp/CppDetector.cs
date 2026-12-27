using System.Diagnostics;
using System.Text;
using System.Text.Json;
using SDKChecker.Core;
using SDKChecker.Infrastructure.Java;
using SDKChecker.Infrastructure.Maven;

namespace SDKChecker.Infrastructure.Cpp;

internal sealed class CppDetector(Func<string, string?> env, Func<string, (string? Host, string? Version)> inspect,
    Func<CancellationToken, Task<(int ExitCode, string Output)>> instances) : IInstallationDetector
{
    private static readonly StringComparer Paths = StringComparer.OrdinalIgnoreCase;
    private const int Limit = 1024 * 1024;
    internal static CppDetector Windows() => new(Environment.GetEnvironmentVariable, Inspect, VsWhere);

    private static (string?, string?) Inspect(string file)
    {
        if (!JavaMetadata.TryExecutableArchitecture(file, out var host)) return default;
        var info = FileVersionInfo.GetVersionInfo(file);
        return (host, info.IsPreRelease ? null : info.FileVersion?.Trim());
    }

    private static async Task<(int, string)> VsWhere(CancellationToken token)
    {
        var root = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        if (JavaMetadata.LocalPath(root) == null) return (1, "");
        var path = Path.Combine(root, @"Microsoft Visual Studio\Installer\vswhere.exe");
        MavenFiles.CheckUnlinked(path, Path.GetPathRoot(path)!);
        var start = new ProcessStartInfo(path)
        {
            ArgumentList = { "-products", "*", "-prerelease", "-format", "json", "-utf8" },
            WorkingDirectory = Path.GetDirectoryName(path)!,
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true
        };
        using var process = Process.Start(start) ?? throw new IOException();
        try
        {
            var buffer = new byte[Limit + 1];
            var count = await process.StandardOutput.BaseStream.ReadAtLeastAsync(buffer, buffer.Length, false, token);
            if (count > Limit) throw new InvalidDataException();
            await process.WaitForExitAsync(token);
            return (process.ExitCode, new UTF8Encoding(false, true).GetString(buffer, 0, count).TrimStart('\uFEFF'));
        }
        finally { if (!process.HasExited) process.Kill(); }
    }

    public Task<IReadOnlyList<InstallationObservation>> DetectAsync(string environment, CancellationToken token) =>
        DetectAsync(environment, token, _ => { });

    public async Task<IReadOnlyList<InstallationObservation>> DetectAsync(string environment, CancellationToken token, Action<string> warn)
    {
        token.ThrowIfCancellationRequested();
        var rows = new Dictionary<string, InstallationObservation>(Paths);
        void TryRead(Action read)
        {
            token.ThrowIfCancellationRequested();
            try { read(); }
            catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { }
            catch (Exception e) when (MavenFiles.Unreadable(e) || e is BadImageFormatException or System.ComponentModel.Win32Exception)
            { warn("C/C++ location unavailable"); }
        }

        void Probe(string file, CppInstallation build, string hint = "") => TryRead(() =>
        {
            MavenFiles.CheckUnlinked(file, Path.GetPathRoot(file)!);
            if (rows.ContainsKey(file)) return;
            var (host, version) = inspect(file);
            if (host is not ("x64" or "x86" or "arm64") || host != build.Host && build.Host != "") return;
            if (build.Host == "") build = build with { Host = host, Target = host };
            version = Version.TryParse(version, out var parsed) && parsed.ToString() == version ? version : null;
            if (build.Family == "Clang" && version?.EndsWith(".0") == true && parsed?.Revision == 0)
                version = parsed.ToString(3);
            rows.TryAdd(file, new(new(environment, CppProject.Id, file), version, file, build.Owner + hint)
                { Cpp = build, ComponentName = build.Family, Architecture = build.Target });
        });

        var tools = JavaMetadata.LocalPath(env("VCToolsInstallDir"));
        try
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromSeconds(10));
            var (exit, json) = await instances(deadline.Token);
            deadline.Token.ThrowIfCancellationRequested();
            token.ThrowIfCancellationRequested();
            if (exit != 0 || json.Length > Limit) throw new InvalidDataException();
            using var data = JsonDocument.Parse(json, new JsonDocumentOptions { AllowDuplicateProperties = false });
            foreach (var instance in data.RootElement.EnumerateArray().Take(128))
            {
                if (!instance.TryGetProperty("installationPath", out var path) ||
                    JavaMetadata.LocalPath(path.GetString()) is not { } home) continue;
                var vs = instance.TryGetProperty("installationVersion", out var v) ? v.GetString() : null;
                if (!Version.TryParse(vs, out _)) vs = null;
                TryRead(() =>
                {
                    var kits = Path.Combine(home, @"VC\Tools\MSVC");
                    MavenFiles.CheckUnlinked(kits, Path.GetPathRoot(kits)!);
                    foreach (var kit in Directory.EnumerateDirectories(kits).Take(128))
                    {
                        var name = Path.GetFileName(kit);
                        if (!Version.TryParse(name, out var number) || name != number.ToString()) continue;
                        foreach (var host in new[] { "x64", "x86", "arm64" })
                        foreach (var target in new[] { "x64", "x86", "arm64", "arm", "arm64ec" })
                            Probe(Path.Combine(kit, "bin", "Host" + host, target, "cl.exe"),
                                new("MSVC", host, target, "Visual Studio Installer", vs, name),
                                tools == null ? "" : Paths.Equals(kit, tools) ? " · VCToolsInstallDir" : " · differs from VCToolsInstallDir");
                    }
                });
            }
        }
        catch (Exception e) when (MavenFiles.Unreadable(e) || e is JsonException or InvalidOperationException or
            OperationCanceledException or TimeoutException or System.ComponentModel.Win32Exception)
        {
            token.ThrowIfCancellationRequested();
            rows.Clear();
            if (e is not (DirectoryNotFoundException or FileNotFoundException)) warn("Visual Studio inventory unavailable");
        }
        foreach (var key in new[] { "ProgramFiles", "ProgramFiles(x86)", "ProgramW6432" })
            if (JavaMetadata.LocalPath(env(key)) is { } root)
                Probe(Path.Combine(root, @"LLVM\bin\clang.exe"), new("Clang", "", "", "Standalone LLVM"));

        void Msys(string root)
        {
            foreach (var system in new[] { "ucrt64", "mingw64" })
                Probe(Path.Combine(root, system, "bin", "gcc.exe"), new("GCC", "x64", "x64", "pacman", System: system),
                    env("MSYSTEM") is not { } active ? "" : Paths.Equals(active, system) ? " · MSYSTEM" : " · differs from MSYSTEM");
        }
        if (JavaMetadata.LocalPath(env("SystemDrive") + @"\msys64") is { } msys) Msys(msys);
        var result = new List<InstallationObservation>();
        var seen = new HashSet<string>(Paths);
        var order = 0;
        foreach (var entry in (env("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries).Take(512))
        {
            token.ThrowIfCancellationRequested();
            order++;
            if (JavaMetadata.LocalPath(entry) is not { } dir) continue;
            TryRead(() =>
            {
                var canonical = JavaMetadata.ResolveLocal(dir);
                if (new DirectoryInfo(canonical) is { Name: var bin, Parent: { Name: var system, Parent: { } parent } }
                    && Paths.Equals(bin, "bin") && system.ToLowerInvariant() is "ucrt64" or "mingw64") Msys(parent.FullName);
                foreach (var exe in new[] { "cl.exe", "clang.exe", "gcc.exe" })
                {
                    var file = Path.Combine(canonical, exe);
                    try { File.GetAttributes(file); }
                    catch (FileNotFoundException) { continue; }
                    var first = seen.Add(exe);
                    if (rows.TryGetValue(JavaMetadata.ResolveLocal(file), out var row))
                        result.Add(row with { ObservedLocation = Path.Combine(dir, exe),
                            Source = $"{(first ? "First" : "Shadowed")} PATH #{order}" });
                }
            });
        }
        result.AddRange(rows.Values);
        return result;
    }
}
