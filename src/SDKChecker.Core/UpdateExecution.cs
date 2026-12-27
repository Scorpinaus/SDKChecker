namespace SDKChecker.Core;

public sealed record UpdateProbe(ScanSnapshot Snapshot, IReadOnlyList<WinGetTarget> Targets);
public sealed record ProcessResult(int ExitCode, string Stdout, string Stderr);

public interface ISimulatedWinGet
{
    Task<UpdateProbe> RescanAsync(CancellationToken token);
    Task<ProcessResult> RunAsync(WinGetTarget target, CancellationToken token);
}

public enum UpdateOutcome
{
    Incomplete, Changed, Cancelled, RecheckFailed, ExecutionFailed, VerificationFailed, Mismatch, Verified
}

// Never retain free-form process output or exception messages. Only structured diagnostics cross this boundary.
public sealed record UpdateAttempt(Guid Id, DateTimeOffset Started, WinGetTarget Target,
    UpdateOutcome Outcome = UpdateOutcome.Incomplete, int? ExitCode = null, bool OutputRedacted = false);

public interface IUpdateHistory
{
    Task RecordAsync(UpdateAttempt attempt);
    Task<IReadOnlyList<UpdateAttempt>> RecentAsync(CancellationToken token);
}

public sealed record UpdateResult(UpdateAttempt Attempt, UpdateProbe? Observation, bool Saved);

public sealed class UpdateExecution(ISimulatedWinGet provider, IUpdateHistory history)
{
    private int running;
    public Task<IReadOnlyList<UpdateAttempt>> RecentAsync(CancellationToken token) => history.RecentAsync(token);

    public async Task<UpdateResult?> ExecuteAsync(WinGetTarget target, bool confirmed, CancellationToken token)
    {
        if (!confirmed || target.Installation.TechnologyId is "java" or CppProject.Id or ComposerProject.Id or PhpVersion.Id or FlutterProject.Id or DartProject.Id or RustVersion.Id or GoVersion.Id or GradleVersion.Id or MavenVersion.TechnologyId ||
            Interlocked.CompareExchange(ref running, 1, 0) != 0) return null;
        try
        {
            var attempt = new UpdateAttempt(Guid.NewGuid(), DateTimeOffset.UtcNow, target);
            // Reserve a durable record before execution. An interrupted attempt never implies success.
            await history.RecordAsync(attempt);
            var failure = UpdateOutcome.RecheckFailed;
            UpdateProbe? observation = null;
            UpdateOutcome outcome;
            try
            {
                token.ThrowIfCancellationRequested();
                var before = await provider.RescanAsync(token);
                token.ThrowIfCancellationRequested();
                if (!StillEligible(target, before))
                {
                    observation = before;
                    outcome = UpdateOutcome.Changed;
                }
                else
                {
                    failure = UpdateOutcome.ExecutionFailed;
                    token.ThrowIfCancellationRequested();
                    var result = await provider.RunAsync(target, token);
                    attempt = attempt with { ExitCode = result.ExitCode,
                        OutputRedacted = result.Stdout.Length != 0 || result.Stderr.Length != 0 };
                    token.ThrowIfCancellationRequested();
                    outcome = UpdateOutcome.ExecutionFailed;
                    if (result.ExitCode == 0)
                    {
                        failure = UpdateOutcome.VerificationFailed;
                        observation = await provider.RescanAsync(token);
                        token.ThrowIfCancellationRequested();
                        outcome = Verified(target, observation) ? UpdateOutcome.Verified : UpdateOutcome.Mismatch;
                    }
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                outcome = UpdateOutcome.Cancelled;
                observation = null;
            }
            catch (Exception)
            {
                outcome = failure;
                observation = null;
                attempt = attempt with { OutputRedacted = true };
            }

            attempt = attempt with { Outcome = outcome };
            try { await history.RecordAsync(attempt); }
            catch (Exception) { return new(attempt, observation, false); }
            return new(attempt, observation, true);
        }
        finally { Interlocked.Exchange(ref running, 0); }
    }

    private static bool StillEligible(WinGetTarget target, UpdateProbe probe)
    {
        var tool = Inventory.FromObservations(probe.Snapshot.Observations).SingleOrDefault(i => i.Id == target.Installation);
        var rows = probe.Snapshot.Desktop?.Releases?.Rows.Where(r => r.Target == target.Installation).ToArray();
        return rows is { Length: > 0 } && rows.All(row => UpdatePreview.Evaluate(row, tool, probe.Targets).Target == target);
    }

    private static bool Verified(WinGetTarget target, UpdateProbe probe)
    {
        var observed = probe.Snapshot.Observations.Where(o => o.Id == target.Installation).ToArray();
        var owners = probe.Targets.Where(t => t.Installation == target.Installation).ToArray();
        if (owners.Length != 1 || observed.Length == 0) return false;
        var owner = owners[0];
        // A subsequent offer or its privilege requirements may differ after installation.
        return owner.OwnershipVerified && owner.PackageId == target.PackageId &&
            owner.Source == target.Source && owner.Scope == target.Scope &&
            UpdatePreview.UniquePackage(owner, probe.Targets) && owner.Installed == target.Proposed &&
            observed.All(o => o.Version == target.Proposed);
    }
}
