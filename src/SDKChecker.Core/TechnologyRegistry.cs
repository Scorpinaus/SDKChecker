using System.Collections.Immutable;

namespace SDKChecker.Core;

[Flags]
public enum TechnologyCapabilities
{
    None = 0,
    InstallationDiscovery = 1,
    ProjectRecognition = 2
}

public interface IInstallationDetector
{
    Task<IReadOnlyList<InstallationObservation>> DetectAsync(
        string environmentId, CancellationToken cancellationToken);

    Task<IReadOnlyList<InstallationObservation>> DetectAsync(string environmentId,
        CancellationToken token, Action<string> warn) => DetectAsync(environmentId, token);
}

public sealed record Technology(
    string Id,
    string DisplayName,
    ImmutableArray<string> Aliases,
    ImmutableArray<string> DiscoveryHints,
    ImmutableArray<string> ProjectMarkers,
    TechnologyCapabilities Capabilities,
    IInstallationDetector? Detector = null);

public sealed class TechnologyRegistry
{
    private readonly Dictionary<string, Technology> byName = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyList<Technology> Entries { get; }

    public TechnologyRegistry(IEnumerable<Technology> entries)
    {
        Entries = entries.ToImmutableArray();
        foreach (var entry in Entries)
        {
            foreach (var name in entry.Aliases.Prepend(entry.Id))
            {
                ArgumentException.ThrowIfNullOrWhiteSpace(name);
                if (!byName.TryAdd(name, entry))
                {
                    throw new ArgumentException($"Duplicate technology ID or alias '{name}'.", nameof(entries));
                }
            }
        }
    }

    public Technology? Find(string idOrAlias) => byName.GetValueOrDefault(idOrAlias);

