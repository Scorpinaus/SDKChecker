using System.Text.RegularExpressions;

namespace SDKChecker.Core;

public sealed record FlutterInstallation(string? Framework, string? Channel, string? Revision, string? DartVersion,
    InstallationId? Bundle, bool Consistent, bool Fvm = false, bool FirstOnPath = false, int? PathOrder = null)
{
    public bool Stable => Consistent && Bundle != null && Channel == "stable" && DartProject.Stable(Framework) != null &&
        DartProject.Stable(DartVersion) != null && FlutterProject.Revision(Revision);
}

public sealed record FlutterConstraint(string Rule, string? LanguageSdk)
{
    public bool? Allows(string framework)
    {
        var full = DartProject.Accepts(Rule, framework);
        if (full != false) return full;
        // A failed lower bound always excludes. Upper bounds require root language 3.9+.
        var bounds = Regex.Replace(Rule, @"([<>]=?) +", "$1").Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (bounds.Any(b => b.StartsWith('>') && DartProject.Accepts(b, framework) == false)) return false;
        if (DartProject.Stable(Rule.TrimStart('^')) is { } minimum && DartProject.Stable(framework) < minimum) return false;
        var floor = Regex.Match(LanguageSdk ?? "", @"^(?:\^|>=? *)?([0-9]+\.[0-9]+\.[0-9]+)").Groups[1].Value;
        return DartProject.Stable(floor) >= new Version(3, 9, 0) ? false : null;
    }
}

public sealed record FlutterProject(FlutterConstraint[] Constraints, string? Pin, bool Uncertain)
{
    public const string Id = "flutter";
    public static bool Revision(string? value) => value != null && Regex.IsMatch(value, @"\A[a-f0-9]{40}\z");
    public string Rule => "Flutter " + (Constraints.Length == 0 ? "any" : string.Join(" & ", Constraints.Select(c => c.Rule))) +
        (Pin == null ? "" : $" · .fvmrc {Pin}") + (Uncertain ? " · uncertain FVM selection" : "");

    public bool? Allows(DartProject dart, string framework, string version)
    {
        var checks = Constraints.Select(c => c.Allows(framework)).Append(dart.Allows(version)).ToArray();
        if (checks.Contains(false)) return false;
        return Uncertain || checks.Contains(null) ? null : true;
    }

    // PATH may spell the same bundle differently from the Flutter root. Keep Dart's identity
    // and evidence, including any disagreement between the two metadata reads.
    internal static void MergeBundles(List<InstallationObservation> rows)
    {
        var bundles = rows.Where(r => r.Dart?.FlutterHome != null)
            .GroupBy(r => r.Id.CanonicalLocation, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First().Id, StringComparer.OrdinalIgnoreCase);
        var managed = rows.Where(r => r.Flutter?.Fvm == true).Select(r => r.Id.CanonicalLocation)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            if (row.Flutter is { Bundle: { } bundle } f && bundles.TryGetValue(bundle.CanonicalLocation, out var id))
                rows[i] = row with { Flutter = f with { Bundle = id } };
            if (row.Dart is { FlutterHome: { } home } d)
                rows[i] = row with { Id = bundles[row.Id.CanonicalLocation], Dart = d with { Fvm = d.Fvm || managed.Contains(home) } };
        }
        var observed = rows.Where(r => r.Dart != null && r.Source != "Flutter bundle")
            .Select(r => (r.Id, r.Version, r.Architecture)).ToHashSet();
        rows.RemoveAll(r => r.Source == "Flutter bundle" && observed.Contains((r.Id, r.Version, r.Architecture)));
    }

    internal ProjectResult Resolve(ProjectManifest project, IEnumerable<InstallationObservation> observations, string environment)
    {
        var dart = project.Dart!;
        var inventory = Inventory.FromObservations(observations.Where(o => o.Id.EnvironmentId == environment));
        var byId = inventory.ToDictionary(i => i.Id);
        var homes = inventory.Where(i => i.Id.TechnologyId == Id).ToArray();
        var path = homes.FirstOrDefault(i => i.Evidence.Any(e => e.Flutter?.FirstOnPath == true));
        var matches = new List<(InstallationId Home, InstallationId Bundle, bool Certain)>();
        foreach (var home in homes)
        {
            if (home.Evidence[0].Flutter is not { } f) continue;
            if (Pin != null && (f.Framework != Pin || !home.Evidence.Any(e => e.Flutter?.Fvm == true &&
                StringComparer.OrdinalIgnoreCase.Equals(Path.GetFileName(e.ObservedLocation), Pin)))) continue;
            if (f.Bundle == null || !byId.TryGetValue(f.Bundle, out var bundle)) continue;
            var allowed = Allows(dart, f.Framework ?? "", f.DartVersion ?? "");
            if (allowed == false && f.Stable) continue;
            var certain = f.Stable && allowed == true &&
                home.Evidence.All(e => e.Flutter is { Stable: true } other && other.Framework == f.Framework &&
                    other.Revision == f.Revision && other.Bundle == f.Bundle && other.DartVersion == f.DartVersion) &&
                bundle.Evidence.All(e => e.Version == f.DartVersion && StringComparer.OrdinalIgnoreCase.Equals(e.Dart?.FlutterHome, home.Id.CanonicalLocation));
            matches.Add((home.Id, f.Bundle, certain));
        }
        var status = matches.Count switch
        {
            0 => SdkMatchStatus.Unavailable, > 1 => SdkMatchStatus.Ambiguous,
            _ => matches[0].Certain ? SdkMatchStatus.Inferred : SdkMatchStatus.Unsupported
        };
        var evidence = $"{Rule} · {dart.Rule} · {status} · global PATH {path?.Id.CanonicalLocation ?? "unverified"}";
        SdkMatch Match(InstallationId[] ids) => new(status, evidence, ids, status == SdkMatchStatus.Inferred ?
            new(project.ProjectPath, ids[0], evidence) : null);
        return new(project, Match(matches.Select(m => m.Home).ToArray()))
            { BundledDart = Match(matches.Select(m => m.Bundle).Distinct().ToArray()) };
    }
}
