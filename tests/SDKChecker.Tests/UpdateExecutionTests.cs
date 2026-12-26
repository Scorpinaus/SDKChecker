using System.Text.Json;
using SDKChecker.Core;
using Xunit;

namespace SDKChecker.Tests;

public class UpdateExecutionTests : ISimulatedWinGet, IUpdateHistory
{
    private static readonly InstallationId Id = new("windows", "nodejs", @"C:\fixture\node.exe");
    private static readonly WinGetTarget Target = new(Id, "Example.Node", "winget", "machine", "1.0.0", "2.0.0", true, true);
    private readonly List<UpdateAttempt> writes = [];
    private int scans, runs, failWrite;
    private Func<int, UpdateProbe> probe = n => Snapshot(n == 1 ? Target : Target with { Installed = Target.Proposed });
    private Func<CancellationToken, Task<ProcessResult>> run = _ => Task.FromResult(new ProcessResult(0, "", ""));

    private static UpdateProbe Snapshot(WinGetTarget owner, string? version = null)
    {
        var now = DateTimeOffset.UtcNow;
        var row = new UpdateRow(new("nodejs", "nodejs"), Id.CanonicalLocation, Target.Installed, null,
            new(VersionStatus.Outdated, Target.Proposed, Target.Proposed), "fixture", now)
            { Target = Id, Impact = "Unknown" };
        return new(new("fixture", now, now, [new(Id, version ?? owner.Installed, Id.CanonicalLocation, "fixture")], [])
            { Desktop = new(null, []) { Releases = new([], [row]) } }, [owner]);
    }

    public Task<UpdateProbe> RescanAsync(CancellationToken token) => Task.FromResult(probe(++scans));
    public Task<ProcessResult> RunAsync(WinGetTarget target, CancellationToken token)
    {
        runs++;
        return run(token);
    }

