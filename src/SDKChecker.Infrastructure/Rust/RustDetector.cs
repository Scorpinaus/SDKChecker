using SDKChecker.Core;
using SDKChecker.Infrastructure.Java;
using SDKChecker.Infrastructure.Maven;

namespace SDKChecker.Infrastructure.Rust;

internal sealed class RustDetector(Func<string, string?> env, string profile, Func<string, string?> architecture)
    : IInstallationDetector, IRustSettings
{
    internal static RustDetector Windows() => new(Environment.GetEnvironmentVariable,
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        file => JavaMetadata.TryExecutableArchitecture(file, out var arch) ? arch : null);

    private string? Home(string key, string fallback) =>
        JavaMetadata.LocalPath(env(key) ?? Path.Combine(profile, fallback));

    public RustSettings ReadSettings(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var overrides = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string? choice = null, host = null;
        try
        {
            if (Home("RUSTUP_HOME", ".rustup") is { } root &&
                RustMetadata.Read(Path.Combine(root, "settings.toml"), limit: 512 * 1024) is { } text)
            {
                foreach (var table in RustMetadata.Tables(text, token))
                {
                    if (table.Name == "")
                    {
                        choice = table.Get("default_toolchain");
                        host = table.Get("default_host_triple");
                    }
                    if (table.Name != "overrides") continue;
                    foreach (var (key, value) in table.Fields)
                    {
                        var path = RustMetadata.Literal(key)?.Replace(@"\\", @"\");
                        if (JavaMetadata.LocalPath(path) is { } local)
                            overrides[local] = RustMetadata.Literal(value) ?? "unknown";
                    }
                }
            }
        }
        catch (Exception e) when (MavenFiles.Unreadable(e)) { choice = "unknown"; }
        return new(env("RUSTUP_TOOLCHAIN"), choice, RustVersion.Hosts.Contains(host) ? host :
            RustVersion.Split(choice).Host, overrides);
    }

    public Task<IReadOnlyList<InstallationObservation>> DetectAsync(string environmentId, CancellationToken token) =>
        DetectAsync(environmentId, token, _ => { });

    public Task<IReadOnlyList<InstallationObservation>> DetectAsync(string environmentId, CancellationToken token, Action<string> warn)
    {
        token.ThrowIfCancellationRequested();
        var rows = new List<InstallationObservation>();
        var cargo = Home("CARGO_HOME", ".cargo");
        var proxy = cargo == null ? null : Path.Combine(cargo, "bin");
        if (Home("RUSTUP_HOME", ".rustup") is { } root)
        {
            var tools = Path.Combine(root, "toolchains");
            try
            {
                MavenFiles.CheckUnlinked(tools, Path.GetPathRoot(tools)!);
                foreach (var home in Directory.EnumerateDirectories(tools))
                {
                    token.ThrowIfCancellationRequested();
                    Probe(home, "rustup", true);
                }
            }
            catch (DirectoryNotFoundException) { }
            catch (FileNotFoundException) { }
            catch (Exception e) when (MavenFiles.Unreadable(e)) { warn("Rust toolchains unavailable."); }
        }
        var first = true;
        var paths = (env("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries);
        foreach (var (index, path) in paths.Append(proxy ?? "").Index())
        {
            token.ThrowIfCancellationRequested();
            if (JavaMetadata.LocalPath(path) is not { } bin) { first = false; continue; }
            try
            {
                var canonical = JavaMetadata.ResolveLocal(bin);
                var exe = Path.Combine(canonical, "rustc.exe");
                var cargoExe = Path.Combine(canonical, "cargo.exe");
                if (!File.Exists(exe) && !File.Exists(cargoExe)) continue;
                var source = index == paths.Length ? "CARGO_HOME" : first ? "First PATH" : "Later PATH";
                first = false;
                if (File.Exists(Path.Combine(canonical, "rustup.exe")) || StringComparer.OrdinalIgnoreCase.Equals(bin, proxy))
                {
                    // A proxy is not evidence of a specific version or home.
                    for (var i = 0; i < rows.Count; i++)
                        if (rows[i].Rust!.Managed && rows[i].Source == "rustup")
                            rows[i] = rows[i] with { Source = rows[i].Source + $" · {source} rustup proxy alias {bin}" };
                    continue;
                }
                if (!File.Exists(exe)) continue;
                var real = Path.GetDirectoryName(JavaMetadata.ResolveLocal(exe))!;
                if (!Path.GetFileName(real).Equals("bin", StringComparison.OrdinalIgnoreCase)) continue;
                var home = Path.GetDirectoryName(real)!;
                var existing = rows.FirstOrDefault(r => StringComparer.OrdinalIgnoreCase.Equals(r.Id.CanonicalLocation, home));
                if (existing != null) rows.Add(existing with { Source = source, ObservedLocation = bin });
                else Probe(home, source, false);
            }
            catch (Exception e) when (MavenFiles.Unreadable(e)) { first = false; }
        }
        return Task.FromResult<IReadOnlyList<InstallationObservation>>(rows.Distinct().ToArray());

        void Probe(string home, string source, bool managed)
        {
            try
            {
                var compiler = Path.Combine(home, "bin", "rustc.exe");
                MavenFiles.CheckUnlinked(compiler, Path.GetPathRoot(home)!);
                if (architecture(compiler) is not { } arch) return;
                var (channel, host) = RustVersion.Split(Path.GetFileName(home));
                var cpu = arch switch { "x64" => "x86_64", "x86" => "i686", "arm64" => "aarch64", _ => null };
                if (cpu == null || host != null && !host.StartsWith(cpu + "-")) return;
                var hasCargo = false;
                try
                {
                    var file = Path.Combine(home, "bin", "cargo.exe");
                    MavenFiles.CheckUnlinked(file, home);
                    hasCargo = architecture(file) == arch;
                }
                catch (Exception e) when (MavenFiles.Unreadable(e) || e is BadImageFormatException) { }
                string? version = null, hash = null;
                try
                {
                    if (RustMetadata.Read(Path.Combine(home, "lib", "rustlib", "multirust-channel-manifest.toml")) is { } text)
                    {
                        if (host == null)
                        {
                            var targets = RustVersion.Hosts.Where(h => h.StartsWith(cpu + "-") &&
                                text.Contains("[pkg.rustc.target." + h + "]")).ToArray();
                            if (targets.Length == 1) host = targets[0];
                        }
                        if (host != null) (version, hash) = RustMetadata.Compiler(text, host, token);
                    }
                }
                catch (Exception e) when (MavenFiles.Unreadable(e)) { warn("Rust manifest unavailable."); }
                rows.Add(new(new(environmentId, RustVersion.Id, home), version, compiler, source)
                {
                    Architecture = host, ComponentName = "Rust", Rust = new(channel, hash, hasCargo, managed)
                });
            }
            catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { }
            catch (Exception e) when (MavenFiles.Unreadable(e) || e is BadImageFormatException) { warn("Rust home unavailable."); }
        }
    }
}
