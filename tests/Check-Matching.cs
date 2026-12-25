#:project ../src/SDKChecker.Infrastructure/SDKChecker.Infrastructure.csproj
#:property PublishAot=false

using SDKChecker.Core;
using SDKChecker.Infrastructure.DotNet;

if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
var detector = DotNetDiscovery.CreateRegistry().Find("dotnet-sdk")!.Detector!;
var rows = await detector.DetectAsync("windows", default);
foreach (var row in rows) Console.WriteLine($"{row.Version} {row.Architecture} {row.Id.CanonicalLocation}");

async Task Check(string path, IEnumerable<InstallationObservation> inventory, SdkMatchStatus? expected = null)
{
    var project = await new DotNetProjectReader().ReadAsync(path, default);
    var result = DotNetSdkMatcher.Match(project, "windows", inventory, default);
    Console.WriteLine($"{project.ProjectPath} [{string.Join(", ", project.TargetFrameworks)}]");
    Console.WriteLine($"{result.Status} | {result.Evidence}");
    foreach (var candidate in result.Candidates) Console.WriteLine(candidate);
    if (result.Link != null) Console.WriteLine(result.Link);
    if (expected != null && (result.Status != expected || (result.Link != null) != (expected == SdkMatchStatus.Inferred)))
        throw new InvalidDataException($"Expected {expected}.");
}

if (args.Length > 0)
{
    foreach (var path in args) await Check(path, rows);
    return;
}

var sdk = rows.First(r => Version.TryParse(r.Version, out _));
var root = Directory.CreateTempSubdirectory("SdkCheck-");
try
{
    var project = Path.Combine(root.CreateSubdirectory("src").FullName, "Demo.csproj");
    var global = Path.Combine(root.FullName, "global.json");
    File.WriteAllText(project, """
        <Project Sdk="Microsoft.NET.Sdk">
          <PropertyGroup><TargetFrameworks>net6.0;net8.0</TargetFrameworks></PropertyGroup>
        </Project>
        """);
    var pin = $$$"""{"sdk":{"version":"{{{sdk.Version}}}","rollForward":"disable"}}""";
    File.WriteAllText(global, pin);
    Console.WriteLine("Live inventory");
    await Check(project, rows, rows.Where(r => r.Version == sdk.Version).Select(r => r.Id).Distinct().Count() == 1
        ? SdkMatchStatus.Inferred : SdkMatchStatus.Ambiguous);
    Console.WriteLine("Simulated second installation");
    await Check(project, [sdk, sdk with { Id = new("windows", "dotnet-sdk", "simulated-copy") }],
        SdkMatchStatus.Ambiguous);
    Console.WriteLine("Simulated empty inventory");
    await Check(project, [], SdkMatchStatus.Unavailable);
    File.WriteAllText(global, "{}");
    await Check(project, rows, SdkMatchStatus.MissingPin);
    File.WriteAllText(global, pin.Replace("disable", "unknown"));
    await Check(project, rows, SdkMatchStatus.Unsupported);
    File.WriteAllText(global, "{");
    await Check(project, rows, SdkMatchStatus.InvalidManifest);
    File.WriteAllText(global, pin);
    File.WriteAllText(project, "<Project>");
    await Check(project, rows, SdkMatchStatus.InvalidManifest);
}
finally
{
    root.Delete(true);
}
