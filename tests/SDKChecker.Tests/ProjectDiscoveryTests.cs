using System.Diagnostics;
using SDKChecker.Core;
using SDKChecker.Infrastructure;
using SDKChecker.Infrastructure.Storage;
using SDKChecker.Infrastructure.DotNet;
using Xunit;

namespace SDKChecker.Tests;

public sealed class ProjectDiscoveryTests : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("SDKChecker-walk-");
    private readonly IProgress<string> progress = new Progress<string>();
    private string Folder(string relative) => root.CreateSubdirectory(relative).FullName;

    private string Project(string relative)
    {
        var path = Path.Combine(Folder(relative), "Demo.csproj");
        File.WriteAllText(path, "<Project/>");
        return path;
    }

    public void Dispose() => root.Delete(true);

    [Fact]
    public async Task FixedAndNestedRootsShareBoundaryAndRespectExclusionsAndPins()
    {
        var top = Project("source");
        var nested = Project("source/sub");
        var pin = Project("outside");
        var blocked = Project("source/exclude");
        Project("source/bin");
        Project("source/sub/node_modules");
        Project("unselected");
        var global = Path.Combine(Folder("source"), "global.json");
        File.WriteAllText(global, """{"sdk":{"version":"10.0.303"}}""");
        var walk = new ProjectDiscovery(() => [Folder("source")], d => d.EnumerateFileSystemInfos());
        var scope = new ScanSettings(true, [Folder("source/sub"), Folder("source")],
            [Folder("source/exclude")], [nested, pin, blocked]);
        var results = await walk.DiscoverAsync(scope, [], progress, default);
        Assert.Equal(3, results.Projects.Count);
        Assert.Equal(new[] { top, nested, pin }.Order(), results.Projects.Select(p => p.ProjectPath).Order());
        Assert.Equal(global, results.Projects.Single(p => p.ProjectPath == nested).GlobalJsonPath);
        Assert.Contains(blocked, Assert.Single(results.Skipped));
    }

    [Fact]
    public async Task InaccessibleSubtreeRetainsOldResultWhileDeletedFilesDisappear()
    {
        var unreadable = Project("protected");
        var deleted = Project("accessible");
        var kept = Project("other");
        var scope = ScanSettings.ForFolder(root.FullName);
        var initial = await new ProjectDiscovery().DiscoverAsync(scope, [], progress, default);
        var previous = initial.Projects.Select(p => new ProjectResult(p,
            DotNetSdkMatcher.Match(p, "windows", [], default))).ToArray();
        File.Delete(deleted);
        var walk = new ProjectDiscovery(() => throw new InvalidOperationException(),
            d => d.Name == "protected" ? throw new UnauthorizedAccessException() : d.EnumerateFileSystemInfos());
        var results = await walk.DiscoverAsync(scope, previous, progress, default);
        Assert.Equal(kept, Assert.Single(results.Projects).ProjectPath);
        Assert.Contains("protected", Assert.Single(results.Skipped));
        var stale = Assert.Single(results.Stale);
        Assert.True(stale.Stale);
        Assert.Equal(unreadable, stale.Project.ProjectPath);
    }

    [Fact]
    public async Task CancellationDuringEnumerationStopsBeforeNextProject()
    {
        Project("first");
        using var source = new CancellationTokenSource();
        var walk = new ProjectDiscovery(() => [], d =>
        {
            source.Cancel();
            return d.EnumerateFileSystemInfos();
        });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            walk.DiscoverAsync(ScanSettings.ForFolder(root.FullName), [], progress, source.Token));
    }

    [Fact]
    public async Task JunctionCycleIsReportedWithoutFollowingIt()
    {
        Project("child");
        var link = Path.Combine(Folder("child"), "loop");
        if (OperatingSystem.IsWindows())
        {
            var start = new ProcessStartInfo("powershell.exe")
            {
                UseShellExecute = false, CreateNoWindow = true,
                ArgumentList = { "-NoProfile", "-NonInteractive", "-Command",
                    "$ErrorActionPreference='Stop'; $null=New-Item -ItemType Junction -Path $env:TEST_LINK -Target $env:TEST_ROOT" }
            };
            start.Environment["TEST_LINK"] = link;
            start.Environment["TEST_ROOT"] = root.FullName;
            using var command = Process.Start(start)!;
            await command.WaitForExitAsync();
            Assert.Equal(0, command.ExitCode);
        }
        else Directory.CreateSymbolicLink(link, root.FullName);

        try
        {
            if (OperatingSystem.IsWindows())
            {
                var exe = Path.Combine(root.FullName, "node.exe");
                File.WriteAllText(exe, "fixture");
                Assert.Equal(WindowsHosts.CanonicalPath(exe), WindowsHosts.CanonicalPath(Path.Combine(link, "node.exe")));
            }
            var results = await new ProjectDiscovery().DiscoverAsync(ScanSettings.ForFolder(root.FullName), [], progress, default);
            Assert.Single(results.Projects);
            Assert.Contains(link, Assert.Single(results.Skipped));
        }
        finally { Directory.Delete(link); }
    }

    [Fact]
    public async Task SettingsSurviveWithoutScanAndMissingPinIsReported()
    {
        var db = Path.Combine(root.FullName, "test.db");
        var missing = Path.Combine(root.FullName, "missing.csproj");
        var settings = new ScanSettings(false, [Folder("selected")], [Folder("excluded")], [missing]);
        await new SqliteScanStore(db).SaveSettingsAsync(settings, default);
        var store = new SqliteScanStore(db);
        var restored = (await store.LoadSettingsAsync(default))!;
        Assert.False(restored.AllFixed);
        Assert.Equal(settings.Pins, restored.Pins);
        Assert.Equal(settings.Roots, restored.Roots);
        Assert.Equal(settings.Exclusions, restored.Exclusions);
        Assert.Null(await store.LoadLatestDesktopAsync(default));
        var results = await new ProjectDiscovery().DiscoverAsync(restored, [], progress, default);
        Assert.Contains(missing, Assert.Single(results.Skipped));
        Assert.Equal(missing, Assert.Single((await store.LoadSettingsAsync(default))!.Pins));
    }
}
