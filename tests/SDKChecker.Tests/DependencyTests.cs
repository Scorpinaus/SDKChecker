using SDKChecker.Core;
using SDKChecker.Infrastructure;
using SDKChecker.Infrastructure.Storage;
using Xunit;

namespace SDKChecker.Tests;

public sealed class DependencyTests : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("SDKChecker-dependencies-");
    public void Dispose() => root.Delete(true);
    private string Put(string name, string data)
    {
        var path = Path.Combine(root.FullName, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, data);
        return path;
    }

    private async Task<DependencyReport> Scan(params string[] excluded)
    {
        var settings = new ScanSettings(false, [root.FullName], excluded, []);
        var result = await new ProjectDiscovery().DiscoverAsync(settings, [], new Progress<string>(), default);
        return Assert.Single(result.Projects).Dependencies!;
    }

    [Fact]
    public async Task NuGetRestoreAloneDoesNotProvePresence()
    {
        Put("App.csproj", """
            <Project Sdk="Microsoft.NET.Sdk.Web"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
            <ItemGroup><PackageReference Include="Example"><Version>[1.0.0]</Version></PackageReference></ItemGroup></Project>
            """);
        Put("packages.lock.json", """{"dependencies":{"net10.0":{"Example":{"resolved":"1.0.0"}}}}""");
        Put("obj/project.assets.json", """{"libraries":{"Example/1.0.0":{"type":"package"}}}""");
        var report = await Scan();
        Assert.Contains("ASP.NET Core", report.Frameworks);
        Assert.Contains("net10.0", report.Frameworks);
        var package = Assert.Single(report.Packages);
        Assert.Equal("[1.0.0]", package.Declared);
        Assert.Equal("1.0.0", package.Locked);
        Assert.Null(package.Observed);
        Assert.Equal(DependencyStatus.Unverified, package.Status);
        Put(".nuget/packages/example/1.0.0/example.nuspec",
            "<package><metadata><id>Example</id><version>2.0.0</version></metadata></package>");
        package = Assert.Single((await Scan()).Packages);
        Assert.Equal("2.0.0", package.Observed);
        Assert.Equal(DependencyStatus.Conflicting, package.Status);
    }

    [Fact]
    public async Task NuGetMissingRequiresASoleConfiguredLocalCache()
    {
        Put("App.csproj", "<Project/>");
        var cache = root.CreateSubdirectory(".nuget/packages").FullName;
        var folders = System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, object> { [cache] = new { } });
        Put("obj/project.assets.json", """{"packageFolders":""" + folders + ""","libraries":{"Lib/1.0.0":{"type":"package"}}}""");
        Assert.Equal(DependencyStatus.Missing, Assert.Single((await Scan()).Packages).Status);
        Assert.Equal(DependencyStatus.Unverified, Assert.Single((await Scan(cache)).Packages).Status);
    }

    [Fact]
    public async Task SharedNuGetFolderDoesNotLeakFrameworksOrLockSelections()
    {
        Put("One.csproj", "<Project><PropertyGroup><UseWPF>true</UseWPF></PropertyGroup></Project>");
        Put("Two.csproj", "<Project/>");
        Put("packages.One.lock.json", """{"dependencies":{"net10.0":{"xunit":{"resolved":"2.9.3"}}}}""");
        Put("packages.lock.json", """{"dependencies":{"net10.0":{"unknown":{"resolved":"1.0.0"}}}}""");
        var result = await new ProjectDiscovery().DiscoverAsync(ScanSettings.ForFolder(root.FullName), [], new Progress<string>(), default);
        Assert.Equal(2, result.Projects.Count);
        var one = result.Projects.Single(p => p.ProjectPath.EndsWith("One.csproj")).Dependencies!;
        Assert.Contains("WPF", one.Frameworks);
        Assert.Equal("xunit", Assert.Single(one.Packages).Name);
        var two = result.Projects.Single(p => p.ProjectPath.EndsWith("Two.csproj")).Dependencies!;
        Assert.Empty(two.Packages);
        Assert.Empty(two.Frameworks);
    }

    [Fact]
    public async Task WorkspaceMemberDoesNotClaimMissingHoistedPackage()
    {
        Put("package.json", """{"workspaces":["apps/*"]}""");
        Put("apps/client/package.json", """{"dependencies":{"react":"^18.0.0"}}""");
        Put("apps/client/tsconfig.json", "{}");
        Put("apps/client/node_modules/other/package.json", "{}");
        var result = await new ProjectDiscovery().DiscoverAsync(ScanSettings.ForFolder(root.FullName), [], new Progress<string>(), default);
        Assert.Equal(2, result.Projects.Count);
        var client = result.Projects.Single(p => p.Node!.Language.StartsWith("TypeScript"));
        Assert.Equal(DependencyStatus.Unverified, Assert.Single(client.Dependencies!.Packages).Status);
    }

    [Fact]
    public void CancelWhileCheckingLocalMetadata()
    {
        var file = Put("test.csproj", "<Project/>");
        using var source = new CancellationTokenSource();
        var reader = new DependencyReader(new(file, [], null, null), _ => { source.Cancel(); return false; }, source.Token);
        Assert.Throws<OperationCanceledException>(() => reader.Read(false));
    }

    [Fact]
    public async Task NpmScopesOptionalPackagesAndAbsentLocalTree()
    {
        Put("package.json", """{"dependencies":{"@angular/core":"^18.0.0","a":"1.0.0"},"optionalDependencies":{"b":"*"}}""");
        Put("package-lock.json", """{"packages":{"node_modules/@angular/core":{"version":"18.0.1"},"node_modules/a/node_modules/b":{"version":"2.0.0"}}}""");
        Assert.All((await Scan()).Packages, p => Assert.Equal(DependencyStatus.Unverified, p.Status));
        var file = Put("node_modules/@angular/core/package.json", """{"name":"@angular/core","version":"18.0.2"}""");
        var packages = (await Scan()).Packages;
        Assert.Equal(3, packages.Count);
        Assert.Contains(packages, p => p.Framework && p.Status == DependencyStatus.Conflicting && p.Observed == "18.0.2");
        Assert.Contains(packages, p => p.Name == "a" && p.Status == DependencyStatus.Missing);
        Assert.Contains(packages, p => p.Name == "b" && p.Status == DependencyStatus.Unverified && p.Locked == null);
        Assert.Null((await Scan(file)).Packages.Single(p => p.Framework).Observed);
    }

    [Fact]
    public async Task PythonMergesMarkersNormalizesNamesAndRequiresCompleteLocalMetadata()
    {
        Put("pyproject.toml", "[project]\ndependencies = [\n 'FastAPI>=1,<3', 'my_pkg',\n]\n");
        Put("requirements.txt", "missing==1\n-r ../outside.txt\n");
        Put("requirements-lock.txt", "-r requirements.txt\nfastapi==2.0\nmy-pkg==3.0");
        Put(".venv/Lib/site-packages/fastapi-2.0.dist-info/METADATA", "Name: fastapi\nVersion: 2.0\n");
        Put(".venv/Lib/site-packages/my_pkg-4.0.dist-info/METADATA", "Name: My.Pkg\nVersion: 4.0\n");
        var packages = (await Scan()).Packages;
        Assert.Equal(3, packages.Count);
        Assert.Contains(packages, p => p.Framework && p.Status == DependencyStatus.Observed && p.Declared == ">=1,<3");
        Assert.Contains(packages, p => p.Name == "my-pkg" && p.Status == DependencyStatus.Conflicting);
        Assert.Contains(packages, p => p.Name == "missing" && p.Status == DependencyStatus.Missing);
        Put(".venv/Lib/site-packages/bad.dist-info/METADATA", "invalid");
        Assert.DoesNotContain((await Scan()).Packages, p => p.Status == DependencyStatus.Missing);
        root.CreateSubdirectory("venv");
        Assert.All((await Scan()).Packages, p => Assert.Null(p.Observed));
    }

    [Theory]
    [InlineData("package-lock.json", """{"dependencies":{"vue":{"version":"3.0.0"}}}""")]
    [InlineData("requirements-lock.txt", "django==3.0.0")]
    [InlineData("packages.lock.json", """{"dependencies":{"net10.0":{"xunit":{"resolved":"3.0.0"}}}}""")]
    public async Task LockOnlyIsUnverifiedAndSurvivesSqliteAndStaleScope(string name, string data)
    {
        var path = Put(name, data);
        DesktopScan Open() => new(new TechnologyRegistry([]), new ProjectDiscovery(),
            new SqliteScanStore(Path.Combine(root.FullName, "scan.db")));
        await Open().RefreshAsync(ScanSettings.ForFolder(root.FullName), new Progress<string>(), default);
        var result = Assert.Single((await Open().RestoreAsync(default))!.Desktop!.Projects);
        Assert.Equal(path, result.Project.ProjectPath);
        var p = Assert.Single(result.Project.Dependencies!.Packages);
        Assert.Null(p.Declared);
        Assert.Null(p.Observed);
        Assert.True(p.Framework);
        Assert.Equal("3.0.0", p.Locked);
        Assert.Equal(DependencyStatus.Unverified, p.Status);
        var stale = Assert.Single((await Open().RefreshAsync(ScanSettings.InventoryOnly, new Progress<string>(), default)).Desktop!.Projects);
        Assert.True(stale.Stale);
        Assert.Equal(p, Assert.Single(stale.Project.Dependencies!.Packages));
    }

    [Fact]
    public async Task InvalidOrOversizedEvidenceDoesNotAbortDiscovery()
    {
        Put("package.json", """{"dependencies":{"react":"^18.0.0","../outside":"*"}}""");
        Put("package-lock.json", "{");
        Put("node_modules/react/package.json", new string(' ', 8_000_001));
        var report = await Scan();
        Assert.Equal(3, report.Notes.Count);
        Assert.Equal(DependencyStatus.Unverified, Assert.Single(report.Packages).Status);
    }

    [Theory]
    [InlineData("NuGet", "1.0", "2.0", false)]
    [InlineData("NuGet", "[1.0]", "2.0", true)]
    [InlineData("Python", ">=2,<4", "4.0", true)]
    [InlineData("Python", ">=2,<4", "3.1", false)]
    [InlineData("npm", "^1.0.0", "2.0.0", true)]
    [InlineData("npm", "workspace:*", "2.0.0", false)]
    public void CheckSupportedConstraints(string ecosystem, string rule, string version, bool expected)
        => Assert.Equal(expected, DependencyRules.Conflicts(ecosystem, rule, version));
}
