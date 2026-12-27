using System.Diagnostics;
using SDKChecker.Core;
using SDKChecker.Infrastructure.DotNet;
using SDKChecker.Infrastructure.Java;
using SDKChecker.Infrastructure.Gradle;
using SDKChecker.Infrastructure.Maven;
using SDKChecker.Infrastructure.Node;
using SDKChecker.Infrastructure.Python;

namespace SDKChecker.Infrastructure;

public sealed class ProjectDiscovery : IProjectDiscovery
{
    private static readonly StringComparer Paths = StringComparer.OrdinalIgnoreCase;
    private static readonly HashSet<string> Ignored = new(Paths)
    {
        "CMakeFiles", "vcpkg_installed", ".git", ".svn", ".hg", ".vs", ".venv", "venv", "bin", "obj", "node_modules",
        ".dart_tool", ".pub-cache", ".fvm", ".nuget", "vendor", "dist", "target", ".m2", ".mvn", ".gradle", "$Recycle.Bin", "System Volume Information"
    };
    internal Composer.ComposerDetector ArchiveDetector { get; init; } = Composer.ComposerDetector.Windows();
    private readonly Func<IEnumerable<string>> fixedDrives;
    private readonly Func<DirectoryInfo, IEnumerable<FileSystemInfo>> enumerate;

