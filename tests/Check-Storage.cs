#:project ../src/SDKChecker.Infrastructure/SDKChecker.Infrastructure.csproj
#:property PublishAot=false

using System.Collections;
using SDKChecker.Core;
using SDKChecker.Infrastructure.DotNet;
using SDKChecker.Infrastructure.Storage;

if (args.Length != 2 || args[0] is not ("save" or "read" or "cancel") || !Guid.TryParse(args[1], out var key))
    throw new ArgumentException("Supply save, read or cancel followed by a test GUID.");

var path = Path.Combine(Path.GetTempPath(), $"SDKChecker-{key}.db");
Console.WriteLine(path);
var store = new SqliteScanStore(path);
const string scope = "windows-test";

if (args[0] == "save")
{
    if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
    if (File.Exists(path)) throw new IOException("Use a new test GUID.");
    var started = DateTimeOffset.Now;
    var registry = DotNetDiscovery.CreateRegistry();
    var rows = new List<InstallationObservation>();
    foreach (var id in new[] { "dotnet-sdk", "dotnet-runtime" })
        rows.AddRange(await registry.Find(id)!.Detector!.DetectAsync("windows", default));

    var sdk = rows.First(row => row.Id.TechnologyId == "dotnet-sdk");
    var fixture = new ProjectLink(@"C:\Example\Demo.csproj", sdk.Id, "manual fixture");
    await store.SaveAsync(new(scope, started, DateTimeOffset.Now, rows, [fixture]), ScanStatus.Successful, default);
}
else if (!File.Exists(path)) throw new FileNotFoundException("Run save first.", path);

if (args[0] == "cancel")
{
    using var source = new CancellationTokenSource();
    var now = DateTimeOffset.Now;
    var empty = new ScanSnapshot(scope, now, now, [], new CancelBeforeCommit(source));
    try
    {
        await store.SaveAsync(empty, ScanStatus.Successful, source.Token);
        throw new InvalidOperationException("Unexpected commit.");
    }
    catch (OperationCanceledException) when (source.IsCancellationRequested)
    {
        Console.WriteLine("Replacement cancelled before commit.");
    }
}

var scan = await new SqliteScanStore(path).LoadAsync(scope, default)
    ?? throw new InvalidDataException("Missing snapshot.");
Console.WriteLine($"{scan.StartedAt:O} to {scan.CompletedAt:O}");
foreach (var installation in Inventory.FromObservations(scan.Observations))
{
    Console.WriteLine(installation.Id);
    foreach (var row in installation.Evidence)
        Console.WriteLine($"  {row.ComponentName} {row.Version} {row.Architecture} [{row.ObservedLocation}] {row.Source}");
}
Console.WriteLine(scan.ProjectLinks.Single());

// The store has replaced the scan header and removed the old rows inside its transaction.
sealed class CancelBeforeCommit(CancellationTokenSource source) : IReadOnlyList<ProjectLink>
{
    public int Count => 0;
    public ProjectLink this[int index] => throw new ArgumentOutOfRangeException(nameof(index));
    public IEnumerator<ProjectLink> GetEnumerator()
    {
        source.Cancel();
        yield break;
    }
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
