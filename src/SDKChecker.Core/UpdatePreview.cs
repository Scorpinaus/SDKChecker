namespace SDKChecker.Core;

// Supplied separately from saved release comparisons. A catalog match alone cannot establish ownership.
public sealed record WinGetTarget(InstallationId Installation, string PackageId, string Source, string Scope,
    string Installed, string Proposed, bool OwnershipVerified, bool? RequiresElevation);

public sealed record UpdatePreview(WinGetTarget? Target, string Guidance)
{
    internal static bool UniquePackage(WinGetTarget target, IReadOnlyList<WinGetTarget> targets) =>
        targets.Count(t => string.Equals(t.PackageId, target.PackageId, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(t.Source, target.Source, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(t.Scope, target.Scope, StringComparison.OrdinalIgnoreCase)) == 1;

    public static UpdatePreview Evaluate(UpdateRow row, Installation? installation, IReadOnlyList<WinGetTarget> targets)
    {
        if (row.Key.Source is "npm" or "nuget" or "pypi")
            return new(null, "Advisory only · Review the manifest and lockfile with the project's package manager.");
        if (row.Target?.TechnologyId == "java" || row.Key.Source == JavaReleaseChannel.Source)
            return new(null, "Advisory only · An MSI can replace an existing patch and change aliases. Review vendor, license and installer choice manually.");
        if (row.Target?.TechnologyId == CppProject.Id || row.Key.Source == CppProject.Id)
            return new(null, "Advisory only · Review ABI, runtime, target and Windows SDK changes with the installation owner.");
        if (row.Target?.TechnologyId == ComposerProject.Id || row.Key.Source == ComposerProject.Id)
            return new(null, "Advisory only · Verify ownership before self-update, which can replace the PHAR. Package updates can rewrite locks and execute scripts or plugins.");
        if (row.Target?.TechnologyId == PhpVersion.Id || row.Key.Source == PhpVersion.Id)
            return new(null, "Advisory only · owner must review Herd or manual ZIP changes, extensions and any service restarts.");
        if (row.Target?.TechnologyId == FlutterProject.Id || row.Key.Source == FlutterProject.Id)
            return new(null, "Advisory only · review Flutter and bundled Dart together.");
        if (row.Target?.TechnologyId == DartProject.Id || row.Key.Source == DartProject.Id)
            return new(null, "Advisory only · review standalone Dart manually. Bundled SDKs change through Flutter only.");
        if (row.Target?.TechnologyId == RustVersion.Id || row.Key.Source == RustVersion.Id)
            return new(null, "Advisory only · rustup can change multiple tools. Verify components and overrides manually.");
        if (row.Target?.TechnologyId == GoVersion.Id || row.Key.Source == GoVersion.Id)
            return new(null, "Advisory only · Review Go minimums, PATH and toolchain switching before changing installations.");
        if (row.Target?.TechnologyId == GradleVersion.Id || row.Key.Source == GradleVersion.Id)
            return new(null, "Advisory only · Changing a pinned distribution requires a wrapper change even when cached. Review both JVM roles.");
        if (row.Target?.TechnologyId == MavenVersion.TechnologyId || row.Key.Source == MavenVersion.ReleaseSource)
            return new(null, "Advisory only · Review the Maven distribution, wrapper pin and Enforcer rule before making a manual change.");

        const string manual = "Verify the installation path and version in its managing tool before updating manually.";
        if (row.Target is not { EnvironmentId: "windows" } id || installation?.Id != id ||
            row.Key.Source != id.TechnologyId || row.Key.Channel != "stable" || row.Impact == null)
            return new(null, $"Unsupported or incomplete comparison. {manual}");

        var matches = targets.Where(t => t.Installation == id).ToArray();
        if (matches.Length == 0) return new(null, $"No verified WinGet owner. {manual}");
        var target = matches[0];
        if (matches.Length != 1 || !UniquePackage(target, targets))
            return new(null, $"Ambiguous WinGet target. {manual}");

        if (!target.OwnershipVerified || string.IsNullOrWhiteSpace(target.PackageId) ||
            string.IsNullOrWhiteSpace(target.Source) || target.Scope is not ("user" or "machine"))
            return new(null, $"WinGet ownership or package identity is incomplete. {manual}");

        if (installation.Evidence.Count == 0 || installation.Evidence.Any(e => e.Version != target.Installed) ||
            row.Installed != target.Installed || row.Verdict.LatestStable != target.Proposed ||
            ReleaseRules.Compare(id.TechnologyId, target.Installed, null, [target.Proposed]).Status != VersionStatus.Outdated)
            return new(null, $"No matching stable upgrade. {manual}");

        var privilege = target.RequiresElevation switch
        {
            true => "Administrator rights required. Windows may prompt for elevation.",
            false => "No elevation expected.",
            null => "Unknown. Windows may prompt for administrator rights."
        };
        return new(target, $"WinGet (simulation) · {target.PackageId} · source {target.Source} · {target.Scope} scope\n" +
            $"{id.TechnologyId} · {id.EnvironmentId} · {id.CanonicalLocation}\n" +
            $"{target.Installed} → {target.Proposed}\nPrivileges · {privilege}");
    }
}
