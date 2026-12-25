#:project ../src/SDKChecker.Infrastructure/SDKChecker.Infrastructure.csproj
#:property PublishAot=false

using SDKChecker.Core;
using SDKChecker.Infrastructure;
using SDKChecker.Infrastructure.DotNet;
using SDKChecker.Infrastructure.Storage;

if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
var root = Directory.CreateTempSubdirectory("SDKChecker-");
try
{
    DesktopScan Open() => new(DotNetDiscovery.CreateRegistry(), new ProjectDiscovery(),
        new SqliteScanStore(Path.Combine(root.FullName, "temporary.db")));
    var progress = new Progress<string>(Console.WriteLine);
    var scan = Open();
    var initial = await scan.RefreshAsync(ScanSettings.InventoryOnly, progress, default);
    var sdk = initial.Observations.First(r => r.Id.TechnologyId == "dotnet-sdk");
    Console.WriteLine($"{Inventory.FromObservations(initial.Observations).Count} installations");
    File.WriteAllText(Path.Combine(root.FullName, "Sample.csproj"),
        "<Project><PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup></Project>");
    File.WriteAllText(Path.Combine(root.FullName, "global.json"),
        $$$"""{"sdk":{"version":"{{{sdk.Version}}}","rollForward":"disable"}}""");
    var saved = await scan.RefreshAsync(ScanSettings.ForFolder(root.FullName), progress, default);
    var restored = await Open().RestoreAsync(default) ?? throw new InvalidDataException();
    var match = restored.Desktop!.Projects.Single().Match;
    Console.WriteLine(match.Evidence);
    if (restored.CompletedAt != saved.CompletedAt || !match.Candidates.Contains(sdk.Id)
        || match.Status is not (SdkMatchStatus.Inferred or SdkMatchStatus.Ambiguous)
        || !saved.ProjectLinks.SequenceEqual(restored.ProjectLinks))
        throw new InvalidDataException("Unexpected saved result");
    Console.WriteLine("Restored matching snapshot");
}
finally
{
    root.Delete(true);
}
