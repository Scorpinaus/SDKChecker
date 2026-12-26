namespace SDKChecker.Core;

public static class GradleMatcher
{
    public static ProjectResult Resolve(ProjectManifest project, string environmentId,
        IReadOnlyList<InstallationObservation> observations, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var gradle = project.Gradle!;
        var inventory = Inventory.FromObservations(observations.Where(o => o.Id.EnvironmentId == environmentId));
        var distributions = inventory.Where(i => i.Id.TechnologyId == GradleVersion.Id);
        var candidates = distributions.Where(i => i.Evidence.Any(e => gradle.WrapperVersion != null
            ? e.Source == GradleVersion.Cache + gradle.Distribution && e.Version == gradle.WrapperVersion
            : !gradle.UnknownWrapper && e.Source == GradleVersion.FirstPath)).ToArray();
        var ids = candidates.Select(i => i.Id).ToArray();
        const string evidence = "One extracted distribution matches the wrapper version and type. Activation is unverified.";
        var match = gradle.UnknownWrapper ? new SdkMatch(SdkMatchStatus.Unsupported, "Wrapper selection unresolved.", [], null) :
            gradle.WrapperVersion == null ? new(SdkMatchStatus.MissingPin, "PATH and SDKMAN! hints cannot establish project selection.", ids, null) :
            ids.Length == 0 ? new(SdkMatchStatus.Unavailable, "No matching extracted wrapper distribution observed.", [], null) :
            ids.Length > 1 ? new(SdkMatchStatus.Ambiguous, "Multiple matching wrapper caches.", ids, null) :
            candidates[0].Evidence.Any(e => e.Version != gradle.WrapperVersion)
                ? new(SdkMatchStatus.Unsupported, "Conflicting distribution observations.", ids, null)
                : new(SdkMatchStatus.Inferred, evidence, ids, new(project.ProjectPath, ids[0], evidence));

        var java = inventory.Where(i => i.Id.TechnologyId == "java").ToArray();
        SdkMatch? runtime = null;
        if (gradle.JavaHome != null)
        {
            var homes = java.Where(i => StringComparer.OrdinalIgnoreCase.Equals(i.Id.CanonicalLocation, gradle.JavaHome)).ToArray();
            runtime = JavaMatch(homes, true);
            gradle = gradle with { RuntimeFeature = runtime.Link == null ? null : Feature(homes[0]) };
        }
        var compiler = gradle.UnknownCompiler ? new SdkMatch(SdkMatchStatus.Unsupported, "Computed compiler selection.", [], null) :
            gradle.Compilers.Count > 1 ? new(SdkMatchStatus.Ambiguous, "Multiple compiler requests. No single JDK selected.", [], null) :
            gradle.Compilers is [var feature] ? JavaMatch(java.Where(i => Feature(i) == feature &&
                i.Evidence.All(e => e.Java?.IsJdk == true)).ToArray(), false) :
            project.Java != null ? JavaMatcher.Match(project, environmentId, observations, token) : null;
        return new(project with { Gradle = gradle }, match) { GradleRuntime = runtime, GradleCompiler = compiler };

        SdkMatch JavaMatch(Installation[] items, bool run)
        {
            var role = run ? "org.gradle.java.home" : "JavaLanguageVersion.of";
            var matches = items.Select(i => i.Id).ToArray();
            if (items.Length == 0) return new(SdkMatchStatus.Unavailable, $"{role} has no verified match.", [], null);
            if (items.Length > 1 || Feature(items[0]) == null)
                return new(SdkMatchStatus.Ambiguous, $"{role} has ambiguous or incomplete evidence.", matches, null);
            var reason = $"{role} matches inspected metadata. Actual use unverified.";
            return new(run ? SdkMatchStatus.Confirmed : SdkMatchStatus.Inferred, reason, matches,
                new(project.ProjectPath, matches[0], reason));
        }
    }

    private static int? Feature(Installation item) =>
        item.Evidence.All(e => e.Java != null) && item.Evidence.Select(e => e.Version).Distinct().ToArray() is [var version] &&
        JavaVersion.Parse(version) is { Prerelease: null } java ? java.Feature : null;
}
