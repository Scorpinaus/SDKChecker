using System.Text.RegularExpressions;

namespace SDKChecker.Core;

public sealed record GradleDependency(string Configuration, string? Module, string? Version, bool Locked);

public sealed record GradleProject(IReadOnlyList<string> Files, IReadOnlyList<string> Includes,
    string? WrapperVersion, string? Distribution, bool UnknownWrapper, string? SdkmanHint,
    string? JavaHome, IReadOnlyList<int> Compilers, bool UnknownCompiler,
    IReadOnlyList<GradleDependency> Dependencies, IReadOnlyList<string> Issues)
{
    public string? IncludedBy { get; init; }
    public bool UnknownRuntime { get; init; }
    public int? RuntimeFeature { get; init; }

    public string Rule => string.Join(" · ", new[] {
        WrapperVersion != null ? $"wrapper {WrapperVersion}-{Distribution}" : UnknownWrapper ? "unknown wrapper" : null,
        UnknownRuntime ? "unknown run JVM" : JavaHome != null ? $"run JVM {RuntimeFeature?.ToString() ?? "unknown"}" : null,
        UnknownCompiler ? "unknown compiler" : null
    }.OfType<string>().Concat(Compilers.Select(j => $"compile JDK {j}")).DefaultIfEmpty("unknown Gradle constraints"));

    public bool? Allows(string version)
    {
        if (GradleVersion.Stable(version) == null) return null;
        if (WrapperVersion != null && WrapperVersion != version) return false;
        var checks = Compilers.Select(j => GradleVersion.Supports(version, j, true)).ToList();
        if (JavaHome != null) checks.Add(GradleVersion.Supports(version, RuntimeFeature, false));
        if (checks.Contains(false)) return false;
        if (UnknownWrapper || UnknownRuntime || UnknownCompiler || Compilers.Count > 1 ||
            checks.Contains(null) || WrapperVersion == null && checks.Count == 0) return null;
        return true;
    }
}

public static class GradleVersion
{
    public const string Id = "gradle";
    public const string FirstPath = "First PATH gradle.bat";
    public const string Cache = "Extracted Gradle wrapper cache · ";
    public static ReleaseKey Current { get; } = new(Id, "current");
    private static readonly Regex Format = new(@"\A[1-9][0-9]{0,4}(?:\.(?:0|[1-9][0-9]{0,4})){1,2}(?:-[a-zA-Z0-9][a-zA-Z0-9.-]{0,48})?\z",
        RegexOptions.NonBacktracking);
    public static bool Distribution(string? value) => value is { Length: <= 68 } && Format.IsMatch(value);
    public static Version? Stable(string? value) => Distribution(value) && Version.TryParse(value, out var number) ? number : null;

    // https://docs.gradle.org/current/userguide/compatibility.html, Table 1, 2026-12-26.
    // Entries start at Java 8 for running and Java 15 for documented toolchain minima.
    private static readonly string[] Run = ["2.0", "4.3", "4.7", "5.0", "5.4", "6.0", "6.3", "6.7", "7.0", "7.3", "7.5", "7.6", "8.3", "8.5", "8.8", "8.10", "8.14", "9.1", "9.4", "9.8"];
    private static readonly string[] Compile = ["6.7", "7.0", "7.3", "7.5", "7.6", "8.1", "8.4", "8.7", "8.10", "8.14", "9.1", "9.4", "9.8"];

    public static bool? Supports(string? version, int? feature, bool compile)
    {
        var start = compile ? 15 : 8;
        if (Stable(version) is not { } gradle || feature is not int j || j < start || j > 27 ||
            gradle.Major > 9 || gradle.Major == 9 && gradle.Minor > 9) return null;
        if (!compile && j < 17 && gradle.Major >= 9) return false;
        return gradle >= Version.Parse((compile ? Compile : Run)[j - start]);
    }

    internal static VersionVerdict Compare(string? installed, IEnumerable<string> releases, Func<string, bool?>? constraint)
    {
        var latest = releases.Where(v => Stable(v) != null).MaxBy(Stable);
        var permits = latest == null ? null : constraint == null ? true : constraint(latest);
        var current = Stable(installed);
        var status = current == null && Distribution(installed) ? VersionStatus.Prerelease :
            latest == null || current == null || permits == null ? VersionStatus.Unknown :
            permits == false ? VersionStatus.Incompatible : current < Stable(latest) ? VersionStatus.Outdated :
            current == Stable(latest) ? VersionStatus.Current : VersionStatus.Unknown;
        return new(status, latest, permits == true ? latest : null);
    }
}
