using System.Text.RegularExpressions;

namespace SDKChecker.Core;

public sealed record RustInstallation(string? Channel, string? Commit, bool Cargo, bool Managed);
public sealed record RustSettings(string? EnvironmentChoice, string? Default, string? Host,
    IReadOnlyDictionary<string, string> Overrides);
public interface IRustSettings { RustSettings ReadSettings(CancellationToken token); }

public sealed record CargoDependency(string Name, string Kind, string? Requirement, string Source,
    string? Locked = null, bool? Satisfies = null);

public sealed record RustProject(string Boundary, string? Package, string? Workspace, string? Minimum,
    string? File, string? Declared, bool Components, IReadOnlyList<CargoDependency> Dependencies,
    IReadOnlyList<string> Issues)
{
    public string? Choice { get; init; }
    public string? Host { get; init; }
    public string? Origin { get; init; }
    public IReadOnlyList<string> Members { get; init; } = [];
    public string? LockFile { get; init; }
    public string Rule => $"{Choice ?? "unresolved"} · rust-version {Minimum ?? "unspecified"}" +
        (Components ? " · components unverified" : "");

    public bool? Allows(string proposal)
    {
        if (RustVersion.Parse(proposal) is not { } version) return null;
        if (RustVersion.Parse(Choice) != null && Choice != proposal ||
            RustVersion.Minimum(Minimum) is { } floor && version < floor) return false;
        if (Components || Issues.Count > 0 || Minimum != null && RustVersion.Minimum(Minimum) == null) return null;
        return Choice == "stable" || Choice == proposal ? true : null;
    }
}

public static class RustVersion
{
    public const string Id = "rust";
    public static readonly IReadOnlyList<string> Hosts = ["x86_64-pc-windows-msvc", "i686-pc-windows-msvc",
        "aarch64-pc-windows-msvc", "x86_64-pc-windows-gnu", "i686-pc-windows-gnu",
        "aarch64-pc-windows-gnullvm", "x86_64-pc-windows-gnullvm", "i686-pc-windows-gnullvm"];

    public static Version? Parse(string? text) => text is { Length: <= 40 } &&
        Regex.IsMatch(text, @"\A(0|[1-9][0-9]*)(\.(0|[1-9][0-9]*)){2}\z") &&
        Version.TryParse(text, out var version) ? version : null;
    public static Version? Minimum(string? text) => Parse(text?.Count(c => c == '.') == 1 ? text + ".0" : text);

    public static (string? Channel, string? Host) Split(string? text)
    {
        if (text == null) return default;
        var host = Hosts.FirstOrDefault(h => text.EndsWith("-" + h, StringComparison.Ordinal));
        var channel = host == null ? text : text[..^(host.Length + 1)];
        if (Parse(channel) != null || channel is "stable" or "nightly" or "beta") return (channel, host);
        if (channel.Split('-', 2) is ["stable" or "nightly" or "beta", var date] &&
            DateOnly.TryParseExact(date, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out _)) return (channel, host);
        return default;
    }

    public static bool? Accepts(string? requirement, string version)
    {
        if (requirement == null || !Regex.IsMatch(requirement, @"\A[=^]?[0-9]+(\.[0-9]+){0,2}\z") || Parse(version) is not { } actual) return null;
        var exact = requirement.StartsWith('=');
        var parts = requirement.TrimStart('=', '^').Split('.');
        if (parts.Length > 3 || Parse(string.Join(".", parts.Concat(Enumerable.Repeat("0", 3 - parts.Length)))) is not { } floor)
            return null;
        if (actual < floor || actual.Major != floor.Major) return false;
        if (parts.Length == 1 || !exact && floor.Major > 0) return true;
        if (actual.Minor != floor.Minor) return false;
        return parts.Length == 2 || !exact && floor.Minor > 0 || actual.Build == floor.Build;
    }

    public static ProjectResult Resolve(ProjectManifest manifest, RustSettings settings,
        IEnumerable<InstallationObservation> observations, string environment, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var project = manifest.Rust!;
        var choice = settings.EnvironmentChoice;
        var origin = "RUSTUP_TOOLCHAIN";
        for (var dir = Path.GetDirectoryName(manifest.ProjectPath); choice == null && dir != null; dir = Path.GetDirectoryName(dir))
        {
            token.ThrowIfCancellationRequested();
            if (settings.Overrides.TryGetValue(dir, out choice)) origin = "directory override · " + dir;
            else if (StringComparer.OrdinalIgnoreCase.Equals(dir, Path.GetDirectoryName(project.File)))
            {
                choice = project.Declared ?? "unknown";
                origin = "toolchain file";
            }
            if (StringComparer.OrdinalIgnoreCase.Equals(dir, project.Boundary)) break;
        }
        if (choice == null) { choice = settings.Default; origin = "rustup default"; }
        var (channel, host) = Split(choice);
        host ??= settings.Host;
        var homes = observations.Where(o => o.Id.EnvironmentId == environment && o.Id.TechnologyId == Id &&
            (host == null || o.Architecture == host) && o.Rust != null &&
            (channel != null ? o.Rust.Managed && o.Rust.Channel == channel :
                choice == null && !o.Rust.Managed && o.Source.StartsWith("First PATH"))).GroupBy(o => o.Id).ToArray();
        var ids = homes.Select(g => g.Key).ToArray();
        if (homes.Length == 1) host ??= homes[0].First().Architecture;
        project = project with { Choice = channel, Host = host, Origin = choice == null ? "PATH" : origin,
            Components = project.Components && origin == "toolchain file" };
        manifest = manifest with { Rust = project };
        var evidence = $"{project.Origin} · {project.Rule} · {host ?? "unknown host"}";
        if (homes.Length != 1 || homes[0].Select(o => (o.Version, o.Architecture, o.Rust)).Distinct().Count() != 1)
            return new(manifest, new(homes.Length == 0 ? SdkMatchStatus.Unavailable : SdkMatchStatus.Ambiguous,
                evidence + " · no unique observed home", ids, null));
        var item = homes[0].First();
        if (!item.Rust!.Cargo || item.Version == null || host == null ||
            Parse(channel) != null && channel != item.Version ||
            channel?.StartsWith("stable") == true && Parse(item.Version) == null ||
            channel?.StartsWith("nightly") == true && !item.Version.EndsWith("-nightly") ||
            channel?.StartsWith("beta") == true && !item.Version.Contains("-beta"))
            return new(manifest, new(SdkMatchStatus.Unsupported, evidence + " · incomplete or conflicting toolchain", ids, null));
        evidence += $" · observed rustc {item.Version} and Cargo";
        if (Minimum(project.Minimum) is { } min && Parse(item.Version.Split('-')[0]) is { } current && current < min)
            evidence += " · below minimum";
        return new(manifest, new(SdkMatchStatus.Inferred, evidence, ids, new(manifest.ProjectPath, item.Id, evidence)));
    }
}
