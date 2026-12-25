using System.ComponentModel;
using System.Windows.Input;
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
        var unresolved = results.Where(r => r.Match.Status != SdkMatchStatus.Inferred).ToArray();
        Summary = snapshot == null ? "Choose Refresh to discover Windows .NET installations." :
            $"{sdkCount} SDKs    ·    {inventory.Count - sdkCount} runtimes    ·    {results.Count} projects";
        LastScan = snapshot == null ? "No successful scan yet" :
            $"Last successful scan   {snapshot.CompletedAt.ToLocalTime():G}\n{snapshot.Desktop?.Folder ?? "Inventory only"}";
        InstalledHeading = inventory.Count > 0 ? "Windows installations" :
            snapshot == null ? "Refresh to list SDKs and runtimes." : "No SDKs or runtimes found.";
        ProjectsHeading = results.Count > 0 ? "Project requirements" :
            snapshot?.Desktop?.Folder == null ? "Choose a folder, then Refresh to inspect its project files." :
            "No .csproj, .fsproj or .vbproj files in this folder.";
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
            return new ResultCard($"{Label(r.Match.Status)} · {p.ProjectPath}",
                $"Target frameworks · {frameworks}\nglobal.json · {p.GlobalJsonPath ?? "None read in this folder"}\n" +
                $"SDK requirement · {p.Sdk?.Version ?? "No pin read"}\n{r.Match.Evidence}" + string.Concat(candidates));
        }).ToArray();
        Warnings = unresolved.Select(r => new ResultCard($"{Label(r.Match.Status)} · {r.Project.ProjectPath}", r.Match.Evidence)).ToArray();
    }

    private static string Label(SdkMatchStatus status) => status switch
    {
        SdkMatchStatus.MissingPin => "Missing SDK pin",
        SdkMatchStatus.InvalidManifest => "Invalid manifest",
        _ => status.ToString()
    };
}

public sealed class WorkspaceViewModel : INotifyPropertyChanged
{
    private readonly IDesktopScan scan;
    private readonly Command refresh, cancel, chooseFolder, clearFolder;
    private CancellationTokenSource? active;
    private string status = "Ready";
    public string Status { get => status; private set { status = value; Changed(nameof(Status)); } }
    public string? Folder { get; private set; }
    public ScanView Results { get; private set; } = new(null);
    public bool Busy => active != null;
    public ICommand Refresh => refresh;
    public ICommand Cancel => cancel;
    public ICommand ChooseFolder => chooseFolder;
    public ICommand ClearFolder => clearFolder;
    public event PropertyChangedEventHandler? PropertyChanged;

    public WorkspaceViewModel(IDesktopScan scan, Func<string?> pick)
    {
        this.scan = scan;
        refresh = new(async () => await RefreshAsync(), () => !Busy);
        cancel = new(CancelScan, () => active is { IsCancellationRequested: false });
        chooseFolder = new(() =>
        {
            try
            {
                if (pick() is string folder) Select(folder);
            }
            catch (Exception error) { Status = $"Folder selection failed. {error.Message}"; }
        }, () => !Busy);
        clearFolder = new(() => Select(null), () => !Busy && Folder != null);
    }

    private void Select(string? folder)
    {
        Folder = folder;
        Status = "Selection changed. Refresh to update results.";
        Changed(nameof(Folder));
        UpdateCommands();
    }

    public Task RestoreAsync() => RunAsync(restore: true);
    public Task RefreshAsync() => RunAsync(restore: false);

    private async Task RunAsync(bool restore)
    {
        if (Busy) return;
        using var source = new CancellationTokenSource();
        active = source;
        UpdateCommands();
        Status = restore ? "Loading saved results…" : "Starting refresh…";
        var progress = new Progress<string>(message =>
        {
            if (active == source && !source.IsCancellationRequested) Status = message;
        });
        try
        {
            var snapshot = restore ? await scan.RestoreAsync(source.Token)
                : await scan.RefreshAsync(Folder, progress, source.Token);
            if (snapshot == null) { Status = "Ready for first refresh"; return; }
            Results = await Task.Run(() => new ScanView(snapshot));
            Changed(nameof(Results));
            Folder = snapshot.Desktop?.Folder;
            Changed(nameof(Folder));
            Status = restore ? "Showing saved results" : "Refresh complete";
        }
        catch (OperationCanceledException) when (source.IsCancellationRequested)
        {
            Status = "Cancelled. Saved results unchanged.";
        }
        catch (Exception error)
        {
            Status = $"{(restore ? "Restore" : "Refresh")} failed. {error.Message}";
        }
        finally
        {
            active = null;
            UpdateCommands();
        }
    }

    private void CancelScan()
    {
        Status = "Cancelling…";
        active?.Cancel();
        UpdateCommands();
    }

    private void Changed(string name) => PropertyChanged?.Invoke(this, new(name));
    private void UpdateCommands()
    {
        Changed(nameof(Busy));
        refresh.Update();
        cancel.Update();
        chooseFolder.Update();
        clearFolder.Update();
    }

    private sealed class Command(Action action, Func<bool> enabled) : ICommand
    {
        public event EventHandler? CanExecuteChanged;
        public bool CanExecute(object? parameter) => enabled();
        public void Execute(object? parameter) { if (enabled()) action(); }
        public void Update() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
    }
}
