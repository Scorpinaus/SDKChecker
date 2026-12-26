using SDKChecker.Core;

namespace SDKChecker.Desktop;

public sealed record ResultCard(string Title, string Details);

public sealed class ScanView : System.ComponentModel.INotifyPropertyChanged
{
    public string Summary { get; }
    public string LastScan { get; }
    public string InstalledHeading { get; }
    public string ProjectsHeading { get; }
    public IReadOnlyList<ResultCard> Installed { get; }
    public IReadOnlyList<ResultCard> Projects { get; }
    public IReadOnlyList<ResultCard> Updates { get; }
    public string UpdatesHeading => Updates.Count == 0 ? "Refresh to compare versions. Online checks are in Settings." :
        $"Stable releases · {Updates.Count} comparisons · advisory only";
    public IReadOnlyList<ResultCard> Dependencies { get; }
    public string DependenciesHeading => Dependencies.Count == 0 ? "Refresh to inspect project dependencies." :
        $"Local evidence · {FilteredDependencies.Count} of {Dependencies.Count} cards";
    public IReadOnlyList<ResultCard> FilteredDependencies { get; private set; }
    private string dependencyFilter = "";
    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
    public string DependencyFilter
    {
        get => dependencyFilter;
        set
        {
            dependencyFilter = value;
            var query = value.Trim();
            FilteredDependencies = query.Length == 0 ? Dependencies : Dependencies.Where(card =>
                card.Title.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                card.Details.Contains(query, StringComparison.OrdinalIgnoreCase)).ToArray();
            PropertyChanged?.Invoke(this, new(nameof(FilteredDependencies)));
            PropertyChanged?.Invoke(this, new(nameof(DependenciesHeading)));
        }
    }
    public IReadOnlyList<ResultCard> Warnings { get; }

