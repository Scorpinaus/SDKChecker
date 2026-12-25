using SDKChecker.Core;
using SDKChecker.Infrastructure.DotNet;
using SDKChecker.Infrastructure.Storage;
using Xunit;

namespace SDKChecker.Tests;

public sealed class DotNetProjectTests : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("SdkMatch-");
    private readonly IDotNetProjectReader reader = new DotNetProjectReader();
    private string Project => Path.Combine(root.FullName, "src", "Example.csproj");
    private string Global => Path.Combine(root.FullName, "global.json");
    private const string Pin = """{"sdk":{"version":"8.0.100"}}""";

    public DotNetProjectTests()
    {
        root.CreateSubdirectory("src");
        File.WriteAllText(Global, Pin);
        File.WriteAllText(Project, """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup><TargetFramework>net7.0</TargetFramework></PropertyGroup>
            </Project>
            """);
    }

    public void Dispose() => root.Delete(true);

    private static InstallationObservation Row(string version, string host = "A",
        string env = "windows", string technology = "dotnet-sdk")
        => new(new(env, technology, $"{host}/sdk/{version}"), version, $"alias/{version}", host);

    private static SdkMatch Resolve(DotNetProject project, params InstallationObservation[] rows)
        => DotNetSdkMatcher.Match(project, "windows", rows, default);

    [Fact]
    public async Task ParentPinLinksCanonicalIdAndEvidenceSurvivesReopen()
    {
        var project = await reader.ReadAsync(Project, default);
        Assert.Equal(["net7.0"], project.TargetFrameworks);
        Assert.Equal(Global, project.GlobalJsonPath);
        Assert.Equal("8.0.100", project.Sdk!.Version);
        var sdk = Row("8.0.102");
        InstallationObservation[] rows = [sdk, sdk with { ObservedLocation = "other", Source = "B" },
            Row("8.0.100", env: "linux"), Row("8.0.100", technology: "dotnet-runtime")];
        var match = Resolve(project, rows);
        Assert.Equal(SdkMatchStatus.Inferred, match.Status);
        var link = Assert.IsType<ProjectLink>(match.Link);
        Assert.Equal(sdk.Id, link.InstallationId);
        Assert.Equal(Project, link.ProjectPath);
        foreach (var part in new[] { Global, "8.0.100", "patch", "allowPrerelease", "8.0.102", "Inferred" })
            Assert.Contains(part, link.Evidence);
        var db = Path.Combine(root.FullName, "scan.db");
        var now = DateTimeOffset.UtcNow;
        Assert.True(await new SqliteScanStore(db).SaveAsync(new("test", now, now, rows, [link]),
            ScanStatus.Successful, default));
        var saved = await new SqliteScanStore(db).LoadAsync("test", default);
        Assert.Equal(link, Assert.Single(saved!.ProjectLinks));
    }

    [Fact]
    public async Task NearestPinAndMultipleTargetsWithoutEvaluation()
    {
        var nearest = Path.Combine(root.FullName, "src", "global.json");
        File.WriteAllText(nearest, """{ /* local */ "sdk":{"version":"9.0.200","rollForward":"disable"}}""");
        File.WriteAllText(Project, """
            <Project InitialTargets="Trap" xmlns="http://schemas.microsoft.com/developer/msbuild/2003">
              <Import Project="missing.targets"/>
              <PropertyGroup><TargetFrameworks>net6.0; net8.0; ;net6.0</TargetFrameworks></PropertyGroup>
              <Target Name="Trap"><WriteLinesToFile File="trap.txt" Lines="executed"/></Target>
            </Project>
            """);
        var project = await reader.ReadAsync(Project, default);
        Assert.Equal(["net6.0", "net8.0"], project.TargetFrameworks);
        Assert.Equal(nearest, project.GlobalJsonPath);
        Assert.Equal(Row("9.0.200").Id, Resolve(project, Row("8.0.100"), Row("9.0.200")).Link!.InstallationId);
        Assert.False(File.Exists(Path.Combine(root.FullName, "src", "trap.txt")));
    }

    [Theory]
    [InlineData("disable", "8.0.100")]
    [InlineData("patch", "8.0.100")]
    [InlineData("latestPatch", "8.0.110")]
    [InlineData("feature", "8.0.110")]
    [InlineData("latestFeature", "8.0.302")]
    [InlineData("minor", "8.0.110")]
    [InlineData("latestMinor", "8.1.100")]
    [InlineData("major", "8.0.110")]
    [InlineData("latestMajor", "10.0.100")]
    public async Task PolicySelection(string policy, string expected)
    {
        var project = await reader.ReadAsync(Project, default);
        var rows = new[] { "10.0.100", "8.1.100", "8.0.302", "8.0.110", "8.0.109", "8.0.100" };
        var match = Resolve(project with { Sdk = new("8.0.100", policy, false) },
            rows.Select(v => Row(v)).ToArray());
        Assert.Equal(Row(expected).Id, match.Link!.InstallationId);
    }

    [Theory]
    [InlineData("feature", "8.0.101", "8.0.205")]
    [InlineData("minor", "8.1.101", "8.2.200")]
    [InlineData("major", "8.3.100", "9.0.100")]
    public async Task NearestEligibleBand(string policy, string pin, string expected)
    {
        var project = await reader.ReadAsync(Project, default);
        var match = Resolve(project with { Sdk = new(pin, policy, false) }, Row("8.0.100"), Row("8.0.200"),
            Row("8.0.205"), Row("8.0.302"), Row("8.2.200"), Row("9.0.100"), Row("10.0.100"));
        Assert.Equal(Row(expected).Id, match.Link!.InstallationId);
    }

    [Theory]
    [InlineData("{}", SdkMatchStatus.MissingPin)]
    [InlineData("""{"sdk":{"rollForward":"latestMajor"}}""", SdkMatchStatus.MissingPin)]
    [InlineData("""{"sdk":{"version":"8.0.100","paths":[]}}""", SdkMatchStatus.Unsupported)]
    [InlineData("""{"sdk":{"version":"8.0.100","rollForward":"other"}}""", SdkMatchStatus.Unsupported)]
    [InlineData("""{"sdk":{"version":"8.0.x"}}""", SdkMatchStatus.Unsupported)]
    [InlineData("""{"sdk":{"version":"8.0.101"}}""", SdkMatchStatus.Unavailable)]
    [InlineData("""{"sdk":{"version":"8.0.099"}}""", SdkMatchStatus.Unsupported)]
    [InlineData("""{"sdk":{"version":"8.0.100","allowPrerelease":"false"}}""", SdkMatchStatus.InvalidManifest)]
    [InlineData("""{"sdk":{"version":"8.0.100","version":"8.0.100"}}""", SdkMatchStatus.InvalidManifest)]
    [InlineData("{", SdkMatchStatus.InvalidManifest)]
    public async Task NeverFallThroughToValidAncestor(string json, SdkMatchStatus expected)
    {
        File.WriteAllText(Path.Combine(root.FullName, "src", "global.json"), json);
        var project = await reader.ReadAsync(Project, default);
        Assert.Single(project.TargetFrameworks);
        var match = Resolve(project, Row("8.0.100"), Row("8.0.200"));
        Assert.Equal(expected, match.Status);
        Assert.Null(match.Link);
        Assert.NotEmpty(match.Evidence);
    }

    [Theory]
    [InlineData("<Project>")]
    [InlineData("<Other/>")]
    [InlineData("<!DOCTYPE Project SYSTEM 'missing.dtd'><Project/>")]
    public async Task UnreadableProjectCannotLink(string xml)
    {
        File.WriteAllText(Project, xml);
        var match = Resolve(await reader.ReadAsync(Project, default), Row("8.0.100"));
        Assert.Equal(SdkMatchStatus.InvalidManifest, match.Status);
        Assert.Null(match.Link);
    }

    [Theory]
    [InlineData("8.0.100")]
    [InlineData("8.0.101")]
    public async Task NoHostTieBreaker(string second)
    {
        var match = Resolve(await reader.ReadAsync(Project, default), Row("8.0.100"), Row(second, "B"));
        Assert.Equal(SdkMatchStatus.Ambiguous, match.Status);
        Assert.Equal(2, match.Candidates.Count);
        Assert.Null(match.Link);
    }

    [Fact]
    public async Task PreviewHandling()
    {
        const string preview = "8.0.102-preview.1";
        var project = await reader.ReadAsync(Project, default);
        Assert.Equal(SdkMatchStatus.Unsupported, Resolve(project, Row(preview)).Status);
        Assert.Equal(SdkMatchStatus.Unavailable, Resolve(project with { Sdk = new("8.0.100", null, false) },
            Row(preview)).Status);
        Assert.Equal(Row(preview).Id, Resolve(project with { Sdk = new(preview, "disable", true) },
            Row(preview)).Link!.InstallationId);
        Assert.Null(Resolve(project with { GlobalJsonPath = null, Sdk = null }, Row("7.0.100")).Link);
    }

    [Fact]
    public async Task ComputedFrameworkIsUnsupported()
    {
        File.WriteAllText(Project, "<Project><PropertyGroup><TargetFramework>$(Tfm)</TargetFramework></PropertyGroup></Project>");
        var match = Resolve(await reader.ReadAsync(Project, default), Row("8.0.100"));
        Assert.Equal(SdkMatchStatus.Unsupported, match.Status);
        Assert.Null(match.Link);
    }

    [Fact]
    public async Task UnavailableAndConflictingObservations()
    {
        var project = await reader.ReadAsync(Project, default);
        Assert.Equal(SdkMatchStatus.Unavailable, Resolve(project).Status);
        Assert.Equal(SdkMatchStatus.Unavailable, Resolve(project with { Sdk = new("8.0.100", "disable", null) },
            Row("8.0.101")).Status);
        var row = Row("8.0.100");
        Assert.Equal(SdkMatchStatus.Unsupported, Resolve(project, row, row with { Version = "8.0.101" }).Status);
    }

    [Fact]
    public async Task CancellationPropagates()
    {
        var token = new CancellationToken(true);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => reader.ReadAsync(Project, token));
        var project = await reader.ReadAsync(Project, default);
        Assert.Throws<OperationCanceledException>(() => DotNetSdkMatcher.Match(project, "windows", [], token));
    }
}
