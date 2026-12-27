using SDKChecker.Core;

namespace SDKChecker.Desktop;

public sealed record ResultCard(string Title, string Details)
{
    public WinGetTarget? PreviewTarget { get; init; }
    public bool CanPreview => PreviewTarget != null;
}

public sealed class ScanView : System.ComponentModel.INotifyPropertyChanged
{
    public string Summary { get; }
    public string LastScan { get; }
    public string InstalledHeading { get; }
    public string ProjectsHeading { get; }
    public IReadOnlyList<ResultCard> Installed { get; }
    public IReadOnlyList<ResultCard> Projects { get; }
    public IReadOnlyList<ResultCard> Updates { get; }
    public string UpdatesHeading => Updates.Count == 0 ? "Refresh to compare versions. Online checks are in Settings." :
        $"Latest stable impact · {Updates.Count} targets · real updates disabled";
    public IReadOnlyList<ResultCard> Dependencies { get; }
    public string DependenciesHeading => Dependencies.Count == 0 ? "Refresh to inspect project dependencies." :
        $"Local evidence · {FilteredDependencies.Count} of {Dependencies.Count} cards";
    public IReadOnlyList<ResultCard> FilteredDependencies { get; private set; }
    private string dependencyFilter = "";
    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
    public string DependencyFilter
    {
        get => dependencyFilter;
        set
        {
            dependencyFilter = value;
            var query = value.Trim();
            FilteredDependencies = query.Length == 0 ? Dependencies : Dependencies.Where(card =>
                card.Title.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                card.Details.Contains(query, StringComparison.OrdinalIgnoreCase)).ToArray();
            PropertyChanged?.Invoke(this, new(nameof(FilteredDependencies)));
            PropertyChanged?.Invoke(this, new(nameof(DependenciesHeading)));
        }
    }
    public IReadOnlyList<ResultCard> Warnings { get; }