    public ProjectDiscovery() : this(
        () => DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady).Select(d => d.Name),
        directory => directory.EnumerateFileSystemInfos()) { }

    internal ProjectDiscovery(Func<IEnumerable<string>> fixedDrives,
        Func<DirectoryInfo, IEnumerable<FileSystemInfo>> enumerate)
        => (this.fixedDrives, this.enumerate) = (fixedDrives, enumerate);

    private static string Normalize(string path) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));

    private static bool Within(string path, string root) => Paths.Equals(path, root) ||
        path.StartsWith(Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar,
            StringComparison.OrdinalIgnoreCase);

    private static bool Manifest(string path) => PythonProjects.IsMarker(path) || MavenProjects.IsMarker(path) ||
        Paths.Equals(Path.GetFileName(path), "package.json") ||
        Path.GetExtension(path).ToLowerInvariant() is ".csproj" or ".fsproj" or ".vbproj";

    private static bool Inaccessible(Exception error) =>
        error is IOException or UnauthorizedAccessException or System.Security.SecurityException;

    private static void CheckDirectory(string path)
    {
        if (path.Split(Path.DirectorySeparatorChar).Any(p => p.TrimEnd(' ', '.').ToLowerInvariant() is "cmakefiles" or "vcpkg_installed"))
            throw new IOException("Generated C/C++ tree excluded.");
        if (path.Split(Path.DirectorySeparatorChar).Contains(".fvm", Paths))
            throw new IOException("FVM directory excluded.");
        for (var directory = new DirectoryInfo(path); directory != null; directory = directory.Parent)
        {
            if ((Paths.Equals(directory.Name, ".venv") || Paths.Equals(directory.Name, "venv")) &&
                File.Exists(Path.Combine(directory.FullName, "pyvenv.cfg")))
                throw new IOException("Virtual environment excluded.");
            if (Paths.Equals(directory.Name.TrimEnd(' ', '.'), "node_modules"))
                throw new IOException("Dependency tree excluded.");
            if ((File.GetAttributes(directory.FullName) & (FileAttributes.ReparsePoint | FileAttributes.Offline)) != 0)
                throw new IOException("Linked or offline folder.");
        }
    }

    public async Task<DiscoveryResults> DiscoverAsync(ScanSettings settings, IReadOnlyList<ProjectResult> previous,
        IProgress<string> progress, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var roots = settings.Roots.Concat(settings.AllFixed ? fixedDrives() : [])
            .Select(Normalize).Distinct(Paths).OrderBy(p => p.Length).ToArray();
        var excluded = settings.Exclusions.Select(Normalize).ToArray();
        var pins = settings.Pins.Select(Normalize).ToHashSet(Paths);
        var found = new Dictionary<string, ProjectManifest>(Paths);
        var locks = new List<string>();
        var node = new NodeReader(token);
        var java = new JavaProjects(token);
        var yaml = new HashSet<string>(Paths);
        var typescript = new HashSet<string>(Paths);
        var skipped = new List<string>();
        var unscanned = new HashSet<string>(excluded, Paths);
        var pending = new Stack<string>();
        var visited = new HashSet<string>(Paths);
        var timer = Stopwatch.StartNew();
        bool Excluded(string path) => excluded.Any(e => Within(path, e));
        var archives = new Dictionary<string, string>(Paths);
        var cpp = new Cpp.CppProjects(Excluded, token);
        var php = new Php.PhpProjects(Excluded, token);
        var dart = new Dart.DartProjects(Excluded, token);
        var rust = new Rust.RustProjects(Excluded, token);
        var go = new Go.GoProjects(Excluded, token);
        var gradle = new GradleProjects(Excluded, token);
        var maven = new MavenProjects(Excluded, token);

        void Skip(string path, string reason)
        {
            if (unscanned.Add(path)) skipped.Add($"{path} · {reason}");
        }

        async Task Read(string file, string boundary)
        {
            if (found.ContainsKey(file)) return;
            try
            {
                if (!Manifest(file)) throw new IOException("Unsupported project extension.");
                if (MavenProjects.IsMarker(file))
                {
                    if (!MavenProjects.InScope(file, boundary)) throw new IOException("Maven POM is outside supported discovery locations.");
                    found.Add(file, maven.Read(file, boundary));
                }
                else if (PythonProjects.IsMarker(file))
                {
                    if ((File.GetAttributes(file) & (FileAttributes.ReparsePoint | FileAttributes.Offline)) != 0)
                        throw new IOException("Linked or offline project.");
                    found.Add(file, new(file, [], null, null));
                }
                else if (Paths.Equals(Path.GetFileName(file), "package.json"))
                {
                    found.Add(file, await node.Read(file, boundary).ConfigureAwait(false));
                    var workspace = Path.Combine(Path.GetDirectoryName(file)!, "pnpm-workspace.yaml");
                    if (File.Exists(workspace)) yaml.Add(workspace);
                }
                else found.Add(file, await DotNetProjectReader.ReadAsync(file, token, boundary).ConfigureAwait(false));
            }
            catch (Exception error) when (Inaccessible(error)) { Skip(file, error.Message); }
        }

        progress.Report("Searching selected locations…");
        foreach (var root in roots)
        {
            token.ThrowIfCancellationRequested();
            if (Excluded(root) || visited.Contains(root)) continue;
            if (root.Split(Path.DirectorySeparatorChar).Any(p => Paths.Equals(p.TrimEnd(' ', '.'), "vendor")))
            {
                unscanned.Add(root);
                continue;
            }
            try { CheckDirectory(root); }
            catch (Exception error) when (Inaccessible(error)) { Skip(root, error.Message); continue; }
            pending.Push(root);
            while (pending.TryPop(out var directory))
            {
                token.ThrowIfCancellationRequested();
                if (!visited.Add(directory)) continue;
                try
                {
                    foreach (var entry in enumerate(new DirectoryInfo(directory)))
                    {
                        token.ThrowIfCancellationRequested();
                        if (timer.ElapsedMilliseconds >= 150)
                        {
                            progress.Report($"Searched {visited.Count:N0} folders · {found.Count:N0} projects");
                            timer.Restart();
                        }
                        if (entry is DirectoryInfo)
                        {
                            if (Excluded(entry.FullName)) continue;
                            if (Ignored.Contains(entry.Name) || Paths.Equals(entry.Name.TrimEnd(' ', '.'), "vendor") ||
                                Paths.Equals(Path.GetFileName(directory), "registry") &&
                                entry.Name.ToLowerInvariant() is "src" or "cache" or "index") { unscanned.Add(entry.FullName); continue; }
                            if ((entry.Attributes & (FileAttributes.ReparsePoint | FileAttributes.Offline)) != 0)
                                Skip(entry.FullName, "Linked or offline folder");
                            else pending.Push(entry.FullName);
                        }
                        else if (entry.Extension.ToLowerInvariant() is ".ts" or ".tsx" or ".mts" or ".cts" &&
                                 !entry.Name.EndsWith(".d.ts", StringComparison.OrdinalIgnoreCase) &&
                                 (entry.Attributes & (FileAttributes.ReparsePoint | FileAttributes.Offline)) == 0)
                            typescript.Add(directory);
                        else if (Paths.Equals(entry.Name, "pnpm-workspace.yaml")) yaml.Add(entry.FullName);
                        else if (entry.Name.ToLowerInvariant() is "package-lock.json" or "packages.lock.json" or "requirements-lock.txt"
                                 && !Excluded(entry.FullName) &&
                                 (entry.Attributes & (FileAttributes.ReparsePoint | FileAttributes.Offline)) == 0)
                            locks.Add(entry.FullName);
                        else if (Paths.Equals(entry.Name, "composer.phar") && !Excluded(entry.FullName))
                            archives.TryAdd(entry.FullName, root);
                        else if (Cpp.CppProjects.Marker(entry.Name) && !Excluded(entry.FullName))
                            cpp.Observe(entry.FullName, root);
                        else if (Php.PhpProjects.Marker(entry.Name) && !Excluded(entry.FullName))
                        {
                            if ((entry.Attributes & (FileAttributes.ReparsePoint | FileAttributes.Offline)) == 0)
                                php.Observe(entry.FullName, root);
                            else Skip(entry.FullName, "Linked or offline PHP metadata");
                        }
                        else if (Dart.DartProjects.Marker(entry.Name) && !Excluded(entry.FullName))
                            dart.Observe(entry.FullName, root);
                        else if (Rust.RustProjects.Marker(entry.Name) && !Excluded(entry.FullName))
                            rust.Observe(entry.FullName, root);
                        else if (Go.GoProjects.Marker(entry.Name) && !Excluded(entry.FullName))
                            go.Observe(entry.FullName, root);
                        else if (Manifest(entry.Name) && !Excluded(entry.FullName))
                        {
                            if ((entry.Attributes & (FileAttributes.ReparsePoint | FileAttributes.Offline)) != 0)
                                Skip(entry.FullName, "Linked or offline project");
                            else if (!MavenProjects.IsMarker(entry.Name) || MavenProjects.InScope(entry.FullName, root))
                            {
                                if (MavenProjects.IsMarker(entry.Name)) java.Observe(entry, root, false);
                                await Read(entry.FullName, root).ConfigureAwait(false);
                            }
                        }
                        else
                        {
                            java.Observe(entry, root, Excluded(entry.FullName));
                            if (GradleProjects.IsMarker(entry.Name) && !Excluded(entry.FullName))
                            {
                                if ((entry.Attributes & (FileAttributes.ReparsePoint | FileAttributes.Offline)) == 0)
                                    gradle.Observe(entry.FullName, root);
                                else Skip(entry.FullName, "Linked or offline Gradle script");
                            }
                        }
                    }
                }
                catch (Exception error) when (Inaccessible(error)) { Skip(directory, error.Message); }
            }
        }

        foreach (var pin in pins)
        {
            token.ThrowIfCancellationRequested();
            if (found.ContainsKey(pin)) continue;
            if (Excluded(pin)) { skipped.Add($"{pin} · Pinned project excluded"); continue; }
            var directory = Path.GetDirectoryName(pin)!;
            if (directory.Split(Path.DirectorySeparatorChar).Any(p => Paths.Equals(p.TrimEnd(' ', '.'), "vendor"))) continue;
            try { CheckDirectory(directory); }
            catch (Exception error) when (Inaccessible(error)) { Skip(pin, error.Message); continue; }
            if (Paths.Equals(Path.GetFileName(pin), "composer.json"))
                archives.TryAdd(Path.Combine(directory, "composer.phar"), directory);
            if (Cpp.CppProjects.Marker(pin)) cpp.Observe(pin, directory);
            else if (Php.PhpProjects.Marker(pin)) php.Observe(pin, directory);
            else if (Dart.DartProjects.Marker(pin)) dart.Observe(pin, directory);
            else if (Rust.RustProjects.Marker(pin)) rust.Observe(pin, directory);
            else if (Go.GoProjects.Marker(pin)) go.Observe(pin, directory);
            else if (GradleProjects.IsMarker(pin)) gradle.Observe(pin, directory);
            else if (JavaProjects.IsDescriptor(pin))
            {
                try { java.Pin(pin, Excluded); }
                catch (Exception error) when (Inaccessible(error)) { Skip(pin, "Java descriptor unavailable"); }
            }
            else await Read(pin, directory).ConfigureAwait(false);
        }

        foreach (var directory in typescript)
        {
            token.ThrowIfCancellationRequested();
            var file = Path.Combine(directory, "package.json");
            if (found.TryGetValue(file, out var p) && p.Node is { } details)
                found[file] = p with { Node = details with { Language = "TypeScript (source file)" } };
        }
        var folders = found.Values.ToLookup(p => Path.GetDirectoryName(p.ProjectPath)!, Paths);
        var dotNetCounts = folders.ToDictionary(g => g.Key,
            g => g.Count(p => p.Node == null && p.Maven == null && !PythonProjects.IsMarker(p.ProjectPath)), Paths);
        foreach (var path in locks)
        {
            token.ThrowIfCancellationRequested();
            var directory = Path.GetDirectoryName(path)!;
            var neighbors = folders[directory];
            switch (Path.GetFileName(path).ToLowerInvariant())
            {
                case "package-lock.json" when !neighbors.Any(p => p.Node != null):
                    found[path] = new(path, [], null, null) { Node = new("JavaScript (lock only)", [], "npm", ["package-lock.json"], [], []) };
                    break;
                case "requirements-lock.txt" when !neighbors.Any(p => PythonProjects.IsMarker(p.ProjectPath)):
                    found[path] = new(path, [], null, null) { Python = new([], []) };
                    break;
                case "packages.lock.json" when dotNetCounts.GetValueOrDefault(directory) == 0:
                    found[path] = new(path, [], null, null);
                    break;
            }
        }
        var local = PythonProjects.Resolve(found, pins, Excluded, token);
        await NodeWorkspaces.Resolve(found, yaml, skipped, token).ConfigureAwait(false);
        maven.Relate(found);
        progress.Report($"Inspecting dependencies for {found.Count} projects…");
        foreach (var (path, project) in found)
        {
            if (project.Maven != null) continue;
            var shared = dotNetCounts.GetValueOrDefault(Path.GetDirectoryName(path)!) > 1;
            found[path] = project with { Dependencies = new DependencyReader(project, Excluded, token).Read(shared) };
        }
        cpp.Collect(found, Skip);
        php.Collect(found, Skip);
        var installations = local.ToList();
        foreach (var (file, boundary) in archives)
            if (ArchiveDetector.Local(file, boundary, Excluded, token, Skip) is { } archive) installations.Add(archive);
        dart.Collect(found, Skip);
        rust.Collect(found, Skip);
        go.Collect(found, Skip);
        gradle.Collect(found, Skip);
        foreach (var project in java.Collect(pins))
        {
            if (found.TryGetValue(project.ProjectPath, out var existing) && (existing.Maven != null || existing.Gradle != null))
                found[project.ProjectPath] = existing with { Java = project.Java };
            else found.Add(project.ProjectPath, project);
        }
        var stale = new List<ProjectResult>();
        foreach (var result in previous)
        {
            token.ThrowIfCancellationRequested();
            var path = result.Project.ProjectPath;
            if (result.Project.Java?.Sources.Any(s => HasSkippedAncestor(s, unscanned)) == true)
            {
                // An aggregated Java project can be partially skipped while its build root is still readable.
                found.Remove(path);
                stale.Add(result with { Stale = true });
                continue;
            }
            if (found.ContainsKey(path) || (result.Project.Python != null &&
                found.ContainsKey(Path.Combine(Path.GetDirectoryName(path)!,
                    Paths.Equals(Path.GetFileName(path), "pyproject.toml") ? "requirements.txt" : "pyproject.toml")))) continue;
            // Only drop a missing project when its location was actually searched.
            if (pins.Contains(path) || !roots.Any(r => Within(path, r)) || HasSkippedAncestor(path, unscanned))
                stale.Add(result with { Stale = true });
        }
        var toolchains = found.Values.Any(p => p.Maven?.JdkRequests.Count > 0)
            ? maven.ReadToolchains(settings.MavenToolchainsPath, skipped.Add) : [];
        return new(found.Values.ToArray(), stale, skipped) { LocalInstallations = installations, MavenToolchains = toolchains };
    }

    private static bool HasSkippedAncestor(string path, HashSet<string> skipped)
    {
        for (string? current = path; current != null; current = Path.GetDirectoryName(current))
            if (skipped.Contains(current)) return true;
        return false;
    }
}
