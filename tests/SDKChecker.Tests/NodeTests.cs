using SDKChecker.Core;
using SDKChecker.Infrastructure;
using SDKChecker.Infrastructure.Node;
using SDKChecker.Infrastructure.Storage;
using Xunit;

namespace SDKChecker.Tests;

public sealed class NodeTests : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("SDKChecker-node-");
    private readonly Progress<string> progress = new();
    private string Dir(string path) => root.CreateSubdirectory(path).FullName;
    private string Put(string path, string contents = "")
    {
        var full = Path.GetFullPath(path, root.FullName);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, contents);
        return full;
    }

    public void Dispose() => root.Delete(true);

    private static InstallationObservation Row(string version, string path = "a") =>
        new(new("windows", "nodejs", path), version, path, "fixture");

    private static SdkMatch Match(string rule, params InstallationObservation[] rows) =>
        NodeMatcher.Match(new("package.json", [], null, null)
        {
            Node = new("JavaScript", [new("engines.node", rule)], "Unknown", [], [], [])
        }, "windows", rows, default);

    [Theory]
    [InlineData("v22.4.1")]
    [InlineData("22")]
    [InlineData("22.x")]
    [InlineData("~22.4.0")]
    [InlineData("^22.3.0")]
    [InlineData(">=20 <23")]
    [InlineData("18.x || >=22.4 <23")]
    [InlineData("22.0.0 - 22.5.0")]
    public void CompatibleRangesDeduplicateAliases(string rule)
    {
        var row = Row("22.4.1");
        var match = Match(rule, row, row with { ObservedLocation = "alias" }, Row("23.0.0", "b"));
        Assert.Equal(SdkMatchStatus.Inferred, match.Status);
        Assert.Equal(row.Id, match.Link!.InstallationId);
        Assert.Equal(row.Id, Assert.Single(match.Candidates));
    }

    [Theory]
    [InlineData("lts/*", SdkMatchStatus.Unsupported)]
    [InlineData("not-a-version", SdkMatchStatus.Unsupported)]
    [InlineData("22 ||", SdkMatchStatus.Unsupported)]
    [InlineData("", SdkMatchStatus.Unsupported)]
    [InlineData("20.x", SdkMatchStatus.Unavailable)]
    [InlineData(">=22", SdkMatchStatus.Ambiguous)]
    public void UnresolvedRulesNeverLink(string rule, SdkMatchStatus status)
    {
        var match = Match(rule, Row("22.1.0"), Row("22.1.0", "copy"));
        Assert.Equal(status, match.Status);
        Assert.Null(match.Link);
        Assert.Equal(status == SdkMatchStatus.Ambiguous ? 2 : 0, match.Candidates.Count);
        Assert.Equal(SdkMatchStatus.Unavailable, Match("22").Status);
    }

    [Fact]
    public async Task NvmSettingsPathAndAliasesPreserveVersionsAndHandleFailures()
    {
        if (!OperatingSystem.IsWindows()) return;
        var selected = Put("versions/v20.2.0/node.exe");
        Put("versions/v22.0.0/node64.exe");
        Dir("versions/v16.0.0");
        Put("active/node.exe");
        Put("bad/node.exe");
        Put("unknown/node.exe");
        Put("home/settings.txt", $"root: {Dir("versions")}\npath: relative");
        var env = new Dictionary<string, string>
        {
            ["PATH"] = $"{Dir("active")};{Dir("bad")};{Dir("unknown")}",
            ["NVM_HOME"] = Dir("home"), ["NVM_SYMLINK"] = Dir("active")
        };
        var detector = new NodeDetector(k => env.GetValueOrDefault(k), [], path =>
            Path.GetFileName(Path.GetDirectoryName(path)) switch
            {
                "bad" => throw new UnauthorizedAccessException(),
                "unknown" => null,
                "v22.0.0" => new(path, "22.0.0", "arm64"),
                _ => new(selected, "20.2.0", "x64")
            });
        var warnings = new List<string>();
        var inventory = Inventory.FromObservations(await detector.DetectAsync("windows", default, warnings.Add));
        Assert.Equal(2, inventory.Count);
        Assert.Equal(3, inventory.Single(i => i.Id.CanonicalLocation == selected).Evidence.Count);
        Assert.Single(inventory.SelectMany(i => i.Evidence), e => e.Source.StartsWith("Active"));
        Assert.Contains(inventory, i => i.Evidence[0].Architecture == "arm64");
        Assert.Equal(4, warnings.Count);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => detector.DetectAsync("windows", new(true)));
        Assert.Null(NodeDetector.Inspect(selected));
    }

    [Theory]
    [InlineData("npm", "package-lock.json", """["packages/*"]""")]
    [InlineData("yarn", "yarn.lock", """{"packages":["packages/*"]}""")]
    [InlineData("pnpm", "pnpm-lock.yaml", "[]")]
    public async Task WorkspacesStayWithinWalkerAndKeepNestedPackages(string manager, string file, string patterns)
    {
        Put("repo/package.json", $$$"""{"packageManager":"{{{manager}}}@9.0.0","workspaces":{{{patterns}}}}""");
        Put("repo/" + file);
        if (manager == "pnpm") Put("repo/pnpm-workspace.yaml", "packages:\n  - 'packages/**'\n  - '!**/nested'");
        Put("repo/.nvmrc", "v22.4.1");
        var child = Put("repo/packages/a/package.json", """{"engines":{"node":"^22"}}""");
        Put("repo/packages/a/tsconfig.json", "{}");
        Put("repo/packages/a/nested/package.json", "{}");
        var dependency = Put("repo/node_modules/foo/package.json", "{}");
        Put("repo/packages/excluded/package.json", "{}");
        var scope = new ScanSettings(false, [Dir("repo"), Dir("repo/packages/a"), Dir("repo/node_modules/foo")],
            [Dir("repo/packages/excluded")], [dependency, child]);
        var found = await new ProjectDiscovery().DiscoverAsync(scope, [], progress, default);
        Assert.Equal(3, found.Projects.Count);
        var member = found.Projects.Single(p => p.ProjectPath == child).Node!;
        Assert.Single(member.Workspaces);
        Assert.Equal(manager + "@9.0.0", member.Manager);
        Assert.StartsWith("TypeScript", member.Language);
        Assert.Equal(2, member.Requirements.Count);
        Assert.Contains(file, found.Projects.Single(p => p.Node!.Patterns.Count > 0).Node!.ManagerEvidence);
        Assert.Empty(found.Projects.Single(p => p.ProjectPath.Contains("nested")).Node!.Workspaces);
    }

    [Fact]
    public async Task StandalonePnpmAndLockfilesDoNotEscapeBoundaries()
    {
        Put(".node-version", "18");
        Put("repo/pnpm-workspace.yaml", "packages: ['apps/*']");
        Put("repo/apps/a/package.json", "{}");
        Put("repo/apps/a/yarn.lock");
        Put("repo/apps/b/package.json", "{}");
        Put("repo/apps/b/pnpm-lock.yaml");
        Put("repo/apps/b/package-lock.json");
        var found = await new ProjectDiscovery().DiscoverAsync(ScanSettings.ForFolder(Dir("repo")), [], progress, default);
        Assert.All(found.Projects, p =>
        {
            Assert.Single(p.Node!.Workspaces);
            Assert.Empty(p.Node.Requirements);
        });
        Assert.Contains(found.Projects, p => p.Node!.Manager == "yarn");
        Assert.Contains(found.Projects, p => p.Node!.Warning != null && p.Node.Manager == "Unresolved");
    }

    [Fact]
    public async Task UnsupportedWorkspaceCannotExpandScopeOrHideNestedProjects()
    {
        Put("repo/package.json", """{"workspaces":["../outside","{apps,tools}/*"]}""");
        Put("repo/nested/package.json", """{"scripts":{"start":"never run"}}""");
        Put("repo/nested/main.ts");
        Put("outside/package.json", "{}");
        var found = await new ProjectDiscovery().DiscoverAsync(ScanSettings.ForFolder(Dir("repo")), [], progress, default);
        Assert.Equal(2, found.Projects.Count);
        Assert.Contains("Unsupported", Assert.Single(found.Skipped));
        Assert.All(found.Projects, p => Assert.Empty(p.Node!.Workspaces));
        Assert.Contains(found.Projects, p => p.Node!.Language.StartsWith("TypeScript"));
    }

    [Fact]
    public async Task CancelBetweenNodeBinariesAbortsInventory()
    {
        if (!OperatingSystem.IsWindows()) return;
        Put("a/node.exe");
        Put("b/node.exe");
        using var cancel = new CancellationTokenSource();
        var detector = new NodeDetector(_ => null, [Dir("a"), Dir("b")], path =>
        {
            cancel.Cancel();
            return new(path, "22.0.0", "x64");
        });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => detector.DetectAsync("windows", cancel.Token));
    }

    private sealed class FixtureDetector(string id) : IInstallationDetector
    {
        public Task<IReadOnlyList<InstallationObservation>> DetectAsync(string environmentId, CancellationToken token)
            => Task.FromResult<IReadOnlyList<InstallationObservation>>(id == "nodejs" ? [Row("22.4.1")] : []);
    }

    [Fact]
    public async Task MixedResultsAndPinsRestoreThenLoseLinksWhenExcluded()
    {
        var pin = Put("app/package.json", """{"volta":{"node":"22.4.1"},"packageManager":"npm@10.0.0"}""");
        Put("app/.node-version", "22.4.1");
        Put("other/conflict/package.json", "{}");
        Put("other/conflict/.nvmrc", "20.1.0");
        Put("other/conflict/.node-version", "22.4.1");
        Put("other/broken/package.json", "{");
        Put("other/Demo.csproj", "<Project/>");
        var registry = new TechnologyRegistry(TechnologyRegistry.BuiltIn.Entries.Select(t =>
            t with { Detector = new FixtureDetector(t.Id) }));
        DesktopScan Open() => new(registry, new ProjectDiscovery(), new SqliteScanStore(Path.Combine(root.FullName, "db")));
        var scope = new ScanSettings(false, [Dir("other")], [], [pin]);
        await Open().RefreshAsync(scope, progress, default);
        var loaded = (await Open().RestoreAsync(default))!;
        Assert.Equal(pin, Assert.Single(loaded.ProjectLinks).ProjectPath);
        Assert.Equal(pin, Assert.Single(loaded.Desktop!.Settings!.Pins));
        Assert.Contains(loaded.Desktop.Projects, p => p.Project.Node?.Manager == "npm@10.0.0");
        Assert.Contains(loaded.Desktop.Projects, p => p.Match.Evidence.Contains("Conflicting"));
        Assert.Contains(loaded.Desktop.Projects, p => p.Match.Status == SdkMatchStatus.InvalidManifest);
        Assert.Contains(loaded.Desktop.Projects, p => p.Project.Node == null);
        await Open().RefreshAsync(scope with { Exclusions = [Dir("app")] }, progress, default);
        var stale = (await Open().RestoreAsync(default))!;
        Assert.Empty(stale.ProjectLinks);
        Assert.True(stale.Desktop!.Projects.Single(p => p.Project.ProjectPath == pin).Stale);
    }
}
