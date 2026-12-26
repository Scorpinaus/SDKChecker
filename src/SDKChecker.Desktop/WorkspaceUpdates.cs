using SDKChecker.Core;

namespace SDKChecker.Desktop;

public sealed partial class WorkspaceViewModel
{
    private readonly Func<ResultCard, bool?>? confirm;
    private readonly UpdateExecution? execution;
    public IReadOnlyList<string> History { get; private set; } = [];
    public bool HasHistory => History.Count > 0;
    public bool Updating { get; private set; }

    private bool CanReview(object? item) => CanEdit && confirm != null && item is ResultCard { CanPreview: true } &&
        Results.Updates.Any(current => ReferenceEquals(current, item));

    public async Task ReviewAsync(ResultCard card)
    {
        if (!CanReview(card)) return;
        reviewing = true;
        using var source = new CancellationTokenSource();
        UpdateCommands();
        try
        {
            if (confirm!(card) != true) { Status = "Preview cancelled. No update ran."; return; }
            var target = card.PreviewTarget!;
            if (execution == null)
            {
                Status = $"Simulation confirmed for {target.PackageId}. No update ran.";
                return;
            }
            active = source;
            Updating = true;
            UpdateCommands();
            Status = $"Simulating {target.PackageId} · checking target, running and verifying…";
            var result = await execution.ExecuteAsync(target, true, source.Token);
            if (result == null) { Status = "Another simulation is running."; return; }
            if (result.Observation is { } probe)
            {
                targets = probe.Targets;
                Results = new ScanView(probe.Snapshot, targets);
                Changed(nameof(Results));
            }
            Status = Describe(result.Attempt) + (result.Saved ? "" : " Final history write failed.");
            active = null;
            UpdateCommands();
            await LoadHistoryAsync(CancellationToken.None);
        }
        catch (Exception) { Status = "Simulation unavailable. Check history and refresh before retrying."; }
        finally
        {
            active = null;
            Updating = reviewing = false;
            UpdateCommands();
        }
    }

    private async Task LoadHistoryAsync(CancellationToken token)
    {
        try
        {
            History = (await execution!.RecentAsync(token))
                .Select(a => $"{a.Started.LocalDateTime:g} · {Describe(a)}").ToArray();
            Changed(nameof(History));
            Changed(nameof(HasHistory));
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception) { Status += " Simulation history unavailable."; }
    }

    private static string Describe(UpdateAttempt attempt)
    {
        var message = attempt.Outcome switch
        {
            UpdateOutcome.Verified => "Verified by rescan",
            UpdateOutcome.Changed => "Target changed. No update ran",
            UpdateOutcome.Cancelled => "Cancelled. Refresh to check installation",
            UpdateOutcome.ExecutionFailed => "Execution failed",
            UpdateOutcome.RecheckFailed => "Target check failed. No update ran",
            UpdateOutcome.Mismatch => "Verification mismatch. Refresh before retrying",
            UpdateOutcome.VerificationFailed => "Verification failed. Refresh to check installation",
            _ => "Incomplete. Outcome unknown"
        };
        var target = attempt.Target;
        return $"Simulation · {target.PackageId} {target.Installed} → {target.Proposed} · {message}" +
            (attempt.ExitCode is int code ? $" · exit {code}" : "") +
            (attempt.OutputRedacted ? " · output redacted" : "");
    }
}
