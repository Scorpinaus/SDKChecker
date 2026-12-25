using System.Collections;
using Microsoft.Data.Sqlite;
using SDKChecker.Core;
using SDKChecker.Infrastructure.Storage;
using Xunit;

namespace SDKChecker.Tests;

public sealed class SqliteScanStoreTests : IDisposable
{
    private readonly DirectoryInfo directory = Directory.CreateTempSubdirectory("SDKChecker-");
    private string PathToDb => Path.Combine(directory.FullName, "nested", "scan.db");
    private IScanStore Open() => new SqliteScanStore(PathToDb);
    public void Dispose() => directory.Delete(recursive: true);

    private static readonly InstallationObservation Sdk = new(
        new("windows", "dotnet-sdk", @"C:\sdk\10.0.100-preview.2"),
        "10.0.100-preview.2", @"C:\sdk\10.0.100-preview.2", @"C:\dotnet.exe --list-sdks")
        { Architecture = "x64", ComponentName = ".NET SDK" };

    private static ScanSnapshot Sample()
    {
        var start = new DateTimeOffset(2026, 12, 25, 10, 0, 0, TimeSpan.FromMinutes(330)).AddTicks(1234);
        var other = new InstallationId("windows", "dotnet-sdk", @"D:\sdk\10.0.100-preview.2");
        return new("local", start, start.AddSeconds(4),
            [
                Sdk,
                Sdk with { ObservedLocation = @"C:\alias", Source = "PATH", Version = null, Architecture = null, ComponentName = null },
                Sdk with { Id = other, ObservedLocation = other.CanonicalLocation, Architecture = "x86" },
                new(new("windows", "dotnet-runtime", @"C:\shared\Microsoft.NETCore.App\10.0.11"),
                    "10.0.11", @"C:\shared\Microsoft.NETCore.App\10.0.11", @"C:\dotnet.exe --list-runtimes")
                    { Architecture = "x64", ComponentName = "Microsoft.NETCore.App" }
            ],
            [new(@"C:\O'Brien\例.csproj", Sdk.Id, "global.json"), new(@"D:\other.csproj", other, "explicit path")]);
    }

    private async Task AssertRestored(ScanSnapshot expected)
    {
        var actual = Assert.IsType<ScanSnapshot>(await Open().LoadAsync(expected.Scope, default));
        Assert.Equal(expected.Scope, actual.Scope);
        Assert.True(expected.StartedAt.EqualsExact(actual.StartedAt));
        Assert.True(expected.CompletedAt.EqualsExact(actual.CompletedAt));
        Assert.Equal(expected.Observations.ToArray(), actual.Observations);
        Assert.Equal(expected.ProjectLinks.ToArray(), actual.ProjectLinks);
    }

    [Fact]
    public async Task ReopensEvidenceLinksAndExactTimestamps()
    {
        var snapshot = Sample();
        Assert.Null(await Open().LoadAsync(snapshot.Scope, default));
        Assert.True(await Open().SaveAsync(snapshot, ScanStatus.Successful, default));
        await AssertRestored(snapshot);
        var restored = await Open().LoadAsync(snapshot.Scope, default);
        var inventory = Inventory.FromObservations(restored!.Observations);
        Assert.Equal(3, inventory.Count);
        Assert.Equal(@"C:\alias", Assert.Single(inventory[0].Aliases));
    }

    [Fact]
    public async Task EmptySuccessReplacesOnlyItsOwnScope()
    {
        var snapshot = Sample();
        var other = snapshot with { Scope = "other" };
        var empty = snapshot with { Observations = [], ProjectLinks = [], CompletedAt = snapshot.CompletedAt.AddDays(1) };
        await Open().SaveAsync(snapshot, ScanStatus.Successful, default);
        await Open().SaveAsync(other, ScanStatus.Successful, default);
        Assert.True(await Open().SaveAsync(empty, ScanStatus.Successful, default));
        await AssertRestored(empty);
        await AssertRestored(other);
    }

    [Theory]
    [InlineData(ScanStatus.Partial)]
    [InlineData(ScanStatus.Cancelled)]
    [InlineData(ScanStatus.Failed)]
    public async Task IncompleteScanCannotReplaceSuccess(ScanStatus status)
    {
        var original = Sample();
        await Open().SaveAsync(original, ScanStatus.Successful, default);
        Assert.False(await Open().SaveAsync(original with { Observations = [Sdk], ProjectLinks = [] }, status, default));
        await AssertRestored(original);
    }

    [Fact]
    public async Task AlreadyCancelledOperationsDoNotOpenDatabase()
    {
        var token = new CancellationToken(true);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Open().SaveAsync(Sample(), ScanStatus.Successful, token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Open().LoadAsync("local", token));
        Assert.False(File.Exists(PathToDb));
    }

    // MoveNext resumes after the last INSERT and before the commit check.
    private sealed class CancellingLinks(ProjectLink link, CancellationTokenSource source) : IReadOnlyList<ProjectLink>
    {
        public int Count => 1;
        public ProjectLink this[int index] => index == 0 ? link : throw new ArgumentOutOfRangeException(nameof(index));
        public IEnumerator<ProjectLink> GetEnumerator()
        {
            yield return link;
            source.Cancel();
        }
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    [Fact]
    public async Task CancellationAfterLinkInsertRollsBackReplacement()
    {
        var original = Sample();
        await Open().SaveAsync(original, ScanStatus.Successful, default);
        using var source = new CancellationTokenSource();
        var next = original with
        {
            CompletedAt = original.CompletedAt.AddMinutes(1),
            Observations = [Sdk],
            ProjectLinks = new CancellingLinks(new("replacement.csproj", Sdk.Id, "fixture"), source)
        };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Open().SaveAsync(next, ScanStatus.Successful, source.Token));
        await AssertRestored(original);
    }

    [Fact]
    public async Task SqliteFailureRollsBackAndAllowsRetry()
    {
        var original = Sample();
        await Open().SaveAsync(original, ScanStatus.Successful, default);
        using (var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = PathToDb, Pooling = false }.ToString()))
        {
            db.Open();
            using var command = db.CreateCommand();
            command.CommandText = """
                CREATE TRIGGER fail_write BEFORE INSERT ON project_links WHEN NEW.project = 'fail'
                BEGIN SELECT RAISE(ABORT, 'injected failure'); END;
                """;
            command.ExecuteNonQuery();
        }

        var next = original with { Observations = [Sdk], ProjectLinks = [new("fail", Sdk.Id, "fixture")] };
        var error = await Assert.ThrowsAsync<SqliteException>(() => Open().SaveAsync(next, ScanStatus.Successful, default));
        Assert.Contains("injected failure", error.Message);
        await AssertRestored(original);
        var retry = next with { ProjectLinks = [] };
        Assert.True(await Open().SaveAsync(retry, ScanStatus.Successful, default));
        await AssertRestored(retry);
    }

    [Fact]
    public async Task DanglingLinkCannotReplaceSnapshot()
    {
        var original = Sample();
        await Open().SaveAsync(original, ScanStatus.Successful, default);
        var next = original with { Observations = [Sdk] };
        await Assert.ThrowsAsync<InvalidDataException>(() => Open().SaveAsync(next, ScanStatus.Successful, default));
        await AssertRestored(original);
    }
}
