using System.Text.RegularExpressions;

namespace SDKChecker.Core;

public sealed record JavaInstallation(bool IsJdk, string? Vendor, string? Jvm);

public sealed record JavaVersion(Version Number, string? Prerelease, int? Build)
{
    private static readonly Regex Legacy = new(@"\A(?:1\.8(?:\.0)?(?:_(?<update>[0-9]+))?|8u(?<update>[0-9]+))(?:-b(?<build>[0-9]+))?\z",
        RegexOptions.NonBacktracking);
    private static readonly Regex Modern = new(@"\A(?<number>[1-9][0-9]*(?:\.(?:0|[1-9][0-9]*)){0,3})(?:-(?<pre>[A-Za-z0-9]+))?(?:\+(?<build>[0-9]+)(?:-[A-Za-z0-9.\-]+)?)?\z",
        RegexOptions.NonBacktracking);

    public int Feature => Number.Major;

    public static JavaVersion? Parse(string? text)
    {
        if (text is not { Length: > 0 and <= 96 }) return null;
        var legacy = Legacy.Match(text);
        var match = legacy.Success ? legacy : Modern.Match(text);
        if (!match.Success) return null;
        int? build = null;
        if (match.Groups["build"] is { Success: true } buildText)
        {
            if (!int.TryParse(buildText.Value, out var parsedBuild)) return null;
            build = parsedBuild;
        }
        if (legacy.Success)
        {
            var update = 0;
            if (match.Groups["update"] is { Success: true } updateText && !int.TryParse(updateText.Value, out update)) return null;
            return new(new Version(8, 0, update, 0), null, build);
        }
        var number = match.Groups["number"].Value;
        if (!Version.TryParse(number + string.Concat(Enumerable.Repeat(".0", 3 - number.Count(c => c == '.'))), out var version) ||
            version.Major < 8) return null;
        return new(version, match.Groups["pre"] is { Success: true } pre ? pre.Value : null, build);
    }
}

public sealed record JavaPin(string Literal, string Source)
{
    public static (string Version, string Vendor)? Decode(string literal)
    {
        var separator = literal.LastIndexOf('-');
        if (separator <= 0) return null;
        var version = literal[..separator];
        var vendor = literal[(separator + 1)..] switch
        {
            "tem" => "Eclipse Temurin", "oracle" => "Oracle", "zulu" => "Azul Zulu",
            "amzn" => "Amazon Corretto", "ms" => "Microsoft", _ => null
        };
        return vendor != null && JavaVersion.Parse(version) != null ? (version, vendor) : null;
    }

    public bool? Allows(string? version, string? vendor)
    {
        if (Decode(Literal) is not { } rule) return null;
        if (vendor != null && rule.Vendor != vendor) return false;
        if (JavaVersion.Parse(version) is not { } observed) return null;
        var declared = JavaVersion.Parse(rule.Version)!;
        if (declared.Feature != observed.Feature || declared.Prerelease != observed.Prerelease) return false;
        var featureOnly = rule.Version.All(char.IsAsciiDigit) || rule.Version == "1.8";
        if (!featureOnly && declared.Number != observed.Number) return false;
        if (declared.Build != null && observed.Build != null && declared.Build != observed.Build) return false;
        return vendor != null && (declared.Build == null || observed.Build != null) ? true : null;
    }
}

public sealed record JavaModuleRequirement(string Name, bool Static, bool Transitive);
public sealed record JavaModule(string Name, string Source, IReadOnlyList<JavaModuleRequirement> Requires);
public sealed record JavaProject(bool BuildContext, IReadOnlyList<string> Sources, IReadOnlyList<JavaModule> Modules,
    IReadOnlyList<JavaPin> Pins, IReadOnlyList<string> Issues, bool PinUncertain = false)
{
    public JavaPin? SupportedPin => !PinUncertain && Pins.Count > 0 && Pins.All(p => p.Literal == Pins[0].Literal) &&
        JavaPin.Decode(Pins[0].Literal) != null ? Pins[0] : null;
}

public static class JavaMatcher
{
    public static SdkMatch Match(ProjectManifest project, string environmentId,
        IEnumerable<InstallationObservation> observations, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var java = project.Java!;
        SdkMatch Unresolved(SdkMatchStatus status, string evidence) => new(status, evidence, [], null);
        if (!java.BuildContext)
            return Unresolved(SdkMatchStatus.MissingPin, "Standalone Java source evidence · Compiler selection unknown.");
        if (java.SupportedPin is not { } pin)
        {
            if (java.Pins.Count > 0 || java.PinUncertain)
                return Unresolved(SdkMatchStatus.Unsupported, "Unsupported, inaccessible or conflicting .sdkmanrc Java pins.");
            var unqualified = observations.Where(o => o.Id.TechnologyId == "java" && o.Id.EnvironmentId == environmentId &&
                o.Java?.IsJdk == true).Select(o => o.Id).Distinct().ToArray();
            return unqualified.Length > 1
                ? new(SdkMatchStatus.Ambiguous, "No compiler pin · Multiple observed JDKs. Compatibility is unknown.", unqualified, null)
                : Unresolved(SdkMatchStatus.MissingPin, "No supported compiler pin. PATH, JAVA_HOME and target bytecode do not establish project selection.");
        }

        var matches = new List<(InstallationId Id, bool Verified)>();
        foreach (var item in Inventory.FromObservations(observations.Where(o => o.Id.TechnologyId == "java" &&
                     o.Id.EnvironmentId == environmentId && o.Java?.IsJdk == true)))
        {
            token.ThrowIfCancellationRequested();
            var verdicts = item.Evidence.Select(e => pin.Allows(e.Version, e.Java?.Vendor)).Distinct().ToArray();
            if (verdicts.Contains(true) || verdicts.Contains(null)) matches.Add((item.Id, verdicts is [true]));
        }
        var rule = $".sdkmanrc · {pin.Literal} · Portable JDK hint";
        var candidates = matches.Select(m => m.Id).ToArray();
        if (matches.Count == 0) return Unresolved(SdkMatchStatus.Unavailable, $"{rule} · No observed JDK satisfies the pin.");
        if (matches.Count != 1 || !matches[0].Verified)
            return new(matches.Count > 1 ? SdkMatchStatus.Ambiguous : SdkMatchStatus.Unsupported,
                $"{rule} · No unique verified candidate. Incomplete observations may be listed.", candidates, null);
        var evidence = $"{rule} · One observed JDK matches. Project activation is unverified.";
        return new(SdkMatchStatus.Inferred, evidence, candidates, new(project.ProjectPath, candidates[0], evidence));
    }
}
