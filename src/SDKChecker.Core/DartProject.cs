using System.Text.RegularExpressions;

namespace SDKChecker.Core;

public sealed record DartInstallation(string? FlutterHome, bool Fvm, int? PathOrder, bool FirstOnPath);

public sealed record DartPackage(string Name, string Evidence, string Source, string? Value, string? LocalManifest = null);

public sealed record DartProject(string? Name, string? Version, string? Sdk, string? Workspace,
    string[] Constraints, bool BundleOnly, bool Incomplete, DartPackage[] Packages, string[] Issues)
{
    public FlutterProject? Flutter { get; init; }
    public const string Id = "dart";
    public string Rule => $"SDK {Sdk ?? "unspecified"}" +
        (Workspace == null ? "" : " · workspace " + string.Join(" & ", Constraints)) +
        (BundleOnly ? " · Flutter bundle required" : "");

    public static bool Architecture(string? arch) => arch is "x64" or "arm64" or "ia32";
    public static Version? Stable(string? value) => value is { Length: <= 40 } &&
        Regex.IsMatch(value, @"\A(0|[1-9][0-9]*)(\.(0|[1-9][0-9]*)){2}\z") &&
        System.Version.TryParse(value, out var version) ? version : null;

    public static bool? Accepts(string? rule, string version)
    {
        if (Stable(version) is not { } v || rule is not { Length: > 0 and <= 256 }) return null;
        if (rule == "any") return true;
        if (Stable(rule) is { } exact) return exact == v;
        if (rule.StartsWith('^') && Stable(rule[1..]) is { } floor)
            return v >= floor && v.Major == floor.Major && (floor.Major != 0 || v.Minor == floor.Minor);
        var bounds = Regex.Replace(rule.Trim(), @"([<>]=?) +", "$1").Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (bounds.Length == 0) return null;
        var allowed = true;
        foreach (var part in bounds)
        {
            var op = part.StartsWith(">=") || part.StartsWith("<=") ? part[..2] : part[..1];
            if (op is not (">" or "<" or ">=" or "<=") || Stable(part[op.Length..]) is not { } limit) return null;
            allowed &= op switch { ">" => v > limit, "<" => v < limit, ">=" => v >= limit, _ => v <= limit };
        }
        return allowed;
    }

    public bool? Allows(string version)
    {
        if (Incomplete || Constraints.Length == 0) return null;
        var checks = Constraints.Select(c => Accepts(c, version)).ToArray();
        return checks.Contains(null) ? null : checks.All(c => c == true);
    }

    public ProjectResult Resolve(ProjectManifest project, IEnumerable<InstallationObservation> rows, string environment)
    {
        if (Flutter != null) return Flutter.Resolve(project, rows, environment);
        var candidates = Inventory.FromObservations(rows.Where(o => o.Id.EnvironmentId == environment && o.Id.TechnologyId == Id))
            .Where(i => i.Evidence.Select(e => e.Version).Distinct().ToArray() is [string v] && Allows(v) == true &&
                (!BundleOnly || i.Evidence.All(e => e.Dart?.FlutterHome != null)))
            .Select(i => i.Id).ToArray();
        var status = Allows("0.0.0") == null ? SdkMatchStatus.Unsupported : candidates.Length switch
        {
            0 => SdkMatchStatus.Unavailable, 1 => SdkMatchStatus.Inferred, _ => SdkMatchStatus.Ambiguous
        };
        var evidence = $"{Rule} · {status} · PATH does not prove activation";
        return new(project, new(status, evidence, candidates, candidates.Length == 1 ?
            new(project.ProjectPath, candidates[0], evidence) : null));
    }
}