    Task IUpdateHistory.RecordAsync(UpdateAttempt attempt)
    {
        if (writes.Count + 1 == failWrite) throw new IOException("secret");
        writes.Add(attempt);
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<UpdateAttempt>> RecentAsync(CancellationToken token) =>
        Task.FromResult<IReadOnlyList<UpdateAttempt>>(writes);

    private Task<UpdateResult?> Execute() => new UpdateExecution(this, this).ExecuteAsync(Target, true, default);

    [Fact]
    public async Task NoConfirmationMeansNoWork()
    {
        Assert.Null(await new UpdateExecution(this, this).ExecuteAsync(Target, false, default));
        Assert.Empty(writes);
        Assert.Equal(0, scans + runs);
    }

    [Fact]
    public async Task EveryIdentityAndVersionMustStillMatch()
    {
        UpdateProbe[] changed = [
            Snapshot(Target with { PackageId = "Other" }),
            Snapshot(Target with { Installation = new("windows", "nodejs", "other") }),
            Snapshot(Target with { Source = "another" }),
            Snapshot(Target with { Scope = "user" }),
            Snapshot(Target with { OwnershipVerified = false }),
            Snapshot(Target with { RequiresElevation = null }),
            Snapshot(Target with { Installed = "1.1.0" }),
            Snapshot(Target with { Proposed = "3.0.0" }),
            Snapshot(Target, "1.0.1"),
            Snapshot(Target) with { Targets = [] },
            Snapshot(Target) with { Targets = [Target, Target] }
        ];
        foreach (var value in changed)
        {
            probe = _ => value;
            Assert.Equal(UpdateOutcome.Changed, (await Execute())!.Attempt.Outcome);
        }
        Assert.Equal(0, runs);
    }

    [Fact]
    public async Task ExitZeroCannotSubstituteForFreshOwnershipAndObservedVersion()
    {
        var after = Target with { Installed = Target.Proposed };
        UpdateProbe[] invalid = [
            Snapshot(Target), Snapshot(after, "1.0.0"), Snapshot(after with { OwnershipVerified = false }),
            Snapshot(after with { Source = "unknown" }), Snapshot(after) with { Targets = [after, after] },
            Snapshot(after) with { Snapshot = Snapshot(after).Snapshot with { Observations = [] } }
        ];
        foreach (var value in invalid)
        {
            scans = 0;
            probe = n => n == 1 ? Snapshot(Target) : value;
            Assert.Equal(UpdateOutcome.Mismatch, (await Execute())!.Attempt.Outcome);
            Assert.Equal(2, scans);
        }
    }

    [Theory]
    [InlineData(1, UpdateOutcome.RecheckFailed)]
    [InlineData(2, UpdateOutcome.VerificationFailed)]
    [InlineData(0, UpdateOutcome.ExecutionFailed)]
    public async Task ExceptionsKeepOnlyStage(int failScan, UpdateOutcome expected)
    {
        probe = n => n == failScan ? throw new IOException("secret") : Snapshot(Target);
        if (failScan == 0) run = _ => throw new IOException("secret");
        Assert.Equal(expected, (await Execute())!.Attempt.Outcome);
        Assert.DoesNotContain("secret", JsonSerializer.Serialize(writes));
        Assert.Equal(failScan == 1 ? 0 : 1, runs);
    }

    [Fact]
    public async Task RawOutputNeverReachesHistory()
    {
        run = _ => Task.FromResult(new ProcessResult(-1, "Authorization: Bearer secret\nhttps://secret@host",
            @"C:\Users\secret\path password=secret"));
        var result = await Execute();
        Assert.Equal(UpdateOutcome.ExecutionFailed, result!.Attempt.Outcome);
        Assert.Equal(-1, result.Attempt.ExitCode);
        Assert.True(result.Attempt.OutputRedacted);
        Assert.DoesNotContain("secret", JsonSerializer.Serialize(writes));
        Assert.Equal(1, scans);
    }

    [Fact]
    public async Task CancellationDuringVerificationCannotReportSuccess()
    {
        using var source = new CancellationTokenSource();
        probe = n =>
        {
            if (n == 2) source.Cancel();
            return Snapshot(n == 1 ? Target : Target with { Installed = Target.Proposed });
        };
        var result = await new UpdateExecution(this, this).ExecuteAsync(Target, true, source.Token);
        Assert.Equal(UpdateOutcome.Cancelled, result!.Attempt.Outcome);
        Assert.Null(result.Observation);
        Assert.Equal(result.Attempt, writes.Last());
    }

    [Fact]
    public async Task SingleFlightThroughCancellationThenFreshConfirmation()
    {
        using var source = new CancellationTokenSource();
        var execution = new UpdateExecution(this, this);
        run = token => new TaskCompletionSource<ProcessResult>().Task.WaitAsync(token);
        var pending = execution.ExecuteAsync(Target, true, source.Token);
        Assert.Null(await execution.ExecuteAsync(Target, true, default));
        source.Cancel();
        Assert.Equal(UpdateOutcome.Cancelled, (await pending)!.Attempt.Outcome);
        Assert.Equal(1, runs);
        Assert.Equal(1, scans);
        Assert.Equal(writes.First().Id, writes.Last().Id);
        Assert.Null(await execution.ExecuteAsync(Target, false, default));
        Assert.Equal(UpdateOutcome.Cancelled, (await execution.ExecuteAsync(Target, true, source.Token))!.Attempt.Outcome);
        Assert.Equal(1, runs);
    }

    [Fact]
    public async Task HistoryFailureBeforeLaunchBlocksAndAfterLaunchLeavesIncomplete()
    {
        failWrite = 1;
        await Assert.ThrowsAsync<IOException>(Execute);
        Assert.Equal(0, runs);
        failWrite = 2;
        var result = await Execute();
        Assert.False(result!.Saved);
        Assert.Equal(UpdateOutcome.Verified, result.Attempt.Outcome);
        Assert.Equal(UpdateOutcome.Incomplete, Assert.Single(writes).Outcome);
    }
}
