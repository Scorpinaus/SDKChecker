using SDKChecker.Core;

namespace SDKChecker.Desktop;

public sealed record ResultCard(string Title, string Details);

public sealed class ScanView
{
    public string Summary { get; }
    public string LastScan { get; }
    public string InstalledHeading { get; }
    public string ProjectsHeading { get; }
    public IReadOnlyList<ResultCard> Installed { get; }
    public IReadOnlyList<ResultCard> Projects { get; }
    public IReadOnlyList<ResultCard> Warnings { get; }

    public ScanView(ScanSnapshot? snapshot)
    {
        var inventory = Inventory.FromObservations(snapshot?.Observations ?? []);
        var results = snapshot?.Desktop?.Projects ?? [];
        var links = (snapshot?.ProjectLinks ?? []).ToLookup(l => l.InstallationId);
        var sdkCount = inventory.Count(i => i.Id.TechnologyId == "dotnet-sdk");
        var settings = snapshot?.Desktop?.Settings;
        var pins = settings?.Pins.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var scope = settings == null ? snapshot?.Desktop?.Folder ?? "Inventory only" :
            settings.AllFixed ? "Fixed drives and selected locations" : $"{settings.Roots.Count} folders · {settings.Pins.Count} pins";
        var stale = results.Count(r => r.Stale);
        var skipped = snapshot?.Desktop?.Skipped ?? [];
        Summary = snapshot == null ? "Choose Refresh to discover Windows .NET installations." :
            $"{sdkCount} SDKs    ·    {inventory.Count - sdkCount} runtimes    ·    {results.Count - stale} projects";
        LastScan = snapshot == null ? "No successful scan yet" :
            $"Last scan   {snapshot.CompletedAt.ToLocalTime():G}\n{stale} stale · {skipped.Count} skipped · {scope}";
        InstalledHeading = inventory.Count > 0 ? "Windows installations" :
            snapshot == null ? "Refresh to list SDKs and runtimes." : "No SDKs or runtimes found.";
        ProjectsHeading = results.Count > 0 ? "Project requirements" :
            snapshot?.Desktop?.Folder == null && settings == null ? "Choose a folder, then Refresh to inspect its project files." :
            "No .csproj, .fsproj or .vbproj files in scope.";
        Installed = inventory.Select(i =>
        {
            var evidence = i.Evidence.Select(e => $"{e.Version} · {e.Architecture ?? "Unknown architecture"} · {e.Source}\n{e.ObservedLocation}");
            var linked = links[i.Id].Select(l => $"Inferred project · {l.ProjectPath}");
            return new ResultCard($"{i.Evidence[0].ComponentName ?? i.Id.TechnologyId}  {i.Evidence[0].Version}  {i.Evidence[0].Architecture}",
                string.Join("\n", new[] { $"Canonical path · {i.Id.CanonicalLocation}" }.Concat(evidence).Concat(linked)));
        }).ToArray();
        Projects = results.Select(r =>
        {
            var p = r.Project;
            var frameworks = p.TargetFrameworks.Count == 0 ? "None read" : string.Join(", ", p.TargetFrameworks);
            var candidates = r.Match.Candidates.Select(c => $"\n{(r.Match.Link == null ? "Candidate" : "Inferred SDK")} · {c.CanonicalLocation}");
            var prefix = (r.Stale ? "Stale · " : "") + (pins?.Contains(p.ProjectPath) == true ? "Pinned · " : "");
            return new ResultCard($"{prefix}{Label(r.Match.Status)} · {p.ProjectPath}",
                $"Target frameworks · {frameworks}\nglobal.json · {p.GlobalJsonPath ?? "None read in this folder"}\n" +
                $"SDK requirement · {p.Sdk?.Version ?? "No pin read"}\n{r.Match.Evidence}" + string.Concat(candidates));
        }).ToArray();
        Warnings = Projects.Where((_, index) => results[index].Stale || results[index].Match.Status != SdkMatchStatus.Inferred)
            .Concat(skipped.Select(reason => new ResultCard("Skipped", reason)))
            .ToArray();
    }

    private static string Label(SdkMatchStatus status) => status switch
    {
        SdkMatchStatus.MissingPin => "Missing SDK pin",
        SdkMatchStatus.InvalidManifest => "Invalid manifest",
        _ => status.ToString()
    };
}