    public ScanView(ScanSnapshot? snapshot, IReadOnlyList<WinGetTarget>? targets = null)
    {
        var inventory = Inventory.FromObservations(snapshot?.Observations ?? []);
        var results = snapshot?.Desktop?.Projects ?? [];
        var links = snapshot?.Desktop == null
            ? (snapshot?.ProjectLinks ?? []).ToLookup(l => l.InstallationId,
                l => new ProjectUse(l.ProjectPath, "Inferred", l.Evidence))
            : UpdateImpact.Reverse(results);
        Updates = UpdateCards(snapshot?.Desktop?.Releases?.Rows ?? [], links,
            inventory.ToDictionary(i => i.Id), targets ?? []).ToArray();
        var sdkCount = inventory.Count(i => i.Id.TechnologyId == "dotnet-sdk");
        var versions = inventory.ToDictionary(i => i.Id, i => i.Evidence[0].Version);
        var pythonCount = inventory.Count(i => i.Id.TechnologyId == "python");
        var nodeCount = inventory.Count(i => i.Id.TechnologyId == "nodejs");
        var javaCount = inventory.Count(i => i.Id.TechnologyId == "java");
        var cppCount = inventory.Count(i => i.Id.TechnologyId == CppProject.Id);
        var composerCount = inventory.Count(i => i.Id.TechnologyId == ComposerProject.Id);
        var phpCount = inventory.Count(i => i.Id.TechnologyId == PhpVersion.Id);
        var flutterCount = inventory.Count(i => i.Id.TechnologyId == FlutterProject.Id);
        var dartCount = inventory.Count(i => i.Id.TechnologyId == DartProject.Id);
        var rustCount = inventory.Count(i => i.Id.TechnologyId == RustVersion.Id);
        var goCount = inventory.Count(i => i.Id.TechnologyId == GoVersion.Id);
        var gradleCount = inventory.Count(i => i.Id.TechnologyId == GradleVersion.Id);
        var mavenCount = inventory.Count(i => i.Id.TechnologyId == MavenVersion.TechnologyId);
        var settings = snapshot?.Desktop?.Settings;
        var pins = settings?.Pins.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var scope = settings == null ? snapshot?.Desktop?.Folder ?? "Inventory only" :
            settings.AllFixed ? "Fixed drives and selected locations" : $"{settings.Roots.Count} folders · {settings.Pins.Count} pins";
        var stale = results.Count(r => r.Stale);
        var skipped = snapshot?.Desktop?.Skipped ?? [];
        Summary = snapshot == null ? "Choose Refresh to discover Windows .NET, Node.js, Python, Java, Gradle, Dart, Flutter, PHP, Composer, C/C++, Rust, Go and Maven installations." :
            string.Join(" · ", new[] {
                $"{sdkCount} SDKs", $"{inventory.Count(i => i.Id.TechnologyId == "dotnet-runtime")} runtimes",
                nodeCount > 0 ? $"{nodeCount} Node.js" : null, pythonCount > 0 ? $"{pythonCount} Python" : null,
                javaCount > 0 ? $"{javaCount} Java" : null, mavenCount > 0 ? $"{mavenCount} Maven" : null,
                gradleCount > 0 ? $"{gradleCount} Gradle" : null, goCount > 0 ? $"{goCount} Go" : null,
                rustCount > 0 ? $"{rustCount} Rust" : null, dartCount > 0 ? $"{dartCount} Dart" : null,
                cppCount > 0 ? $"{cppCount} C/C++" : null,
                composerCount > 0 ? $"{composerCount} Composer" : null,
                phpCount > 0 ? $"{phpCount} PHP" : null,
                flutterCount > 0 ? $"{flutterCount} Flutter" : null, $"{results.Count - stale} projects"
            }.OfType<string>());
        LastScan = snapshot == null ? "No successful scan yet" :
            $"Last scan   {snapshot.CompletedAt.ToLocalTime():G}\n{stale} stale · {skipped.Count} skipped · {scope}";
        InstalledHeading = inventory.Count > 0 ? "Windows installations" :
            snapshot == null ? "Refresh to list SDKs, runtimes, Node.js, Python, Java, Gradle, Dart, Flutter, PHP, Composer, C/C++, Rust, Go and Maven." : "No SDKs, runtimes, Node.js, Python, Java, Gradle, Dart, Flutter, PHP, Composer, C/C++, Rust, Go or Maven found.";
        ProjectsHeading = results.Count > 0 ? "Project requirements" :
            snapshot?.Desktop?.Folder == null && settings == null ? "Choose a folder, then Refresh to inspect its project files." :
            "No .csproj, .fsproj, .vbproj, package.json, pyproject.toml, requirements.txt, pom.xml, Gradle scripts, Cargo.toml, pubspec.yaml, composer.json, PHP sources, go.mod, go.work, C/C++ markers or Java sources in scope.";
        Installed = inventory.Select(i =>
        {
            var evidence = i.Evidence.Select(e => i.Id.TechnologyId is MavenVersion.TechnologyId or GradleVersion.Id
                ? $"Observed {(i.Id.TechnologyId == GradleVersion.Id ? "Gradle" : "Maven")} {e.Version} · {e.Source}\n{e.ObservedLocation}"
                : $"{e.Version} · {e.Architecture ?? "Unknown architecture"} · {e.Source}\n{e.ObservedLocation}");
            if (i.Evidence[0].Cpp is { } compiler)
                evidence = evidence.Prepend($"{compiler.Owner} · {compiler.System} · host {compiler.Host} · target {compiler.Target}" +
                    (compiler.Family == "MSVC" ? $" · VS {compiler.InstanceVersion ?? "unknown"} · {compiler.Toolset} toolset {compiler.ToolsetVersion}" : ""));
            if (i.Id.TechnologyId == ComposerProject.Id)
                evidence = i.Evidence.Select(e => $"{e.Source} · " +
                    (e.Version == null ? "unknown version" : $"stable PHAR SHA-256 match · {e.Version}") +
                    $"\n{e.ObservedLocation}").Prepend("Launcher PHP unknown");
            if (i.Evidence[0].Php != null)
            {
                var lines = new List<string> { $"Lifecycle · {PhpVersion.Lifecycle(i.Evidence[0].Version, DateTimeOffset.UtcNow)}" };
                foreach (var build in i.Evidence.Select(e => e.Php).OfType<PhpInstallation>())
                {
                    lines.Add($"Thread safety · {build.ThreadSafety ?? "unknown"} · Build ABI · {build.Compiler ?? "unknown"}");
                    lines.AddRange(build.Hints.Select(h => $"Configuration hint · {h}"));
                    lines.AddRange(build.Directives.Select(d => $"INI declaration · {d}"));
                    lines.AddRange(build.Dlls.Select(d => $"File only · {d}"));
                }
                lines.Add("Loaded extensions and web runtime unknown");
                evidence = lines.Distinct().Concat(evidence);
            }
            if (i.Evidence[0].Flutter is { } flutter)
                evidence = evidence.Prepend($"Channel · {flutter.Channel ?? "unknown"} · revision {flutter.Revision ?? "unknown"}" +
                    $"\nBundled Dart {flutter.DartVersion} · {flutter.Bundle?.CanonicalLocation ?? "unverified"}" +
                    (flutter.Stable ? "" : " · uncertain cache or channel"));
            if (i.Evidence[0].Dart is { } dart)
                evidence = evidence.Prepend(dart.FlutterHome == null ? "Standalone Dart" :
                    $"Bundled with Flutter{(dart.Fvm ? " (FVM)" : "")} · {dart.FlutterHome}");
            if (i.Evidence[0].Rust is { } rust)
                evidence = evidence.Prepend($"Channel · {rust.Channel ?? "unknown"} · commit {rust.Commit ?? "unknown"} · Cargo {(rust.Cargo ? "observed" : "unverified")} · compiler {i.Evidence[0].Version ?? "unknown"}");
            if (i.Evidence[0].Java is { } java)
                evidence = evidence.Prepend($"Vendor · {java.Vendor ?? "Unknown"}\nJVM · {java.Jvm ?? "Unknown"}");
            var linked = links[i.Id].Select(l => l.Confidence == "Unresolved"
                ? $"Unresolved candidate · {l.Path}\n{l.Evidence}"
                : $"{l.Confidence} project · {l.Path}\n{l.Evidence}")
                .DefaultIfEmpty("No linked projects or candidates in this scan.");
            return new ResultCard($"{i.Evidence[0].ComponentName ?? i.Id.TechnologyId}  {i.Evidence[0].Version}  {i.Evidence[0].Architecture}",
                string.Join("\n", new[] { $"Canonical path · {i.Id.CanonicalLocation}" }.Concat(evidence).Concat(linked)));
        }).ToArray();
        Projects = results.Select(r =>
        {
            var p = r.Project;
            var frameworks = p.TargetFrameworks.Count == 0 ? "None read" : string.Join(", ", p.TargetFrameworks);
            var confidence = UpdateImpact.Confidence(r.Match);
            var candidates = r.Match.Candidates.Select(c => $"\n{(r.Match.Link == null ? "Candidate" : confidence + " SDK")} · {c.CanonicalLocation}");
            var pinned = p.Gradle?.Files.Any(f => pins?.Contains(f) == true) == true || pins?.Contains(p.ProjectPath) == true || p.Java?.Sources.Any(s => pins?.Contains(s) == true) == true;
            var prefix = (r.Stale ? "Stale · " : "") + (pinned ? "Pinned · " : "");
            if (p.Cpp is { } cpp)
            {
                var lines = new List<string>();
                foreach (var match in r.AdditionalCppMatches.Prepend(r.Match))
                {
                    lines.Add($"Declared · {match.Evidence}");
                    foreach (var id in match.Candidates)
                        lines.Add($"{(match.Link == null ? "Candidate" : "Inferred")} · {(r.Stale ? null : versions.GetValueOrDefault(id)) ?? "unknown"} · {id.CanonicalLocation}");
                }
                lines.AddRange(cpp.Declarations.Select(d => $"Declared · {d}"));
                lines.AddRange(VcpkgObservations(p, cpp));
                return new($"{prefix}{(r.AdditionalCppMatches.Count == 0 ? confidence : "Multiple configurations")} · C/C++ · {p.ProjectPath}", string.Join("\n", lines));
            }
            if (p.Php is { } php)
            {
                var lines = new List<string> { $"Declared · {r.Match.Evidence}", $"PHP sources · {php.Sources}" };
                if (php.Platform is { } platform)
                {
                    var emulated = PhpVersion.Numeric(platform);
                    var state = emulated == null ? null : php.Allows(emulated.ToString());
                    lines.Add($"Emulated config.platform.php · {platform} · " +
                        (state == false ? "discrepancy with declared PHP" : state == true ? "within rule" : "unknown"));
                }
                foreach (var id in r.Match.Candidates)
                {
                    var version = r.Stale ? null : versions.GetValueOrDefault(id);
                    var differs = PhpVersion.Numeric(php.Platform) is { } emulated && PhpVersion.Stable(version) is { } actual && actual != emulated;
                    var arch = r.Stale ? null : inventory.FirstOrDefault(i => i.Id == id)?.Evidence[0].Architecture;
                    lines.Add($"{(r.Match.Link == null ? "Candidate" : confidence)} · {version ?? "unknown"} · {arch ?? "unknown architecture"} · {id.CanonicalLocation}" +
                        (differs ? " · differs from emulation" : ""));
                }
                lines.AddRange(php.Extensions.Select(e => $"Declared · {e} · availability unknown"));
                if (php.Composer is { } composer)
                {
                    lines.Add($"Composer CLI · {r.ComposerMatch?.Evidence ?? "unverified"}");
                    if (r.ComposerMatch is { } match)
                        lines.AddRange(match.Candidates.Select(id =>
                            $"{UpdateImpact.Confidence(match)} Composer · {(r.Stale ? null : versions.GetValueOrDefault(id)) ?? "unknown"} · {id.CanonicalLocation}"));
                    lines.AddRange(composer.Rules.Where(rule => !rule.Name.Contains('/') && rule.Name != "php" &&
                        (!rule.Name.StartsWith("ext-", StringComparison.Ordinal) || rule.Section is "conflict" or "config.platform")).Select(rule =>
                        (rule.Section == "config.platform" ? "Emulated" : "Declared") + $" · {rule}"));
                    lines.Add($"composer.lock · {composer.LockState} · installed.json · {composer.InstalledState}" +
                        (composer.DevMode is { } dev ? $" · dev mode {(dev ? "on" : "off")}" : ""));
                    if (composer.Invalid) lines.Add("Malformed Composer declarations · unresolved");
                    if (composer.Indirect) lines.Add("Custom or indirect package resolution unverified");
                    lines.AddRange(composer.Dependencies().Select(ComposerEvidence));
                }
                return new($"{prefix}{confidence} · PHP · {p.ProjectPath}", string.Join("\n", lines));
            }
            if (p.Dart is { } dart)
            {
                var lines = new List<string> { $"Declared · {dart.Name} {dart.Version} · {r.Match.Evidence}" };
                if (dart.Workspace != null) lines.Add($"Workspace · shared lock and mappings · {dart.Workspace}");
                lines.AddRange(r.Match.Candidates.Select(c =>
                    $"{(r.Match.Link == null ? "Candidate" : dart.Flutter == null ? "Inferred Dart" : "Inferred Flutter")} · {(r.Stale ? null : versions.GetValueOrDefault(c))} · {c.CanonicalLocation}"));
                if (r.BundledDart is { } bundle)
                    lines.AddRange(bundle.Candidates.Select(c =>
                        $"{(bundle.Link == null ? "Candidate" : "Observed")} bundled Dart · {(r.Stale ? null : versions.GetValueOrDefault(c))} · {c.CanonicalLocation}"));
                if (dart.Flutter != null && !r.Stale)
                    foreach (var candidate in r.Match.Candidates)
                        if (inventory.FirstOrDefault(i => i.Id == candidate)?.Evidence[0].Flutter is { } metadata)
                            lines.Add($"Observed Flutter · {metadata.Framework} · {metadata.Channel} · {metadata.Revision}" +
                                (metadata.Stable ? "" : " · unverified"));
                lines.AddRange(dart.Packages.Select(x => $"{x.Evidence} · {x.Name} · {x.Source} {x.Value} {x.LocalManifest}".TrimEnd()));
                lines.AddRange(dart.Issues);
                return new($"{prefix}{confidence} · {(dart.Flutter == null ? "Dart" : "Flutter")} · {p.ProjectPath}", string.Join("\n", lines));
            }
            if (p.Rust is { } rust)
            {
                var lines = new List<string>
                {
                    $"Declared · {rust.Package ?? "workspace or incomplete package"} · rust-version {rust.Minimum ?? "unspecified"}",
                    $"Workspace · {rust.Workspace ?? "none observed"} · lock · {rust.LockFile ?? "none observed"}",
                    $"Toolchain file · {rust.File ?? "none"} · {rust.Declared ?? "unspecified"}",
                    $"Selected · {r.Match.Evidence}",
                    "CLI +toolchain can override selection · components unverified"
                };
                lines.AddRange(candidates);
                lines.AddRange(rust.Members.Select(m => $"Workspace member · {m}"));
                lines.AddRange(rust.Issues);
                lines.AddRange(rust.Dependencies.Select(CargoEvidence));
                return new($"{prefix}{confidence} · Rust · {p.ProjectPath}", string.Join("\n", lines));
            }
            if (p.Go is { } go)
            {
                var lines = new List<string> { $"Declared · {go.Module ?? "Go workspace or incomplete module"} · {go.Declared.Description}" };
                lines.AddRange(go.Members.Select(m => $"Workspace use · {m}"));
                if (go.Workspace != null) lines.Add($"Workspace · {go.Workspace} · {go.WorkspaceRules?.Description}");
                lines.Add(r.Match.Evidence);
                lines.AddRange(r.Match.Candidates.Select(c =>
                    $"{(r.Match.Link == null ? "Candidate" : "Inferred Go")} {(!r.Stale ? versions.GetValueOrDefault(c) : null)} · {c.CanonicalLocation}"));
                lines.AddRange(go.Issues);
                if (go.Dependencies.Count > 0) lines.Add("Module selection and installation unverified");
                lines.AddRange(go.Dependencies.Select(d => $"{d.Kind} · {d.Module} {d.Version}" +
                    (d.Replacement == null ? "" : $" => {d.Replacement}")));
                return new($"{prefix}{confidence} · Go · {p.ProjectPath}", string.Join("\n", lines));
            }
            if (p.Gradle is { } gradle) return GradleCard(r, gradle, prefix, versions);
            if (p.Maven is { } maven) return MavenCard(r, maven, prefix, versions);
            if (p.Java is { } java)
            {
                var status = r.Match.Link == null ? $"Unresolved · {r.Match.Status}" : confidence;
                var lines = new List<string> { java.BuildContext ? "Java sources in build context" : "Standalone Java sources" };
                if (java.Sources.FirstOrDefault() is { } source) lines.Add($"Source evidence · {source}");
                lines.AddRange(java.Pins.Select(pin => $"Declared JDK · {pin.Literal} · {pin.Source}"));
                lines.AddRange(java.Modules.Select(m => $"Module · {m.Name} · {m.Source}"));
                lines.AddRange(java.Issues);
                lines.Add(r.Match.Evidence);
                lines.AddRange(r.Match.Candidates.Select(c =>
                    $"{(r.Match.Link == null ? "Candidate" : "Inferred JDK")} {(!r.Stale ? versions.GetValueOrDefault(c) : null)} · {c.CanonicalLocation}"));
                return new($"{prefix}{status} · Java · {p.ProjectPath}", string.Join("\n", lines));
            }
            if (p.Python is { } python)
            {
                var status = r.Match.Link == null ? $"Unresolved · {r.Match.Status}" : confidence;
                var lines = r.Match.Candidates.Select(c =>
                    $"{(r.Match.Link == null ? "Candidate" : "Interpreter")} {(!r.Stale ? versions.GetValueOrDefault(c) : null)} · {c.CanonicalLocation}");
                return new ResultCard($"{prefix}{status} · Python · {p.ProjectPath}",
                    string.Join("\n", python.Issues.Prepend(r.Match.Evidence).Concat(lines)));
            }
            if (p.Node is { } node)
            {
                var status = r.Match.Link != null ? confidence : "Unresolved · " +
                    (r.Match.Status == SdkMatchStatus.MissingPin ? "No Node.js rule" : Label(r.Match.Status));
                var lines = new List<string> { $"Package manager · {node.Manager}" };
                lines.AddRange(node.ManagerEvidence);
                if (node.Warning != null) lines.Add(node.Warning);
                if (node.Patterns.Count > 0) lines.Add($"Workspace patterns · {string.Join(", ", node.Patterns)}");
                lines.AddRange(node.Workspaces.Select(w => $"Member of · {w}"));
                lines.AddRange(node.Requirements.Select(v => $"Node.js · {v.Rule} · {v.Source}"));
                lines.Add(r.Match.Evidence);
                lines.AddRange(r.Match.Candidates.Select(c =>
                    $"{(r.Match.Link == null ? "Candidate" : confidence + " Node.js")} {(!r.Stale ? versions.GetValueOrDefault(c) : null)} · {c.CanonicalLocation}"));
                return new ResultCard($"{prefix}{status} · {node.Language} · {p.ProjectPath}", string.Join("\n", lines));
            }
            var sdkStatus = r.Match.Link == null ? $"Unresolved · {Label(r.Match.Status)}" : confidence;
            return new ResultCard($"{prefix}{sdkStatus} · {p.ProjectPath}",
                $"Target frameworks · {frameworks}\nglobal.json · {p.GlobalJsonPath ?? "None read in this folder"}\n" +
                $"SDK requirement · {p.Sdk?.Version ?? "No pin read"}\n{r.Match.Evidence}" + string.Concat(candidates));
        }).ToArray();
        Dependencies = results.SelectMany(DependencyCards).ToArray();
        FilteredDependencies = Dependencies;
        Warnings = Projects.Where((_, index) => results[index].Stale || results[index].Project.Node?.Warning != null ||
                results[index].Project.Python?.Issues.Count > 0 || results[index].Project.Java?.Issues.Count > 0 ||
                results[index].AdditionalCppMatches.Any(m => m.Link == null) ||
                results[index].ComposerMatch is { Link: null } ||
                results[index].Project.Php?.Composer?.Dependencies().Any(d => d.Status is "Conflict" or "Missing") == true ||
                results[index].Project.Php?.PlatformConflict == true ||
                results[index].Project.Dart?.Issues.Length > 0 ||
                results[index].Project.Rust?.Issues.Count > 0 ||
                results[index].Project.Go?.Issues.Count > 0 ||
                results[index].Project.Gradle?.Issues.Count > 0 || results[index].GradleCompiler is { Link: null } ||
                results[index].GradleRuntime is { Link: null } ||
                results[index].Project.Maven?.Issues.Count > 0 ||
                results[index].MavenJdkMatch is { Link: null } || results[index].Match.Link == null)
            .Concat(skipped.Select(reason => new ResultCard("Skipped", reason)))
            .ToArray();
    }