    public static TechnologyRegistry BuiltIn { get; } = new([
        new Technology(CppProject.Id, "C/C++", ["c++", "msvc", "cl.exe", "clang", "gcc"],
            ["Visual Studio Installer", "LLVM", "MSYS2", "PATH", "VCToolsInstallDir", "MSYSTEM"],
            ["*.vcxproj", "CMakePresets.json", "CMakeLists.txt", "vcpkg.json", "*.c", "*.cpp", "*.cc", "*.cxx"],
            TechnologyCapabilities.InstallationDiscovery | TechnologyCapabilities.ProjectRecognition),
        new Technology(
            Id: ComposerProject.Id,
            DisplayName: "Composer",
            Aliases: ["composer.exe", "composer.bat", "composer.cmd", "composer.phar"],
            DiscoveryHints: ["PATH", @"ProgramData\ComposerSetup\bin", @"LocalAppData\ComposerSetup\bin"],
            ProjectMarkers: ["composer.json", "composer.lock", "vendor/composer/installed.json"],
            Capabilities: TechnologyCapabilities.InstallationDiscovery | TechnologyCapabilities.ProjectRecognition),
        new Technology(
            Id: PhpVersion.Id,
            DisplayName: "PHP CLI",
            Aliases: ["php.exe", "php-cli"],
            DiscoveryHints: ["PATH", @"C:\php", "ZIP roots", "Laravel Herd", "PHPRC", "PHP_INI_SCAN_DIR"],
            ProjectMarkers: ["composer.json", "*.php", "herd.yml"],
            Capabilities: TechnologyCapabilities.InstallationDiscovery | TechnologyCapabilities.ProjectRecognition),
        new Technology(
            Id: FlutterProject.Id,
            DisplayName: "Flutter",
            Aliases: ["flutter.bat", "fvm"],
            DiscoveryHints: ["PATH", "FLUTTER_ROOT", "FLUTTER_HOME", "FVM_CACHE_PATH"],
            ProjectMarkers: ["pubspec.yaml", ".fvmrc", ".metadata"],
            Capabilities: TechnologyCapabilities.InstallationDiscovery | TechnologyCapabilities.ProjectRecognition),
        new Technology(
            Id: DartProject.Id,
            DisplayName: "Dart",
            Aliases: ["dart.exe", "dart.bat"],
            DiscoveryHints: ["PATH", "DART_SDK", "DART_HOME", "ChocolateyInstall", "FLUTTER_ROOT", "FVM_CACHE_PATH"],
            ProjectMarkers: ["pubspec.yaml"],
            Capabilities: TechnologyCapabilities.InstallationDiscovery | TechnologyCapabilities.ProjectRecognition),
        new Technology(
            Id: RustVersion.Id,
            DisplayName: "Rust",
            Aliases: ["rustc", "rustc.exe", "cargo", "cargo.exe", "rustup"],
            DiscoveryHints: ["PATH", "CARGO_HOME", "RUSTUP_HOME", "RUSTUP_TOOLCHAIN"],
            ProjectMarkers: ["Cargo.toml", "Cargo.lock", "rust-toolchain", "rust-toolchain.toml"],
            Capabilities: TechnologyCapabilities.InstallationDiscovery | TechnologyCapabilities.ProjectRecognition),
        new Technology(
            Id: GoVersion.Id,
            DisplayName: "Go",
            Aliases: ["go.exe", "golang"],
            DiscoveryHints: ["Program Files/Go", "GOROOT", "PATH", "sdk", "GOENV", "GOTOOLCHAIN", "GOWORK"],
            ProjectMarkers: ["go.mod", "go.work", "go.sum", "vendor/modules.txt"],
            Capabilities: TechnologyCapabilities.InstallationDiscovery | TechnologyCapabilities.ProjectRecognition),
        new Technology(
            Id: GradleVersion.Id,
            DisplayName: "Gradle",
            Aliases: ["gradle.bat", "gradlew", "gradlew.bat"],
            DiscoveryHints: ["GRADLE_HOME", "PATH", "GRADLE_USER_HOME", ".gradle/wrapper/dists"],
            ProjectMarkers: ["settings.gradle", "settings.gradle.kts", "build.gradle", "build.gradle.kts",
                "gradle/wrapper/gradle-wrapper.properties", "gradle.properties", "gradle.lockfile", ".sdkmanrc"],
            Capabilities: TechnologyCapabilities.InstallationDiscovery | TechnologyCapabilities.ProjectRecognition),
        new Technology(
            Id: MavenVersion.TechnologyId,
            DisplayName: "Maven",
            Aliases: ["mvn", "mvn.cmd", "apache-maven"],
            DiscoveryHints: ["MAVEN_HOME", "M2_HOME", "PATH", ".m2/wrapper/dists"],
            ProjectMarkers: ["pom.xml", ".mvn/wrapper/maven-wrapper.properties", ".sdkmanrc"],
            Capabilities: TechnologyCapabilities.InstallationDiscovery | TechnologyCapabilities.ProjectRecognition),
        new Technology(
            Id: "java",
            DisplayName: "Java",
            Aliases: ["jdk", "jre"],
            DiscoveryHints: ["JAVA_HOME", "PATH", "Java", "Eclipse Adoptium", "javapath"],
            ProjectMarkers: ["module-info.java", "src/main/java", ".sdkmanrc", "pom.xml", "build.gradle", "build.gradle.kts", "settings.gradle", "settings.gradle.kts"],
            Capabilities: TechnologyCapabilities.InstallationDiscovery | TechnologyCapabilities.ProjectRecognition),
        new Technology(
            Id: "python",
            DisplayName: "Python",
            Aliases: ["python3", "cpython"],
            DiscoveryHints: ["python.exe", "PATH", "VIRTUAL_ENV", "pyvenv.cfg", "PEP 514"],
            ProjectMarkers: ["pyproject.toml", "requirements.txt", "requirements-lock.txt"],
            Capabilities: TechnologyCapabilities.InstallationDiscovery | TechnologyCapabilities.ProjectRecognition),
        new Technology(
            Id: "nodejs",
            DisplayName: "Node.js",
            Aliases: ["node", "node.js"],
            DiscoveryHints: ["node.exe", "NVM_HOME", "NVM_SYMLINK", "PATH"],
            ProjectMarkers: ["package.json", "package-lock.json", ".nvmrc", ".node-version", "pnpm-workspace.yaml"],
            Capabilities: TechnologyCapabilities.InstallationDiscovery | TechnologyCapabilities.ProjectRecognition),
        new Technology(
            Id: "dotnet-sdk",
            DisplayName: ".NET SDK",
            Aliases: ["dotnet"],
            DiscoveryHints: ["dotnet"],
            ProjectMarkers: ["global.json", "*.csproj", "*.fsproj", "*.vbproj", "packages.lock.json"],
            Capabilities: TechnologyCapabilities.InstallationDiscovery | TechnologyCapabilities.ProjectRecognition),
        new Technology(
            Id: "dotnet-runtime",
            DisplayName: ".NET Runtime",
            Aliases: ["dotnet-runtime-core"],
            DiscoveryHints: ["dotnet"],
            ProjectMarkers: [],
            Capabilities: TechnologyCapabilities.InstallationDiscovery)
    ]);
}
