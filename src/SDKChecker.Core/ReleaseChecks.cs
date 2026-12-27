using System.Text.RegularExpressions;

namespace SDKChecker.Core;

public sealed record ReleaseKey(string Source, string Name, string Channel = "stable");
public sealed record ReleaseCache(ReleaseKey Key, IReadOnlyList<string> Versions, DateTimeOffset CheckedAt);
public sealed record UpdateRow(ReleaseKey Key, string Location, string? Installed, string? Rule,
    VersionVerdict Verdict, string Origin, DateTimeOffset? CheckedAt)
{
    public InstallationId? Target { get; init; }
    public string? ProjectPath { get; init; }
    public string? Impact { get; init; }
}
public sealed record ReleaseReport(IReadOnlyList<ReleaseCache> Cache, IReadOnlyList<UpdateRow> Rows);

public interface IReleaseSource
{
    Task<IReadOnlyList<string>> FetchAsync(ReleaseKey key, CancellationToken token);
}

public sealed class ReleaseChecks(IReleaseSource source)
{
    public async Task<ReleaseReport> CheckAsync(ScanSettings settings, IReadOnlyList<InstallationObservation> observations,
        IReadOnlyList<ProjectResult> projects, ReleaseReport? previous, CancellationToken token)
    {
        var cache = previous?.Cache.ToDictionary(c => c.Key) ?? [];
        var origins = new Dictionary<ReleaseKey, string>();
        var rows = new List<UpdateRow>();
        var approved = settings.PublicPackages.Split(',', StringSplitOptions.TrimEntries)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        async Task Add(ReleaseKey key, string location, string? installed, string? rule, bool permitted,
            InstallationId? target, string? projectPath, Func<string, bool?>? constraint = null, string? unsupported = null,
            FlutterInstallation? flutter = null, DartProject? owner = null, PhpProject? composerOwner = null)
        {
            token.ThrowIfCancellationRequested();
            cache.TryGetValue(key, out var entry);
            var origin = permitted ? "Disabled" : unsupported ?? "Private or unapproved";
            if (!permitted) entry = null;
            else if (settings.OnlineChecks && !origins.TryGetValue(key, out origin))
            {
                origin = "Unavailable";
                try
                {
                    var versions = await source.FetchAsync(key, token);
                    token.ThrowIfCancellationRequested();
                    if (key.Source == ComposerProject.Id ? ComposerPairs(versions).Count > 0 :
                        key.Source == FlutterProject.Id ? FlutterPairs(versions).Count > 0 :
                        ReleaseRules.Compare(key.Source, null, null, versions).LatestStable != null)
                    {
                        cache[key] = entry = new(key, versions, DateTimeOffset.UtcNow);
                        origin = "Online";
                    }
                }
                catch (Exception e) when (e is HttpRequestException or IOException or OperationCanceledException)
                {
                    token.ThrowIfCancellationRequested();
                    origin = "Offline";
                }
                origins.Add(key, origin);
            }
            if (entry != null && origin != "Online") origin += " · cached";
            IReadOnlyList<string> available = entry?.Versions ?? [];
            if (key.Source == FlutterProject.Id)
            {
                var pairs = FlutterPairs(available);
                available = pairs.Keys.ToArray();
                var known = installed != null && pairs.TryGetValue(installed, out var currentPair) &&
                    currentPair.Hash == flutter?.Revision && currentPair.Dart == flutter.DartVersion;
                constraint = v =>
                {
                    if (!pairs.TryGetValue(v, out var pair) || installed != null && !known) return null;
                    if (owner?.Flutter is not { } project) return true;
                    var allows = project.Allows(owner, v, pair.Dart);
                    return known || allows == false ? allows : null;
                };
                if (!known && installed != null) origin += " · unverified revision or Dart pair";
                if (available.OrderByDescending(DartProject.Stable).FirstOrDefault() is { } latest)
                    origin += $" · proposed Dart {pairs[latest].Dart}";
            }
            if (key.Source == ComposerProject.Id)
            {
                var pairs = ComposerPairs(available);
                available = pairs.Keys.Where(v => installed == null || PhpVersion.Stable(v) >= PhpVersion.Stable(installed)).ToArray();
                var phpVersions = observations.Where(o => o.Id.TechnologyId == PhpVersion.Id &&
                    o.Id.EnvironmentId == (target?.EnvironmentId ?? "windows")).Select(o => o.Version).Distinct().ToArray();
                var project = composerOwner?.Composer;
                var api = project?.Rules.Where(r => r.Name is "composer-plugin-api" or "composer-runtime-api" &&
                    r.Section != "config.platform").ToArray() ?? [];
                bool? SupportsPhp(string version)
                {
                    if (pairs.GetValueOrDefault(version) is not { } minimum || phpVersions.Length == 0) return null;
                    var options = phpVersions.Select(v => PhpVersion.Stable(v) is not { } actual ? (bool?)null :
                        actual < minimum ? false : composerOwner is { Require: not null } or { Dev: not null } or { Conflict: not null }
                            ? composerOwner.Allows(v!) : true).Distinct().ToArray();
                    return options is [var only] ? only : null;
                }
                constraint = v =>
                {
                    var cli = project?.Allows(v);
                    var php = SupportsPhp(v);
                    if (cli == false || php == false) return false;
                    return installed != null && cli == true && php == true && api.Length == 0 ? true : null;
                };
                if (available.OrderByDescending(PhpVersion.Stable).FirstOrDefault() is { } latest)
                {
                    rule = $"{project?.Rule ?? "no CLI rule"} · PHP minimum {pairs[latest]?.ToString() ?? "unknown"}";
                    rule += SupportsPhp(latest) switch
                    {
                        false => " (no compatible observed PHP)", true => " (observed builds compatible)", _ => " (compatibility unknown)"
                    };
                    if (api.Length > 0) rule += $" · API compatibility unknown ({string.Join(", ", api.Select(a => a.ToString()))})";
                }
                origin += " · launcher PHP unknown";
            }
            if (key.Source == PhpVersion.Id)
            {
                available = available.Where(v => PhpVersion.Stable(v) is { } version &&
                    key.Name.StartsWith(version.ToString(2) + "-", StringComparison.Ordinal) &&
                    (installed == null || version >= PhpVersion.Stable(installed))).ToArray();
                origin += $" · Lifecycle {PhpVersion.Lifecycle(installed, DateTimeOffset.UtcNow)}";
            }
            var verdict = ReleaseRules.Compare(key.Source, installed, rule, available, constraint);
            rows.Add(new(key, location, installed, rule, verdict, origin, entry?.CheckedAt)
            {
                Target = target, ProjectPath = projectPath,
                Impact = UpdateImpact.Explain(key.Source, rule, verdict.LatestStable, constraint)
            });
        }

        var links = projects.Where(p => !p.Stale).SelectMany(p => p.Matches()
                .Where(m => m.Link != null).Select(m => (Link: m.Link!, p.Project)))
            .ToLookup(p => p.Link.InstallationId, p => p.Project);
        var cppLinks = projects.Where(p => !p.Stale && p.Project.Cpp != null)
            .SelectMany(p => p.Project.Cpp!.Configurations.Zip(p.AdditionalCppMatches.Prepend(p.Match)))
            .Where(pair => pair.Second.Link != null)
            .ToLookup(pair => (pair.Second.Link!.InstallationId, pair.Second.Link.ProjectPath), pair => pair.First);
        var inventory = Inventory.FromObservations(observations);
        var now = DateTimeOffset.UtcNow;
        var phpBuilds = inventory.Where(i => i.Id.TechnologyId == PhpVersion.Id)
            .ToDictionary(i => i.Id, i => PhpVersion.Build(i, now));
        foreach (var item in inventory)
        {
            var id = item.Id.TechnologyId;
            if (id is not ("dotnet-sdk" or "dotnet-runtime" or "nodejs" or "python" or "java" or CppProject.Id or ComposerProject.Id or PhpVersion.Id or FlutterProject.Id or DartProject.Id or RustVersion.Id or GoVersion.Id or GradleVersion.Id or MavenVersion.TechnologyId)) continue;
            var versions = item.Evidence.Select(e => e.Version).Distinct().ToArray();
            var location = item.Id.CanonicalLocation;
            var name = id == "dotnet-runtime" ? item.Evidence[0].ComponentName ?? id : id;
            var current = versions.Length == 1 ? versions[0] : null;
            var linked = links[item.Id].DistinctBy(p => p.ProjectPath).ToArray();
            if (id == CppProject.Id)
            {
                var build = item.Evidence.Select(e => e.Cpp).Distinct().ToArray() is [CppInstallation single] ? single : null;
                var channel = item.Id.EnvironmentId == "windows" && CppProject.Stable(current) ? build?.Channel : null;
                foreach (var project in linked.DefaultIfEmpty())
                {
                    var configs = project == null ? [] : cppLinks[(item.Id, project.ProjectPath)].ToArray();
                    var rule = configs.Length == 0 ? null : string.Join(" / ", configs.Select(c => c.Rule));
                    await Add(new(id, channel ?? "unsupported"), location, current, rule, channel != null,
                        item.Id, project?.ProjectPath, _ => project == null ? true :
                            configs.Length == 0 || build == null ? null : configs.All(c => c.Allows(build) == true),
                        $"{build?.Owner ?? "Unknown owner"} · unsupported servicing or compiler build");
                }
            }
            else if (id == ComposerProject.Id)
            {
                var verified = item.Id.EnvironmentId == "windows" && PhpVersion.Stable(current) != null &&
                    item.Evidence.All(e => e.Composer?.Archive == true);
                var channel = current?.StartsWith("2.2.", StringComparison.Ordinal) == true ? "lts" : "phar";
                foreach (var project in linked.DefaultIfEmpty())
                    await Add(new(id, channel), location, current, project?.Php?.Composer?.Rule, verified,
                        item.Id, project?.ProjectPath, unsupported: "Unidentified Composer archive or launcher",
                        composerOwner: project?.Php);
            }
            else if (id == PhpVersion.Id)
            {
                var build = phpBuilds[item.Id];
                foreach (var project in linked.DefaultIfEmpty())
                {
                    var php = project?.Php;
                    await Add(new(id, build ?? "unsupported"), location, current, php?.Rule, build != null,
                        item.Id, project?.ProjectPath, php == null ? null : php.Allows,
                        "Unknown PHP ABI, conflicting evidence or unsupported branch");
                }
            }
            else if (id == FlutterProject.Id)
            {
                var flutter = item.Evidence[0].Flutter;
                var supported = item.Id.EnvironmentId == "windows" && current != null && flutter is { Stable: true } &&
                    item.Evidence.All(e => e.Architecture == "x64" && e.Flutter is { Stable: true } f &&
                        f.Revision == flutter.Revision && f.DartVersion == flutter.DartVersion);
                foreach (var project in linked.Cast<ProjectManifest?>().DefaultIfEmpty())
                {
                    var owner = project?.Dart;
                    await Add(new(id, "windows-x64"), location, current, owner == null ? null : $"{owner.Flutter?.Rule} · {owner.Rule}",
                        supported, item.Id, project?.ProjectPath, unsupported: "Unsupported Flutter channel, cache or platform",
                        flutter: flutter, owner: owner);
                }
            }
            else if (id == DartProject.Id)
            {
                linked = linked.Where(p => p.Dart?.Flutter == null).ToArray();
                var standalone = item.Evidence.All(e => e.Dart is { FlutterHome: null });
                var arch = item.Evidence.Select(e => e.Architecture).Distinct().ToArray() is [var platform] ? platform : null;
                var supported = item.Id.EnvironmentId == "windows" && standalone && DartProject.Architecture(arch) && DartProject.Stable(current) != null;
                foreach (var project in linked.Cast<ProjectManifest?>().DefaultIfEmpty())
                {
                    var dart = project?.Dart;
                    await Add(new(id, supported ? arch! : "unsupported"), location, current, dart?.Rule, supported,
                        item.Id, project?.ProjectPath, dart == null ? null : dart.Allows,
                        standalone ? "Unsupported Dart channel or architecture" : "Bundled Dart · review through Flutter only");
                }
            }
            else if (id == RustVersion.Id)
            {
                var host = item.Evidence.Select(e => e.Architecture).Distinct().ToArray() is [var triple] ? triple : null;
                var supported = RustVersion.Hosts.Contains(host) && item.Evidence.All(e =>
                    e.Rust?.Channel == "stable" || RustVersion.Parse(e.Rust?.Channel) != null);
                foreach (var project in linked.Cast<ProjectManifest?>().DefaultIfEmpty())
                {
                    var rust = project?.Rust;
                    await Add(new(id, supported ? host! : "unsupported"), location, current, rust?.Rule, supported,
                        item.Id, project?.ProjectPath, rust == null ? null : rust.Allows, "Unsupported Rust channel or host");
                }
            }
            else if (id == GoVersion.Id)
            {
                var arch = item.Evidence.Select(e => e.Architecture).Distinct().ToArray() is [var single] ? single : null;
                var supported = GoVersion.Stable(current) && arch != null && GoVersion.Supported(arch);
                foreach (var project in linked.Cast<ProjectManifest?>().DefaultIfEmpty())
                {
                    var go = project?.Go;
                    await Add(new(id, supported ? arch! : "unsupported"), location, current, go?.Rule, supported,
                        item.Id, project?.ProjectPath, go == null ? null : go.Allows, "Unsupported Go architecture or channel");
                }
            }
            else if (id == GradleVersion.Id)
            {
                var supported = GradleVersion.Stable(current) != null;
                foreach (var project in linked.Cast<ProjectManifest?>().DefaultIfEmpty())
                {
                    var gradle = project?.Gradle;
                    await Add(supported ? GradleVersion.Current : new(GradleVersion.Id, "unsupported"),
                        location, current, gradle?.Rule, supported, item.Id, project?.ProjectPath,
                        gradle == null ? null : gradle.Allows, "Unsupported Gradle release channel");
                }
            }
            else if (id == MavenVersion.TechnologyId)
            {
                var supported = MavenVersion.Stable(current)?.Major == 3;
                var key = supported ? MavenVersion.Stable3 : new(MavenVersion.ReleaseSource, "unsupported");
                foreach (var project in linked.Cast<ProjectManifest?>().DefaultIfEmpty())
                {
                    var maven = project?.Maven;
                    await Add(key, location, current, maven?.VersionRule, supported, item.Id, project?.ProjectPath,
                        maven == null ? null : maven.Allows, "Unsupported Maven release channel");
                }
            }
            else if (id == "java")
            {
                var channel = JavaReleaseChannel.From(item);
                var key = channel?.Key ?? new(JavaReleaseChannel.Source, "unsupported");
                var vendor = item.Evidence.Select(e => e.Java?.Vendor).Distinct().ToArray() is [var observed] ? observed : null;
                foreach (var project in linked.Cast<ProjectManifest?>().DefaultIfEmpty())
                {
                    if (project?.Gradle is { } gradle && (gradle.Compilers.Count > 0 ||
                        StringComparer.OrdinalIgnoreCase.Equals(gradle.JavaHome, location)))
                    {
                        var run = StringComparer.OrdinalIgnoreCase.Equals(gradle.JavaHome, location);
                        var compile = !gradle.UnknownCompiler && gradle.Compilers is [var requested] && requested == JavaVersion.Parse(current)?.Feature;
                        await Add(key, location, current, gradle.Rule, channel != null, item.Id, project.ProjectPath, v =>
                        {
                            var j = JavaVersion.Parse(v)?.Feature;
                            if (compile && j != gradle.Compilers.Single()) return false;
                            var checks = new List<bool?>();
                            if (run) checks.Add(GradleVersion.Supports(gradle.WrapperVersion, j, false));
                            if (compile) checks.Add(GradleVersion.Supports(gradle.WrapperVersion, j, true));
                            return checks.Contains(false) ? false : AllRules(checks);
                        }, "Unsupported Java release channel");
                        continue;
                    }
                    var pin = project?.Maven?.JdkRequests.Count > 0 ? null : project?.Java?.SupportedPin;
                    await Add(key, location, current, pin?.Literal, channel != null, item.Id, project?.ProjectPath,
                        pin == null ? null : v => pin.Allows(v, vendor), unsupported: "Unsupported Java release channel");
                }
            }
            else if (id == "nodejs" && linked.Length > 0)
            {
                foreach (var project in linked)
                {
                    var rules = project.Node!.Requirements.Select(r => r.Rule).ToArray();
                    await Add(new(id, id), location, current, string.Join(" & ", rules),
                        true, item.Id, project.ProjectPath, v => AllRules(rules.Select(r => ReleaseRules.Allowed(id, r, v))));
                }
            }
            else if (id == "dotnet-sdk" && linked.Length > 0)
            {
                foreach (var project in linked)
                {
                    var sdk = project.Sdk!;
                    await Add(new(id, id), location, current,
                        $"{sdk.Version} · {sdk.RollForward ?? "patch"}", true, item.Id, project.ProjectPath, v =>
                        {
                            var match = DotNetSdkMatcher.Match(project, item.Id.EnvironmentId,
                                [item.Evidence[0] with { Version = v }], token);
                            return match.Status switch
                            {
                                SdkMatchStatus.Inferred => true,
                                SdkMatchStatus.Unavailable => false,
                                _ => null
                            };
                        });
                }
            }
            else if (id == "python" && linked.Length > 0)
            {
                foreach (var project in linked)
                    await Add(new(id, id), name + " · " + location, current, null, true, item.Id, project.ProjectPath);
            }
            else
                await Add(new(id, id), name + " · " + location, current, null, true, item.Id, null);
        }

        foreach (var result in projects.Where(p => !p.Stale))
        {
            var project = result.Project;
            if (project.Cpp != null) continue;
            if (project.Php is { } php)
            {
                if (php.Composer is { } composer && result.ComposerMatch is { Link: null } match)
                {
                    var channels = observations.Where(o => match.Candidates.Contains(o.Id) && o.Version != null)
                        .Select(o => o.Version!.StartsWith("2.2.", StringComparison.Ordinal) ? "lts" : "phar").Distinct().ToArray();
                    if (channels.Length == 0) channels = ["phar"];
                    foreach (var channel in channels)
                        await Add(new(ComposerProject.Id, channel), project.ProjectPath, null, composer.Rule, true,
                            null, project.ProjectPath, composerOwner: php);
                }
                if (result.Match.Link == null)
                {
                    var profiles = phpBuilds.Where(p => result.Match.Candidates.Count == 0 ||
                        result.Match.Candidates.Contains(p.Key)).Select(p => p.Value).Distinct().ToArray();
                    var build = profiles is [var only] ? only : null;
                    await Add(new(PhpVersion.Id, build ?? "unresolved"), project.ProjectPath, null, php.Rule,
                        build != null, null, project.ProjectPath, v => php.Allows(v) == false ? false : null,
                        "Unresolved PHP selection");
                }
                continue;
            }
            if (project.Dart is { } dart)
            {
                if (result.Match.Link == null)
                {
                    if (dart.Flutter is { } flutter)
                    {
                        await Add(new(FlutterProject.Id, "windows-x64"), project.ProjectPath, null, $"{flutter.Rule} · {dart.Rule}",
                            result.Match.Candidates.Count == 0 && !flutter.Uncertain && observations.Any(o =>
                                o.Id.EnvironmentId == "windows" && o.Flutter is { Stable: true } && o.Architecture == "x64"),
                            null, project.ProjectPath,
                            unsupported: "Unresolved Flutter selection", owner: dart);
                        continue;
                    }
                    var platforms = observations.Where(o => o.Id.EnvironmentId == "windows" && o.Id.TechnologyId == DartProject.Id &&
                        o.Dart is { FlutterHome: null } && DartProject.Stable(o.Version) != null)
                        .Select(o => o.Architecture).Distinct().ToArray();
                    var arch = !dart.BundleOnly && platforms is [var only] && DartProject.Architecture(only) ? only : null;
                    // A rejected rule is meaningful even without an installed match. Acceptance alone cannot establish a link.
                    await Add(new(DartProject.Id, arch ?? "unresolved"), project.ProjectPath, null, dart.Rule, arch != null,
                        null, project.ProjectPath, v => dart.Allows(v) == false ? false : null,
                        dart.BundleOnly ? "Flutter bundle required" : "Unresolved Dart SDK");
                }
                continue;
            }
            if (project.Rust is { } rust)
            {
                if (result.Match.Link == null)
                {
                    var supported = RustVersion.Hosts.Contains(rust.Host) &&
                        (rust.Choice == "stable" || RustVersion.Parse(rust.Choice) != null) &&
                        observations.Any(o => o.Rust != null && o.Architecture == rust.Host);
                    await Add(new(RustVersion.Id, supported ? rust.Host! : "unsupported"), project.ProjectPath,
                        null, rust.Rule, supported, null, project.ProjectPath, rust.Allows, "Unobserved Rust host or unsupported channel");
                }
                continue;
            }
            if (project.Go is { } go)
            {
                if (result.Match.Link == null)
                {
                    var supported = go.Architecture != null && GoVersion.Supported(go.Architecture);
                    await Add(new(GoVersion.Id, supported ? go.Architecture! : "unsupported"), project.ProjectPath,
                        null, go.Rule, supported, null, project.ProjectPath, go.Allows, "Unknown Go architecture");
                }
                continue;
            }
            if (project.Gradle is { } gradle)
            {
                if (result.Match.Link == null)
                    await Add(GradleVersion.Current, project.ProjectPath, null, gradle.Rule, true, null, project.ProjectPath, gradle.Allows);
                continue;
            }
            if (project.Maven is { } maven)
            {
                if (result.Match.Link == null && (maven.WrapperVersion ?? maven.SdkmanVersion) is { } pin)
                {
                    var supported = MavenVersion.Stable(pin)?.Major == 3;
                    await Add(supported ? MavenVersion.Stable3 : new(MavenVersion.ReleaseSource, "unsupported"),
                        project.ProjectPath, null, maven.VersionRule, supported, null, project.ProjectPath, maven.Allows,
                        "Unsupported Maven release channel");
                }
                continue;
            }
            if (project.Java != null) continue;
            var ecosystem = project.Node != null ? "npm" : project.Python != null ? "pypi" : "nuget";
            foreach (var package in project.Dependencies?.Packages ?? [])
            {
                var name = package.Name.ToLowerInvariant();
                var permitted = approved.Contains($"{ecosystem}:{name}") &&
                    Regex.IsMatch(name, @"\A[a-z0-9][a-z0-9._-]{0,213}\z") &&
                    !package.Private && package.Declared is { } declaration &&
                    !declaration.Contains("external or unsupported", StringComparison.Ordinal);
                await Add(new(ecosystem, name), project.ProjectPath, package.Observed, package.Declared, permitted,
                    null, project.ProjectPath);
            }
        }
        return new(cache.Values.ToArray(), rows);
    }

    private static Dictionary<string, Version?> ComposerPairs(IEnumerable<string> versions) =>
        versions.Distinct().Select(s => s.Split('|')).Where(p => p.Length is 1 or 2 &&
            PhpVersion.Stable(p[0]) != null && (p.Length == 1 || PhpVersion.Stable(p[1]) != null))
            .GroupBy(p => p[0]).Where(g => g.Count() == 1)
            .ToDictionary(g => g.Key, g => PhpVersion.Stable(g.First().ElementAtOrDefault(1)));

    // Keep archive triples in the existing string-based release cache. Reject conflicting pairs.
    private static Dictionary<string, (string Dart, string Hash)> FlutterPairs(IEnumerable<string> versions) =>
        versions.Distinct().Select(s => s.Split('|')).Where(p => p.Length == 3 &&
            DartProject.Stable(p[0]) != null && DartProject.Stable(p[1]) != null && FlutterProject.Revision(p[2]))
            .GroupBy(p => p[0]).Where(g => g.Count() == 1).ToDictionary(g => g.Key, g => (g.First()[1], g.First()[2]));

    private static bool? AllRules(IEnumerable<bool?> rules)
    {
        var values = rules.ToArray();
        return values.Contains(null) ? null : values.All(v => v == true);
    }
}