    private static ResultCard GradleCard(ProjectResult result, GradleProject gradle, string prefix, Dictionary<InstallationId, string?> versions)
    {
        var lines = gradle.Files.Select(f => $"Script · {f}").ToList();
        if (gradle.IncludedBy != null) lines.Add($"Included by · {gradle.IncludedBy}");
        lines.AddRange(gradle.Includes.Select(i => $"Declared include · {i}"));
        if (gradle.WrapperVersion != null) lines.Add($"Declared wrapper · {gradle.WrapperVersion}-{gradle.Distribution}");
        if (gradle.SdkmanHint != null) lines.Add($"SDKMAN! hint · {gradle.SdkmanHint}");
        if (gradle.JavaHome != null) lines.Add($"org.gradle.java.home · {gradle.JavaHome} · Run compatibility {Support(gradle.RuntimeFeature, false)}");
        lines.AddRange(gradle.Compilers.Select(j => $"Declared compiler JDK · {j} · Toolchain compatibility {Support(j, true)}"));
        lines.AddRange(gradle.Issues);
        if (result.Project.Java is { } java)
        {
            lines.AddRange(java.Pins.Select(pin => $"SDKMAN! Java · {pin.Literal}"));
            lines.AddRange(java.Modules.Select(module => $"Java module · {module.Name}"));
            lines.AddRange(java.Issues);
        }
        Add("Gradle", result.Match);
        if (result.GradleRuntime != null) Add("Run JVM", result.GradleRuntime);
        if (result.GradleCompiler != null) Add("Compiler JDK", result.GradleCompiler);
        return new($"{prefix}{UpdateImpact.Confidence(result.Match)} · Gradle · {result.Project.ProjectPath}", string.Join("\n", lines));

        string Support(int? j, bool compile) => GradleVersion.Supports(gradle.WrapperVersion, j, compile) switch
        {
            true => "supported", false => "incompatible", _ => "unknown"
        };

        void Add(string role, SdkMatch match)
        {
            lines.Add($"{UpdateImpact.Confidence(match)} · {role} · {match.Evidence}");
            foreach (var id in match.Candidates)
            {
                var label = result.Stale ? "Previous" : match.Link == null ? "Candidate" : "Observed";
                lines.Add($"{label} {role} {(result.Stale ? null : versions.GetValueOrDefault(id))} · {id.CanonicalLocation}");
            }
        }
    }