    public ScanView(ScanSnapshot? snapshot)
    {
        Updates = (snapshot?.Desktop?.Releases?.Rows ?? []).Select(row =>
        {
            var check = row.CheckedAt?.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss zzz") ?? "Never checked";
            var v = row.Verdict;
            return new ResultCard($"{v.Status} · {row.Key.Source} · {row.Key.Name}",
                $"Observed {row.Installed ?? "unknown"} · Latest stable {v.LatestStable ?? "unknown"} · Compatible {v.Compatible ?? "unknown"}\n" +
                $"Rule · {row.Rule ?? "No constraint applied"}\n{row.Origin} · {check}\n{row.Location}");
        }).ToArray();
        var inventory = Inventory.FromObservations(snapshot?.Observations ?? []);
        var results = snapshot?.Desktop?.Projects ?? [];
        var links = (snapshot?.ProjectLinks ?? []).ToLookup(l => l.InstallationId);
        var sdkCount = inventory.Count(i => i.Id.TechnologyId == "dotnet-sdk");
        var versions = inventory.ToDictionary(i => i.Id, i => i.Evidence[0].Version);
        var pythonCount = inventory.Count(i => i.Id.TechnologyId == "python");
        var nodeCount = inventory.Count(i => i.Id.TechnologyId == "nodejs");
        var settings = snapshot?.Desktop?.Settings;
        var pins = settings?.Pins.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var scope = settings == null ? snapshot?.Desktop?.Folder ?? "Inventory only" :
            settings.AllFixed ? "Fixed drives and selected locations" : $"{settings.Roots.Count} folders · {settings.Pins.Count} pins";
        var stale = results.Count(r => r.Stale);
        var skipped = snapshot?.Desktop?.Skipped ?? [];
        Summary = snapshot == null ? "Choose Refresh to discover Windows .NET, Node.js and Python installations." :
            $"{sdkCount} SDKs · {inventory.Count - sdkCount - nodeCount - pythonCount} runtimes · {nodeCount} Node.js · {pythonCount} Python · {results.Count - stale} projects";
        LastScan = snapshot == null ? "No successful scan yet" :
            $"Last scan   {snapshot.CompletedAt.ToLocalTime():G}\n{stale} stale · {skipped.Count} skipped · {scope}";
        InstalledHeading = inventory.Count > 0 ? "Windows installations" :
            snapshot == null ? "Refresh to list SDKs, runtimes, Node.js and Python." : "No SDKs, runtimes, Node.js or Python found.";
        ProjectsHeading = results.Count > 0 ? "Project requirements" :
            snapshot?.Desktop?.Folder == null && settings == null ? "Choose a folder, then Refresh to inspect its project files." :
            "No .csproj, .fsproj, .vbproj, package.json, pyproject.toml or requirements.txt files in scope.";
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
            if (p.Python is { } python)
            {
                var status = r.Match.Link == null ? $"Unresolved · {r.Match.Status}" : "Inferred";
                var lines = r.Match.Candidates.Select(c =>
                    $"{(r.Match.Link == null ? "Candidate" : "Interpreter")} {(!r.Stale ? versions.GetValueOrDefault(c) : null)} · {c.CanonicalLocation}");
                return new ResultCard($"{prefix}{status} · Python · {p.ProjectPath}",
                    string.Join("\n", python.Issues.Prepend(r.Match.Evidence).Concat(lines)));
            }
            if (p.Node is { } node)
            {
                var status = r.Match.Status == SdkMatchStatus.MissingPin ? "No Node.js rule" : Label(r.Match.Status);
                if (r.Match.Link == null) status = "Unresolved · " + status;
                var lines = new List<string> { $"Package manager · {node.Manager}" };
                lines.AddRange(node.ManagerEvidence);
                if (node.Warning != null) lines.Add(node.Warning);
                if (node.Patterns.Count > 0) lines.Add($"Workspace patterns · {string.Join(", ", node.Patterns)}");
                lines.AddRange(node.Workspaces.Select(w => $"Member of · {w}"));
                lines.AddRange(node.Requirements.Select(v => $"Node.js · {v.Rule} · {v.Source}"));
                lines.Add(r.Match.Evidence);
                lines.AddRange(r.Match.Candidates.Select(c =>
                    $"{(r.Match.Link == null ? "Candidate" : "Inferred Node.js")} {(!r.Stale ? versions.GetValueOrDefault(c) : null)} · {c.CanonicalLocation}"));
                return new ResultCard($"{prefix}{status} · {node.Language} · {p.ProjectPath}", string.Join("\n", lines));
            }
            return new ResultCard($"{prefix}{Label(r.Match.Status)} · {p.ProjectPath}",
                $"Target frameworks · {frameworks}\nglobal.json · {p.GlobalJsonPath ?? "None read in this folder"}\n" +
                $"SDK requirement · {p.Sdk?.Version ?? "No pin read"}\n{r.Match.Evidence}" + string.Concat(candidates));
        }).ToArray();
        Dependencies = results.SelectMany(DependencyCards).ToArray();
        FilteredDependencies = Dependencies;
        Warnings = Projects.Where((_, index) => results[index].Stale || results[index].Project.Node?.Warning != null || results[index].Match.Status != SdkMatchStatus.Inferred)
            .Concat(skipped.Select(reason => new ResultCard("Skipped", reason)))
            .ToArray();
    }

    private static IEnumerable<ResultCard> DependencyCards(ProjectResult result)
    {
        var p = result.Project;
        var owner = (result.Stale ? "Stale · " : "") +
            (p.Node?.Language ?? (p.Python != null ? "Python" : ".NET")) + " · " + p.ProjectPath;
        if (p.Dependencies is not { } report)
        {
            yield return new(owner, "Refresh to inspect dependencies.");
            yield break;
        }
        var lines = new List<string>();
        if (report.Frameworks.Count > 0) lines.Add("Frameworks · " + string.Join(", ", report.Frameworks));
        if (report.Packages.Count == 0) lines.Add("No supported package entries found.");
        lines.AddRange(report.Notes);
        if (lines.Count > 0) yield return new(owner, string.Join("\n", lines));
        foreach (var package in report.Packages)
            yield return new($"{(result.Stale ? "Stale · " : "")}{package.Status} · {package.Name}{(package.Framework ? " · Framework" : "")}",
                $"{owner}\nDeclared  {package.Declared ?? "—"}     Locked  {package.Locked ?? "—"}     Observed  {package.Observed ?? "—"}\n{package.Evidence}");
    }

    private static string Label(SdkMatchStatus status) => status switch
    {
        SdkMatchStatus.MissingPin => "Missing SDK pin",
        SdkMatchStatus.InvalidManifest => "Invalid manifest",
        _ => status.ToString()
    };
}
