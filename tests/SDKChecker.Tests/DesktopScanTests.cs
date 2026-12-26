using Microsoft.Data.Sqlite;
using SDKChecker.Core;
using SDKChecker.Infrastructure;
using SDKChecker.Infrastructure.DotNet;
using SDKChecker.Infrastructure.Storage;
using Xunit;

namespace SDKChecker.Tests;

public sealed class DesktopScanTests : IDisposable, IProgress<string>
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory();
    private readonly List<string> stages = [];
    private readonly Detector detector = new();
    private string Database => Path.Combine(root.FullName, "test.db");
    private string Folder => root.CreateSubdirectory("selected").FullName;
    private const string Pin = """{"sdk":{"version":"10.0.303","rollForward":"disable"}}""";

    public void Dispose() => root.Delete(true);
    void IProgress<string>.Report(string value) => stages.Add(value);

    private sealed class Detector : IInstallationDetector
    {
        public int Calls;
        public bool Duplicate;
        public bool Fail;
        public TaskCompletionSource? Entered;
        public async Task<IReadOnlyList<InstallationObservation>> DetectAsync(string environmentId, CancellationToken token)
        {
            Calls++;
            if (Entered != null)
            {
                Entered.TrySetResult();
                await Task.Delay(Timeout.Infinite, token);
            }
            if (Fail) throw new IOException("Unavailable host");
            var row = new InstallationObservation(new(environmentId, "dotnet-sdk", "sdk"), "10.0.303", "sdk", "host");
            return Duplicate ? [row, row with { Id = new(environmentId, "dotnet-sdk", "second") }] : [row];
        }
    }

    private DesktopScan Open() => new(new TechnologyRegistry(TechnologyRegistry.BuiltIn.Entries.Select(t =>
        t with { Detector = t.Id == "dotnet-sdk" ? detector : new EmptyDetector() })),
        new ProjectDiscovery(), new SqliteScanStore(Database));

    private sealed class EmptyDetector : IInstallationDetector
    {
        public Task<IReadOnlyList<InstallationObservation>> DetectAsync(string environmentId, CancellationToken token)
            => Task.FromResult<IReadOnlyList<InstallationObservation>>([]);
    }

    private void Fixture()
    {
        File.WriteAllText(Path.Combine(Folder, "Demo.csproj"),
            "<Project><PropertyGroup><TargetFrameworks>net8.0;net10.0</TargetFrameworks></PropertyGroup></Project>");
        File.WriteAllText(Path.Combine(Folder, "global.json"), Pin);
    }

    [Fact]
    public async Task ReopenRestoresLinksErrorsAndFrameworksWithoutDiscoveryOrFiles()
    {
        Fixture();
        File.WriteAllText(Path.Combine(Folder, "Broken.fsproj"), "<");
        Assert.Null(await Open().RestoreAsync(default));
        var saved = await Open().RefreshAsync(ScanSettings.ForFolder(Folder), this, default);
        Assert.Contains("Searching selected locations…", stages);
        Assert.Contains("Saving", stages.Last());
        Directory.Delete(Folder, true);
        detector.Fail = true;
        var loaded = (await Open().RestoreAsync(default))!;
        Assert.Equal(1, detector.Calls);
        Assert.Equal(saved.CompletedAt, loaded.CompletedAt);
        var projects = loaded.Desktop!.Projects;
        Assert.Equal(2, projects.Count);
        var match = projects.Single(p => p.Match.Status == SdkMatchStatus.Inferred);
        Assert.Equal(["net8.0", "net10.0"], match.Project.TargetFrameworks.ToArray());
        Assert.Equal("disable", match.Project.Sdk!.RollForward);
        Assert.Equal(Assert.Single(saved.ProjectLinks), match.Match.Link);
        Assert.Equal(match.Match.Link, Assert.Single(loaded.ProjectLinks));
        Assert.Contains(projects, p => p.Match.Status == SdkMatchStatus.InvalidManifest && p.Match.Link == null);
    }

    [Fact]
    public async Task ScopeExcludesParentsAndIncludesDescendantsAndPreservesOtherFolders()
    {
        Fixture();
        File.Move(Path.Combine(Folder, "global.json"), Path.Combine(root.FullName, "global.json"));
        File.WriteAllText(Path.Combine(Directory.CreateDirectory(Path.Combine(Folder, "nested")).FullName, "A.vbproj"), "<Project/>");
        var first = await Open().RefreshAsync(ScanSettings.ForFolder(Folder), this, default);
        Assert.Equal(2, first.Desktop!.Projects.Count);
        Assert.All(first.Desktop.Projects, p => Assert.Equal(SdkMatchStatus.MissingPin, p.Match.Status));
        await Open().RefreshAsync(ScanSettings.InventoryOnly, this, default);
        var restored = (await Open().RestoreAsync(default))!.Desktop!;
        Assert.Empty(restored.Settings!.Roots);
        Assert.Equal(2, restored.Projects.Count);
        Assert.All(restored.Projects, p => Assert.True(p.Stale));
    }

    [Fact]
    public async Task AmbiguityRestoresBothCanonicalCandidatesWithoutLink()
    {
        Fixture();
        detector.Duplicate = true;
        await Open().RefreshAsync(ScanSettings.ForFolder(Folder), this, default);
        var restored = (await Open().RestoreAsync(default))!;
        var match = Assert.Single(restored.Desktop!.Projects).Match;
        Assert.Equal(SdkMatchStatus.Ambiguous, match.Status);
        Assert.Equal(restored.Observations.Select(o => o.Id), match.Candidates);
        Assert.Empty(restored.ProjectLinks);
    }

    [Fact]
    public async Task OverlapCancellationAndFailureKeepLastCommit()
    {
        Fixture();
        var scan = Open();
        var original = await scan.RefreshAsync(ScanSettings.ForFolder(Folder), this, default);
        detector.Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using var cancel = new CancellationTokenSource();
        var pending = scan.RefreshAsync(ScanSettings.InventoryOnly, this, cancel.Token);
        await detector.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await Assert.ThrowsAsync<InvalidOperationException>(() => scan.RefreshAsync(ScanSettings.InventoryOnly, this, default));
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        detector.Entered = null;
        detector.Fail = true;
        await Assert.ThrowsAsync<IOException>(() => scan.RefreshAsync(ScanSettings.InventoryOnly, this, default));
        detector.Fail = false;

        Assert.Equal(original.CompletedAt, (await Open().RestoreAsync(default))!.CompletedAt);
    }

    [Fact]
    public async Task MissingRootRestoresStaleEvidenceWithoutCurrentLinks()
    {
        Fixture();
        var scope = ScanSettings.ForFolder(Folder);
        var saved = await Open().RefreshAsync(scope, this, default);
        Directory.Delete(Folder, true);
        await Open().RefreshAsync(scope, this, default);
        var restored = (await Open().RestoreAsync(default))!;
        var old = Assert.Single(restored.Desktop!.Projects);
        Assert.True(old.Stale);
        Assert.Equal(Assert.Single(saved.ProjectLinks), old.Match.Link);
        Assert.Single(restored.Desktop.Skipped);
        Assert.Empty(restored.ProjectLinks);
    }

    [Fact]
    public async Task PreNodeSnapshotStillRestoresSettingsAndMatch()
    {
        Fixture();
        var original = await Open().RefreshAsync(ScanSettings.ForFolder(Folder), this, default);
        Execute("UPDATE desktop_results SET details_v1 = json_remove(details_v1, '$.Projects[0].Project.Node', '$.Projects[0].Project.Java')");
        detector.Fail = true;
        var loaded = (await Open().RestoreAsync(default))!;
        Assert.Equal(Folder, Assert.Single(loaded.Desktop!.Settings!.Roots));
        var result = Assert.Single(loaded.Desktop.Projects);
        Assert.Null(result.Project.Node);
        Assert.Null(result.Project.Java);
        Assert.Equal("10.0.303", result.Project.Sdk!.Version);
        Assert.Equal(Assert.Single(original.ProjectLinks), result.Match.Link);
    }

    private void Execute(string sql)
    {
        using var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Database, Pooling = false }.ToString());
        db.Open();
        using var command = db.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    [Fact]
    public async Task UpgradePreservesLegacyRowsAndDetailsInsertFailureRollsBack()
    {
        var store = new SqliteScanStore(Database);
        var now = DateTimeOffset.UtcNow;
        await store.SaveAsync(new("legacy", now, now, [], []), ScanStatus.Successful, default);
        Execute("DROP TABLE desktop_results; DROP TABLE java_observations");
        Assert.Null(await Open().RestoreAsync(default));
        Assert.Equal(now, (await store.LoadAsync("legacy", default))!.CompletedAt);
        Fixture();
        var original = await Open().RefreshAsync(ScanSettings.ForFolder(Folder), this, default);
        Execute("CREATE TRIGGER test BEFORE INSERT ON desktop_results BEGIN SELECT RAISE(ABORT,'fail'); END;");
        File.Delete(Path.Combine(Folder, "global.json"));
        await Assert.ThrowsAsync<SqliteException>(() => Open().RefreshAsync(ScanSettings.ForFolder(Folder), this, default));
        var restored = (await Open().RestoreAsync(default))!;
        Assert.Equal(original.CompletedAt, restored.CompletedAt);
        Assert.Equal(Assert.Single(original.ProjectLinks), Assert.Single(restored.Desktop!.Projects).Match.Link);
    }
}