    private static ResultCard MavenCard(ProjectResult result, MavenProject maven, string prefix, Dictionary<InstallationId, string?> versions)
    {
        var project = result.Project;
        var lines = new List<string>();
        if (maven.WrapperVersion != null) lines.Add($"Declared wrapper distribution · {maven.WrapperVersion}");
        if (maven.SdkmanVersion != null) lines.Add($"Declared SDKMAN! Maven pin · {maven.SdkmanVersion}");
        lines.AddRange(maven.EnforcerRules.Select(rule => $"Declared Enforcer rule · {rule}"));
        lines.AddRange(maven.Modules.Select(path => $"Scanned module · {path}"));
        lines.AddRange(maven.Aggregators.Select(path => $"Module of · {path}"));
        lines.AddRange(maven.CompilerReleases.Select(release => $"Compiler output release · {release}"));
        lines.AddRange(maven.JdkRequests.Select(request =>
            $"Declared JDK toolchain · Version {request.Version ?? "unspecified"} · Vendor {request.Vendor ?? "unspecified"}"));
        lines.AddRange(maven.Issues);
        if (project.Java is { } java)
        {
            lines.AddRange(java.Pins.Select(pin => $"Declared SDKMAN! JDK · {pin.Literal} · {pin.Source}"));
            lines.AddRange(java.Modules.Select(module => $"Java module · {module.Name} · {module.Source}"));
            lines.AddRange(java.Issues);
        }
        AddMatch("Maven distribution", result.Match);
        if (result.MavenJdkMatch is { } jdk) AddMatch("JDK", jdk);
        return new($"{prefix}{UpdateImpact.Confidence(result.Match)} · Maven · {project.ProjectPath}", string.Join("\n", lines));

        void AddMatch(string role, SdkMatch match)
        {
            lines.Add($"{UpdateImpact.Confidence(match)} · {role} · {match.Evidence}");
            foreach (var id in match.Candidates)
            {
                var label = match.Link == null ? "Candidate" : result.Stale ? "Previously linked" : "Observed";
                var version = !result.Stale && versions.GetValueOrDefault(id) is { } value ? $" {value}" : "";
                lines.Add($"{label} {role}{version} · {id.CanonicalLocation}");
            }
        }
    }

