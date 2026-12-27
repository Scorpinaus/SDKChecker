using System.ComponentModel;
using System.Windows.Input;
using SDKChecker.Core;

namespace SDKChecker.Desktop;

public sealed record Location(string Kind, string Path);

public sealed partial class WorkspaceViewModel : INotifyPropertyChanged
{
    private readonly IDesktopScan scan;
    private readonly IScanSettingsStore settingsStore;
    private readonly List<Command> commands = [];
    private CancellationTokenSource? active;
    private string status = "Ready";
    private ScanSettings settings = ScanSettings.InventoryOnly with { AllFixed = true };
    public string Status { get => status; private set { status = value; Changed(nameof(Status)); } }
    public ScanView Results { get; private set; } = new(null);
    public bool Busy => active != null;
    public bool CanEdit => !Busy && !reviewing;
    public bool OnlineChecks
    {
        get => settings.OnlineChecks;
        set { if (!Busy && value != OnlineChecks) Select(settings with { OnlineChecks = value }); }
    }
    public string PublicPackages
    {
        get => settings.PublicPackages;
        set { if (!Busy && value != PublicPackages) Select(settings with { PublicPackages = value }); }
    }
    public string PhpZipRoots
    {
        get => settings.PhpZipRoots;
        set { if (CanEdit && value != PhpZipRoots) Select(settings with { PhpZipRoots = value }); }
    }

    public string MavenToolchainsPath
    {
        get => settings.MavenToolchainsPath ?? "";
        set { if (CanEdit && value != MavenToolchainsPath) Select(settings with { MavenToolchainsPath = value }); }
    }
    public bool AllFixed
    {
        get => settings.AllFixed;
        set { if (!Busy && value != AllFixed) Select(settings with { AllFixed = value }); }
    }
    public IEnumerable<Location> Locations => settings.Roots.Select(p => new Location("Folder", p))
        .Concat(settings.Exclusions.Select(p => new Location("Exclude", p)))
        .Concat(settings.Pins.Select(p => new Location("Pin", p)));
    public string Scope => (AllFixed ? "All ready fixed drives · " : "") +
        $"{settings.Roots.Count} folders · {settings.Exclusions.Count} exclusions · {settings.Pins.Count} pins";
    public ICommand Refresh { get; }
    public ICommand Preview { get; }
    public ICommand Cancel { get; }
    public ICommand ChooseFolder { get; }
    public ICommand ClearFolder { get; }
    public ICommand Exclude { get; }
    public ICommand Pin { get; }
    public ICommand Remove { get; }
    public ICommand Save { get; }
    public event PropertyChangedEventHandler? PropertyChanged;

    private IReadOnlyList<WinGetTarget> targets;
    private bool reviewing;

    public WorkspaceViewModel(IDesktopScan scan, IScanSettingsStore settingsStore,
        Func<string?> pickFolder, Func<string?> pickProject,
        Func<ResultCard, bool?>? confirm = null, IReadOnlyList<WinGetTarget>? simulatedTargets = null,
        UpdateExecution? execution = null)
    {
        this.scan = scan;
        this.settingsStore = settingsStore;
        targets = simulatedTargets?.ToArray() ?? [];
        this.confirm = confirm;
        this.execution = execution;
        var preview = new Command(async item => await ReviewAsync((ResultCard)item!), CanReview);
        commands.Add(preview);
        Preview = preview;
        Refresh = Bind(async _ => await RefreshAsync());
        Cancel = Bind(_ => CancelOperation(), () => active is { IsCancellationRequested: false });
        ChooseFolder = Bind(_ => Pick(pickFolder, path => settings with { Roots = Add(settings.Roots, path) }));
        Exclude = Bind(_ => Pick(pickFolder, path => settings with { Exclusions = Add(settings.Exclusions, path) }));
        Pin = Bind(_ => Pick(pickProject, path => settings with { Pins = Add(settings.Pins, path) }));
        ClearFolder = Bind(_ => Select(settings with { AllFixed = false, Roots = [] }));
        Remove = Bind(item =>
        {
            if (item is not Location location) return;
            Select(location.Kind switch
            {
                "Pin" => settings with { Pins = settings.Pins.Except([location.Path]).ToArray() },
                "Exclude" => settings with { Exclusions = settings.Exclusions.Except([location.Path]).ToArray() },
                _ => settings with { Roots = settings.Roots.Except([location.Path]).ToArray() }
            });
        });
        Save = Bind(async _ => await SaveAsync());
    }

