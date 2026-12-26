#if DEBUG
using System.IO;
using SDKChecker.Core;
using SDKChecker.Infrastructure.Storage;
using Xunit;

namespace SDKChecker.Desktop.Tests;

public class UpdateExecutionTests : IDisposable
{
    private readonly DirectoryInfo directory = Directory.CreateTempSubdirectory("WI015-");
    private SqliteScanStore Store => new(Path.Combine(directory.FullName, "simulation.db"));
    public void Dispose() => directory.Delete(true);

    private WorkspaceViewModel Workspace(UpdateSimulation fixture, Func<ResultCard, bool?> confirm) =>
        new(fixture, fixture, () => null, () => null, confirm, fixture.Targets, new(fixture, Store));

    [Theory]
    [InlineData(SimulationMode.Success, UpdateOutcome.Verified, "Verified by rescan")]
    [InlineData(SimulationMode.Failure, UpdateOutcome.ExecutionFailed, "exit 42")]
    [InlineData(SimulationMode.Mismatch, UpdateOutcome.Mismatch, "Verification mismatch")]
    [InlineData(SimulationMode.Changed, UpdateOutcome.Changed, "Target changed")]
    public async Task OutcomeAndHistorySurviveRestartWithoutRestoringApproval(
        SimulationMode mode, UpdateOutcome expected, string message)
    {
        var vm = Workspace(new(mode), _ => true);
        await vm.RestoreAsync();
        var card = Assert.Single(vm.Results.Updates, c => c.CanPreview);
        await vm.ReviewAsync(card);
        Assert.Contains(message, vm.Status);
        Assert.DoesNotContain("fixture-secret", vm.Status);
        Assert.Contains(message, Assert.Single(vm.History));
        var attempt = Assert.Single(await Store.RecentAsync(default));
        Assert.Equal(expected, attempt.Outcome);
        Assert.Equal(card.PreviewTarget, attempt.Target);
        Assert.DoesNotContain("fixture-secret", System.Text.Encoding.UTF8.GetString(
            await File.ReadAllBytesAsync(Path.Combine(directory.FullName, "simulation.db"))));
        if (mode == SimulationMode.Success)
        {
            Assert.DoesNotContain(vm.Results.Updates, c => c.CanPreview);
            Assert.Contains(vm.Results.Installed, c => (c.Title + c.Details).Contains("22.0.0"));
            await vm.RefreshAsync();
            Assert.DoesNotContain(vm.Results.Updates, c => c.CanPreview);
        }
        if (mode == SimulationMode.Changed) Assert.Null(attempt.ExitCode);
        var restored = Workspace(new(), _ => false);
        await restored.RestoreAsync();
        Assert.Equal(vm.History, restored.History);
        await restored.ReviewAsync(Assert.Single(restored.Results.Updates, c => c.CanPreview));
        Assert.Contains("Preview cancelled", restored.Status);
        Assert.Single(await Store.RecentAsync(default));
    }

    [Fact]
    public async Task ActiveUpdateExcludesScansAndFurtherPromptsUntilCancellationIsRecorded()
    {
        var prompts = 0;
        var vm = Workspace(new(delayMs: Timeout.Infinite), _ => ++prompts == 1);
        await vm.RestoreAsync();
        var card = Assert.Single(vm.Results.Updates, c => c.CanPreview);
        var pending = vm.ReviewAsync(card);
        Assert.True(vm.Updating);
        Assert.False(vm.Refresh.CanExecute(null));
        Assert.False(vm.Preview.CanExecute(card));
        await vm.RefreshAsync();
        await vm.ReviewAsync(card);
        Assert.Equal(1, prompts);
        vm.Cancel.Execute(null);
        await pending;
        Assert.True(vm.CanEdit);
        Assert.Equal(UpdateOutcome.Cancelled, Assert.Single(await Store.RecentAsync(default)).Outcome);
        await vm.ReviewAsync(card);
        Assert.Equal(2, prompts);
        Assert.Single(await Store.RecentAsync(default));
    }
}
#endif