    private static IEnumerable<ResultCard> UpdateCards(IReadOnlyList<UpdateRow> rows, ILookup<InstallationId, ProjectUse> links,
        Dictionary<InstallationId, Installation> inventory, IReadOnlyList<WinGetTarget> targets)
    {
        // Separate private/unchecked rows from public proposals and preserve legacy comparisons.
        foreach (var group in rows.GroupBy(r => (r.Key, r.Target, r.Verdict.LatestStable, r.Origin,
                     Location: r.Impact == null || r.Key.Source is MavenVersion.ReleaseSource or ComposerProject.Id or PhpVersion.Id or FlutterProject.Id or DartProject.Id or RustVersion.Id or GoVersion.Id or GradleVersion.Id && r.Target == null ? r.Location : null)))
        {
            var first = group.First();
            var key = first.Key;
            var lines = new List<string>();
            var uses = first.Target == null ? [] : links[first.Target].ToArray();
            var confidence = uses.Where(u => u.Confidence != "Unresolved")
                .GroupBy(u => u.Path, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.Any(u => u.Confidence == "Confirmed") ? "Confirmed" : "Inferred", StringComparer.OrdinalIgnoreCase);
            var installation = first.Target == null ? null : inventory.GetValueOrDefault(first.Target);
            var preview = UpdatePreview.Evaluate(first, installation, targets);
            if (preview.Target != null && group.Any(r => r.Installed != first.Installed || r.Impact == null))
                preview = new(null, "Conflicting evidence. Refresh before reviewing this installation.");
            if (preview.Target != null) lines.Add(preview.Guidance);
            else if (first.Target != null) lines.Add($"{first.Target.EnvironmentId} · {first.Location}");
            var count = group.Count(r => r.ProjectPath != null);
            if (count > 0) lines.Add($"Affected projects · {count}");
            foreach (var row in group)
            {
                var v = row.Verdict;
                if (row.ProjectPath is { } path)
                {
                    var label = row.Target == null && key.Source is not (MavenVersion.ReleaseSource or ComposerProject.Id or PhpVersion.Id or FlutterProject.Id or DartProject.Id or RustVersion.Id or GoVersion.Id or GradleVersion.Id) ? "Package" : confidence.GetValueOrDefault(path, "Unresolved");
                    lines.Add($"{label} · {path}");
                }
                if (row.Impact == null) lines.Add($"{row.Location}\nRefresh for project impact.");
                else if (row.ProjectPath == null) lines.Add("Unknown · no linked projects in this scan.");
                else lines.Add(row.Impact);
                var compatible = row.Rule == null ? "unknown" : v.Compatible ?? "unknown";
                var proposalLabel = key is { Source: CppProject.Id, Name: "simulated-toolset" } ? "Proposed family" : "Latest stable";
                lines.Add($"Version status · {v.Status} · Observed {row.Installed ?? "unknown"} · {proposalLabel} {v.LatestStable ?? "unknown"} · Compatible {compatible}");
                if (row.Impact == null || v.LatestStable == null)
                    lines.Add($"Rule · {row.Rule ?? "No constraint applied"}");
            }
            lines.AddRange(uses.Where(u => u.Confidence == "Unresolved")
                .Select(u => $"Unknown · Unresolved candidate · {u.Path}\n{u.Evidence}"));
            var check = first.CheckedAt?.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss zzz") ?? "Never checked";
            lines.Add($"{first.Origin} · {check}");
            var title = first.Impact == null ? first.Verdict.Status.ToString() :
                first.Verdict.LatestStable is { } proposed ? $"Impact of {proposed}" : "Impact unknown";
            if (preview.Target == null) lines.Add(preview.Guidance);
            yield return new($"{title} · {key.Source} · {key.Name}", string.Join("\n", lines))
                { PreviewTarget = preview.Target };
        }
    }