    private ICommand Bind(Action<object?> action, Func<bool>? enabled = null)
    {
        var command = new Command(action, _ => enabled?.Invoke() ?? CanEdit);
        commands.Add(command);
        return command;
    }

    private static string[] Add(IReadOnlyList<string> paths, string path) =>
        paths.Append(path).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

    private void Pick(Func<string?> picker, Func<string, ScanSettings> change)
    {
        try { if (picker() is string path) Select(change(path)); }
        catch (Exception error) { Status = $"Selection failed. {error.Message}"; }
    }

    private void Select(ScanSettings value)
    {
        settings = value;
        Status = "Selection changed. Save or refresh to remember it.";
        Changed(nameof(AllFixed));
        Changed(nameof(OnlineChecks));
        Changed(nameof(PublicPackages));
        Changed(nameof(PhpZipRoots));
        Changed(nameof(MavenToolchainsPath));
        Changed(nameof(Locations));
        Changed(nameof(Scope));
    }

    private enum Operation { Restore, Refresh, Save }
    public Task RestoreAsync() => RunAsync(Operation.Restore);
    public Task RefreshAsync() => RunAsync(Operation.Refresh);
    public Task SaveAsync() => RunAsync(Operation.Save);

    private async Task RunAsync(Operation operation)
    {
        if (!CanEdit) return;
        using var source = new CancellationTokenSource();
        active = source;
        UpdateCommands();
        Status = $"{operation}…";
        var progress = new Progress<string>(message =>
        {
            if (active == source && !source.IsCancellationRequested) Status = message;
        });
        try
        {
            ScanSnapshot? snapshot;
            if (operation == Operation.Restore)
            {
                snapshot = await scan.RestoreAsync(source.Token);
                var saved = await settingsStore.LoadSettingsAsync(source.Token);
                Select(saved ?? snapshot?.Desktop?.Settings ?? (snapshot?.Desktop?.Folder is string folder
                    ? ScanSettings.ForFolder(folder) : snapshot == null ? settings : ScanSettings.InventoryOnly));
                if (snapshot == null) { Status = "Review Settings before the first refresh."; return; }
            }
            else
            {
                await settingsStore.SaveSettingsAsync(settings, source.Token);
                if (operation == Operation.Save) { Status = "Settings saved."; return; }
                snapshot = await scan.RefreshAsync(settings, progress, source.Token);
            }
            Results = await Task.Run(() => new ScanView(snapshot, targets));
            Changed(nameof(Results));
            Status = operation == Operation.Restore ? "Showing saved results" : "Refresh complete";
            if (operation == Operation.Restore && execution != null) await LoadHistoryAsync(source.Token);
        }
        catch (OperationCanceledException) when (source.IsCancellationRequested)
        {
            Status = "Cancelled. Saved results unchanged.";
        }
        catch (Exception error) { Status = $"{operation} failed. {error.Message}"; }
        finally
        {
            active = null;
            UpdateCommands();
        }
    }

    private void CancelOperation()
    {
        Status = "Cancelling…";
        active?.Cancel();
        UpdateCommands();
    }

    private void Changed(string name) => PropertyChanged?.Invoke(this, new(name));
    private void UpdateCommands()
    {
        Changed(nameof(Busy));
        Changed(nameof(CanEdit));
        foreach (var command in commands) command.Update();
    }

    private sealed class Command(Action<object?> action, Func<object?, bool> enabled) : ICommand
    {
        public event EventHandler? CanExecuteChanged;
        public bool CanExecute(object? parameter) => enabled(parameter);
        public void Execute(object? parameter) { if (enabled(parameter)) action(parameter); }
        public void Update() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
    }
}
