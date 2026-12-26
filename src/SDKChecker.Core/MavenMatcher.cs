namespace SDKChecker.Core;

public static class MavenMatcher
{
    public static SdkMatch Match(ProjectManifest project, string environmentId,
        IReadOnlyList<InstallationObservation> observations, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (project.ReadError is { } error) return new(SdkMatchStatus.InvalidManifest, error, [], null);
        var maven = project.Maven!;
        var selected = maven.WrapperVersion ?? maven.SdkmanVersion;
        var installations = Inventory.FromObservations(observations.Where(o => o.Id.TechnologyId == MavenVersion.TechnologyId &&
            o.Id.EnvironmentId == environmentId));
        var candidates = installations.Where(i => maven.WrapperVersion != null
                ? i.Evidence.Any(e => e.Source == MavenVersion.WrapperCache && e.Version == selected)
                : selected != null ? i.Evidence.Any(e => e.Version == selected)
                : i.Evidence.Any(e => e.Source == MavenVersion.FirstPath))
            .ToArray();
        var ids = candidates.Select(i => i.Id).ToArray();
        if (selected != null && maven.Allows(selected) == false)
            return new(SdkMatchStatus.Unsupported, "The Maven pin conflicts with another declared pin or Enforcer rule.", ids, null);
        if (maven.UncertainSelection || selected != null && MavenVersion.Stable(selected) == null)
            return new(SdkMatchStatus.Unsupported, "Maven selection is unresolved. Check the literal wrapper and SDKMAN! declarations.", ids, null);
        if (maven.VersionRule == null)
            return new(SdkMatchStatus.MissingPin, "No declared Maven version rule. PATH is an environment observation.", ids, null);
        if (ids.Length == 0)
            return new(SdkMatchStatus.Unavailable, maven.WrapperVersion != null
                ? "Wrapper version declared. No matching extracted distribution was observed."
                : "No observed distribution corresponds to the SDKMAN! pin or first PATH command.", [], null);
        if (ids.Length > 1)
            return new(SdkMatchStatus.Ambiguous, "Multiple observed Maven distributions match the selection evidence.", ids, null);
        var version = candidates[0].Evidence.Select(e => e.Version).Distinct().ToArray();
        if (version is not [string observed] || MavenVersion.Stable(observed) == null)
            return new(SdkMatchStatus.Unsupported, "The observed Maven version is conflicting or unsupported.", ids, null);
        if (selected == null && maven.Allows(observed) == false)
            return new(SdkMatchStatus.Unavailable, "The first PATH distribution conflicts with the declared Maven rule.", ids, null);
        if (selected == null && !maven.EnforcerRules.Any(rule => MavenVersion.InRange(rule, MavenVersion.Stable(observed)!) == true))
            return new(SdkMatchStatus.Unsupported, "No supported local rule links this POM to the first PATH distribution.", ids, null);
        var evidence = maven.WrapperVersion != null ? "One observed wrapper-cache distribution matches the declared version. Wrapper activation is unverified."
            : selected != null ? "One observed distribution matches the portable SDKMAN! pin. Shell activation is unverified."
            : "The first PATH Maven distribution matches a local Enforcer rule. Project activation is unverified.";
        return new(SdkMatchStatus.Inferred, evidence, ids, new(project.ProjectPath, ids[0], evidence));
    }

    public static SdkMatch? MatchJdk(ProjectManifest project, string environmentId,
        IReadOnlyList<InstallationObservation> observations, IReadOnlyList<MavenToolchain> toolchains, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (project.Maven!.JdkRequests.Count == 0)
            return project.Java != null ? JavaMatcher.Match(project, environmentId, observations, token) : null;
        if (project.Maven.JdkRequests.Distinct().ToArray() is not [{ Unsupported: false } request] ||
            (request.Version == null && request.Vendor == null))
            return new(SdkMatchStatus.Unsupported, "Unsupported or conflicting Maven JDK toolchain requests.", [], null);

        // Toolchains provides/vendor is a configuration label. Compare jdkHome by identity only.
        var configured = toolchains.Where(c => (request.Version == null || request.Version == c.Version) &&
            (request.Vendor == null || request.Vendor == c.Vendor)).ToArray();
        var installed = Inventory.FromObservations(observations.Where(o => o.Id.TechnologyId == "java" &&
            o.Id.EnvironmentId == environmentId));
        var candidates = installed.Where(i => configured.Any(c =>
            StringComparer.OrdinalIgnoreCase.Equals(c.Home, i.Id.CanonicalLocation) &&
            i.Evidence.All(e => e.Java?.IsJdk == true && VerifiesVersion(c.Version, e.Version))))
            .Select(i => i.Id).ToArray();
        if (candidates.Length == 0)
            return new(SdkMatchStatus.Unavailable, "JDK request declared. No matching approved toolchain points to a verified JDK.", [], null);
        if (configured.Length != 1 || candidates.Length != 1)
            return new(SdkMatchStatus.Ambiguous, "Multiple toolchain definitions match the request. Selected JDK is unknown.", candidates, null);
        const string evidence = "Approved toolchains.xml maps the literal request to this observed JDK. Compiler use and the launch JVM are unverified.";
        return new(SdkMatchStatus.Confirmed, evidence, candidates, new(project.ProjectPath, candidates[0], evidence));
    }

    private static bool VerifiesVersion(string? declaration, string? observed) => JavaVersion.Parse(observed) is { Prerelease: null } actual &&
        (declaration == null || JavaVersion.Parse(declaration) is { Prerelease: null } label &&
            (declaration.All(char.IsAsciiDigit) || declaration == "1.8" ? label.Feature == actual.Feature : label.Number == actual.Number) &&
            (label.Build == null || label.Build == actual.Build));
}