    private static IEnumerable<string> VcpkgObservations(ProjectManifest project, CppProject cpp) =>
        System.IO.Path.GetFileName(project.ProjectPath).Equals("vcpkg.json", StringComparison.OrdinalIgnoreCase)
            ? cpp.Observations.Select(o => $"Observed · {o}").DefaultIfEmpty("Local installation unverified")
            : [];

    private static string ComposerEvidence(ComposerDependency package) =>
        $"{package.Status} · {package.Name}" +
        string.Concat(package.Rules.Select(r => $" · declared {r.Section} {r.Value}")) +
        string.Concat(package.Locked.Select(p => $" · locked {(p.Dev ? "packages-dev" : "packages")} {p.Version}")) +
        string.Concat(package.Observed.Select(p => $" · observed {p.Version}"));

    private static string CargoEvidence(CargoDependency d) =>
        $"{d.Kind} · {d.Name} · {d.Source} · declared {d.Requirement ?? "unresolved"}" +
        (d.Locked == null ? " · resolution unknown" : $" · locked {d.Locked} · " +
            (d.Satisfies == true ? "matches rule" : d.Satisfies == false ? "outside rule" : "unresolved")) +
        " · installation unverified";

    private static IEnumerable<ResultCard> DependencyCards(ProjectResult result)
    {
        var p = result.Project;
        if (p.Cpp is { } cpp)
        {
            if (System.IO.Path.GetFileName(p.ProjectPath).Equals("vcpkg.json", StringComparison.OrdinalIgnoreCase))
                yield return new($"{(result.Stale ? "Stale · " : "")}vcpkg · {p.ProjectPath}",
                    string.Join("\n", cpp.Declarations.Select(d => $"Declared · {d}").Concat(VcpkgObservations(p, cpp))));
            yield break;
        }
        if (p.Php is { } php)
        {
            if (php.Composer is { } composer)
                foreach (var package in composer.Dependencies())
                    yield return new($"{(result.Stale ? "Stale · " : "")}{package.Status} · {package.Name}",
                        $"Composer · {p.ProjectPath}\n{ComposerEvidence(package)}");
            foreach (var extension in php.Extensions)
                yield return new($"{(result.Stale ? "Stale · " : "")}Unverified · {extension}",
                    $"PHP · {p.ProjectPath}\nDeclared extension · availability unknown");
            yield break;
        }
        if (p.Dart is { } dart)
        {
            foreach (var x in dart.Packages)
                yield return new($"{(result.Stale ? "Stale · " : "")}{x.Name} · {x.Source}", $"Dart · {p.ProjectPath}\n{x.Evidence} · {x.Value} {x.LocalManifest}".TrimEnd());
            yield break;
        }
        if (p.Rust is { } rust)
        {
            foreach (var d in rust.Dependencies)
                yield return new($"{(result.Stale ? "Stale · " : "")}Unverified · {d.Name}",
                    $"Rust · {p.ProjectPath}\n{CargoEvidence(d)}");
            yield break;
        }
        if (p.Go is { } go)
        {
            var stale = result.Stale ? "Stale · " : "";
            foreach (var dependency in go.Dependencies)
                yield return new($"{stale}Unverified · {dependency.Module}",
                    $"Go · {p.ProjectPath}\n{dependency.Kind} · {dependency.Version ?? "all versions"}" +
                    (dependency.Replacement == null ? "" : $" => {dependency.Replacement}") +
                    "\nSelected and installed versions unknown");
            if (go.Dependencies.Count == 0) yield return new($"{stale}Go · {p.ProjectPath}", "No supported dependency evidence read.");
            yield break;
        }
        if (p.Gradle is { } gradle)
        {
            var stale = result.Stale ? "Stale · " : "";
            foreach (var dependency in gradle.Dependencies)
                yield return new($"{stale}Unverified · {dependency.Module ?? "unknown dependency"}",
                    $"Gradle · {p.ProjectPath}\nConfiguration · {dependency.Configuration}\n" +
                    $"{(dependency.Locked ? "Locked" : "Declared")} version · {dependency.Version ?? "unknown"}\nObserved version · unknown");
            if (p.Java == null)
            {
                if (gradle.Dependencies.Count == 0) yield return new($"{stale}Gradle · {p.ProjectPath}", "No supported dependency evidence read.");
                yield break;
            }
        }
        if (p.Maven is { } maven)
        {
            var stale = result.Stale ? "Stale · " : "";
            foreach (var dependency in maven.Dependencies)
                yield return new($"{stale}{(dependency.Managed ? "Managed declaration" : "Unverified direct dependency")} · " +
                    $"{dependency.Group ?? "unknown group"}:{dependency.Artifact ?? "unknown artifact"}",
                    $"Maven · {p.ProjectPath}\nDeclared version · {dependency.Version ?? "unknown"}\n" +
                    $"Scope · {dependency.Scope ?? "unknown"}\nObserved version · unknown");
            if (p.Java == null)
            {
                if (maven.Dependencies.Count == 0) yield return new($"{stale}Maven · {p.ProjectPath}", "No supported dependency declarations read.");
                yield break;
            }
        }
        if (p.Java is { } java)
        {
            var stale = result.Stale ? "Stale · " : "";
            var modules = java.Modules.SelectMany(m => m.Requires.Select(edge => new ResultCard(
                $"{stale}Unverified · {edge.Name}", $"Java · {p.ProjectPath}\n{m.Name} requires " +
                (edge.Static ? "static " : "") + (edge.Transitive ? "transitive " : "") +
                $"{edge.Name}\n{m.Source}\nModule declaration only · Artifact and version unknown."))).ToArray();
            if (modules.Length == 0) yield return new($"{stale}Java · {p.ProjectPath}", "No supported Java module requirements read.");
            foreach (var module in modules) yield return module;
            yield break;
        }
        var owner = (result.Stale ? "Stale · " : "") +
            (p.Node?.Language ?? (p.Python != null ? "Python" : ".NET")) + " · " + p.ProjectPath;
        if (p.Dependencies is not { } report)
        {
            yield return new(owner, "Refresh to inspect dependencies.");
            yield break;
        }
        var lines = new List<string>();
        if (report.Frameworks.Count > 0) lines.Add("Frameworks · " + string.Join(", ", report.Frameworks));
        if (report.Packages.Count == 0) lines.Add("No supported package entries found.");
        lines.AddRange(report.Notes);
        if (lines.Count > 0) yield return new(owner, string.Join("\n", lines));
        foreach (var package in report.Packages)
            yield return new($"{(result.Stale ? "Stale · " : "")}{package.Status} · {package.Name}{(package.Framework ? " · Framework" : "")}",
                $"{owner}\nDeclared  {package.Declared ?? "—"}     Locked  {package.Locked ?? "—"}     Observed  {package.Observed ?? "—"}\n{package.Evidence}");
    }

    private static string Label(SdkMatchStatus status) => status switch
    {
        SdkMatchStatus.MissingPin => "Missing SDK pin",
        SdkMatchStatus.InvalidManifest => "Invalid manifest",
        _ => status.ToString()
    };
}
