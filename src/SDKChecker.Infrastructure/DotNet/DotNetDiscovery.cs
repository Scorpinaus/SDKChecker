using System.Runtime.Versioning;
using System.Text.RegularExpressions;
using SDKChecker.Core;

namespace SDKChecker.Infrastructure.DotNet;

internal record DotNetHost(string Executable, string? Architecture);

public static class DotNetDiscovery
{
    [SupportedOSPlatform("windows")]
    public static TechnologyRegistry CreateRegistry() =>
        CreateRegistry(WindowsHosts.Find, new DotNetProcess(), WindowsHosts.CanonicalPath, Node.NodeDetector.Windows(),
            Python.PythonDetector.Windows(), Java.JavaDetector.Windows(), Maven.MavenDetector.Windows(), Gradle.GradleDetector.Windows(), Go.GoDetector.Windows(), Rust.RustDetector.Windows(), Dart.DartDetector.Windows(), new Dart.FlutterDetector(Environment.GetEnvironmentVariable, Dart.DartDetector.Inspect), Php.PhpDetector.Windows(), Composer.ComposerDetector.Windows(), Cpp.CppDetector.Windows());

    internal static TechnologyRegistry CreateRegistry(
        Func<IEnumerable<DotNetHost>> findHosts, IDotNetProcess process, Func<string, string> canonicalize, IInstallationDetector? node = null,
        IInstallationDetector? python = null, IInstallationDetector? java = null, IInstallationDetector? maven = null,
        IInstallationDetector? gradle = null, IInstallationDetector? go = null, IInstallationDetector? rust = null, IInstallationDetector? dart = null, IInstallationDetector? flutter = null,
        IInstallationDetector? php = null, IInstallationDetector? composer = null, IInstallationDetector? cpp = null)
    {
        return new TechnologyRegistry(TechnologyRegistry.BuiltIn.Entries.Select(entry => entry.Id switch
        {
            "dotnet-sdk" or "dotnet-runtime" => entry with
            {
                Detector = new Detector(entry.Id, findHosts, process, canonicalize)
            },
            "python" => entry with { Detector = python },
            "nodejs" => entry with { Detector = node },
            "java" => entry with { Detector = java },
            CppProject.Id => entry with { Detector = cpp },
            ComposerProject.Id => entry with { Detector = composer },
            PhpVersion.Id => entry with { Detector = php },
            FlutterProject.Id => entry with { Detector = flutter },
            DartProject.Id => entry with { Detector = dart },
            RustVersion.Id => entry with { Detector = rust },
            GoVersion.Id => entry with { Detector = go },
            GradleVersion.Id => entry with { Detector = gradle },
            MavenVersion.TechnologyId => entry with { Detector = maven },
            _ => entry
        }));
    }

    private sealed class Detector(string technologyId, Func<IEnumerable<DotNetHost>> findHosts,
        IDotNetProcess process, Func<string, string> canonicalize) : IInstallationDetector
    {
        private readonly bool runtime = technologyId == "dotnet-runtime";

        private const string Identifiers = @"[0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*";
        private static readonly Regex Row = new(
            @"^(?:(?<name>[A-Za-z0-9_][A-Za-z0-9_.-]*)\s+)?" +
            $@"(?<version>[0-9]+\.[0-9]+\.[0-9]+(?:-{Identifiers})?(?:\+{Identifiers})?)" +
            @"\s+\[(?<root>[a-zA-Z]:\\[^:*?""<>|]+)\]$", RegexOptions.NonBacktracking);

        public async Task<IReadOnlyList<InstallationObservation>> DetectAsync(
            string environmentId, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var option = runtime ? "--list-runtimes" : "--list-sdks";
            var observations = new List<InstallationObservation>();
            var hosts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var host in findHosts())
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!hosts.Add(host.Executable)) continue;

                var source = $"{host.Executable} {option}";
                var result = await process.ListAsync(host.Executable, option, cancellationToken).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                if (result.ExitCode != 0 || !string.IsNullOrWhiteSpace(result.Error))
                    throw new IOException($"{source} exited with {result.ExitCode}. {result.Error.Trim()}");

                using var lines = new StringReader(result.Output);
                while (lines.ReadLine() is string line)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (string.IsNullOrWhiteSpace(line)) continue;

                    var match = Row.Match(line.Trim());
                    var name = match.Groups["name"];
                    var root = match.Groups["root"].Value.TrimEnd('\\');
                    var folder = runtime ? name.Value : "sdk";
                    if (!match.Success || runtime != name.Success ||
                        !root.EndsWith(@"\" + folder, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException($"Unexpected output from {source}: {line}");

                    var version = match.Groups["version"].Value;
                    var observed = $@"{root}\{version}";
                    var id = new InstallationId(environmentId, technologyId, canonicalize(observed));
                    observations.Add(new(id, version, observed, source)
                    {
                        Architecture = host.Architecture,
                        ComponentName = runtime ? name.Value : ".NET SDK"
                    });
                }
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (hosts.Count == 0) throw new FileNotFoundException("No Windows dotnet.exe host found.");
            return observations;
        }
    }
}
