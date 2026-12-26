#if DEBUG
using System.IO;
using SDKChecker.Core;
using SDKChecker.Infrastructure.Storage;
using Xunit;

namespace SDKChecker.Desktop.Tests;

public class UpdatePreviewTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(null)]
    [InlineData(true)]
    public async Task OnlyCurrentUniqueCardCanPromptAndDecisionIsTransient(bool? answer)
    {
        var fixture = new UpdateSimulation();
        var prompts = 0;
        WorkspaceViewModel vm = null!;
        vm = new(fixture, fixture, () => null, () => null, card =>
        {
            prompts++;
            Assert.False(vm.Refresh.CanExecute(null));
            Assert.False(vm.Preview.CanExecute(card));
            return answer;
        }, fixture.Targets);
        await vm.RestoreAsync();
        Assert.False(vm.AllFixed);
        var results = vm.Results;
        var card = Assert.Single(results.Updates, c => c.CanPreview);
        Assert.Contains("WinGet (simulation) · Fixture.Node", card.Details);
        Assert.Contains(@"Inferred · C:\Fixture\App\package.json", card.Details);
        Assert.Contains("Incompatible · ^20 excludes 22.0.0", card.Details);
        Assert.Contains("Administrator rights required", card.Details);
        Assert.Contains(results.Updates, c => !c.CanPreview && c.Details.Contains("Ambiguous WinGet"));
        Assert.Contains(results.Updates, c => !c.CanPreview && c.Details.Contains("Advisory only"));
        foreach (var item in results.Updates)
        {
            Assert.Equal(item.CanPreview, vm.Preview.CanExecute(item));
            vm.Preview.Execute(item);
        }
        Assert.Equal(1, prompts);
        Assert.Contains(answer == true ? "Simulation confirmed" : "Preview cancelled", vm.Status);
        Assert.Contains("No update ran", vm.Status);
        Assert.Same(results, vm.Results);
        await vm.RefreshAsync();
        vm.Preview.Execute(card);
        Assert.Equal(1, prompts);
        Assert.Equal("Refresh complete", vm.Status);
    }

    private sealed class PendingScan(UpdateSimulation fixture) : IDesktopScan
    {
        public Task<ScanSnapshot?> RestoreAsync(CancellationToken token) => fixture.RestoreAsync(token);
        public Task<ScanSnapshot> RefreshAsync(ScanSettings settings, IProgress<string> progress, CancellationToken token)
            => new TaskCompletionSource<ScanSnapshot>().Task.WaitAsync(token);
    }

    [Fact]
    public async Task PreviewIsUnavailableDuringRefresh()
    {
        var fixture = new UpdateSimulation();
        var vm = new WorkspaceViewModel(new PendingScan(fixture), fixture, () => null, () => null,
            _ => throw new InvalidOperationException("Unexpected prompt"), fixture.Targets);
        await vm.RestoreAsync();
        var card = Assert.Single(vm.Results.Updates, c => c.CanPreview);
        var pending = vm.RefreshAsync();
        Assert.False(vm.Preview.CanExecute(card));
        vm.Preview.Execute(card);
        vm.Cancel.Execute(null);
        await pending;
        Assert.True(vm.Preview.CanExecute(card));
    }

    [Fact]
    public async Task TemporaryDatabaseRestoresImpactWithoutGrantingOwnership()
    {
        var dir = Directory.CreateTempSubdirectory("WI014-");
        try
        {
            var store = new SqliteScanStore(Path.Combine(dir.FullName, "fixture.db"));
            var snapshot = await new UpdateSimulation().RestoreAsync(default);
            Assert.True(await store.SaveAsync(snapshot!, ScanStatus.Successful, default));
            var view = new ScanView(await store.LoadLatestDesktopAsync(default));
            Assert.Equal(3, view.Updates.Count);
            Assert.All(view.Updates, c => Assert.False(c.CanPreview));
            Assert.Contains(view.Updates, c => c.Details.Contains("No verified WinGet owner") &&
                c.Details.Contains("Incompatible · ^20 excludes 22.0.0"));
        }
        finally { dir.Delete(true); }
    }
}
#endif
