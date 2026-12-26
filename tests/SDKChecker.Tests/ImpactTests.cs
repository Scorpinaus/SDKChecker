using SDKChecker.Core;
using Xunit;

namespace SDKChecker.Tests;

public class ImpactTests
{
    private sealed class Offline : IReleaseSource
    {
        public Task<IReadOnlyList<string>> FetchAsync(ReleaseKey key, CancellationToken token) =>
            throw new InvalidOperationException("Unexpected live lookup");
    }

    [Theory]
    [InlineData("nuget", "[1,2)", "1", "1.*")]
    [InlineData("pypi", ">=1,<2", ">=2", "==1.*")]
    [InlineData("npm", "^1", "^2", "workspace:*")]
    public async Task ProposalUsesEachOwnersRuleEvenWithoutObservation(string source, string blocked, string allowed, string unknown)
    {
        ProjectResult Owner(string path, string? rule, string? observed = null) => new(new(path, [], null, null)
        {
            Node = source == "npm" ? new("JS", [], "npm", [], [], []) : null,
            Python = source == "pypi" ? new([], []) : null,
            Dependencies = new([], [new("Demo", rule, "1.0.0", observed, DependencyStatus.Unverified, false, "fixture")], [])
        }, new(SdkMatchStatus.MissingPin, "fixture", [], null));
        var cache = new ReleaseCache(new(source, "demo"), ["1.0.0", "2.0.0"], DateTimeOffset.UnixEpoch);
        var report = await new ReleaseChecks(new Offline()).CheckAsync(
            ScanSettings.InventoryOnly with { PublicPackages = source + ":demo" }, [],
            [Owner("blocked", blocked), Owner("allowed", allowed, "1.0.0"), Owner("unknown", unknown),
             Owner("lock", null), Owner("old", blocked) with { Stale = true }], new([cache], []), default);
        Assert.Equal(4, report.Rows.Count);
        Assert.Equal(VersionStatus.Unknown, report.Rows[0].Verdict.Status);
        Assert.Contains("excludes 2.0.0", report.Rows[0].Impact);
        Assert.Contains("accepts 2.0.0", report.Rows[1].Impact);
        Assert.Contains("unsupported", report.Rows[2].Impact);
        Assert.Contains("no project constraint", report.Rows[3].Impact);
        Assert.Null(report.Rows[3].CheckedAt);
    }

    [Theory]
    [InlineData("nodejs")]
    [InlineData("dotnet-sdk")]
    public async Task ReverseAndUpgradeRespectIdentityAndAmbiguity(string technology)
    {
        var id = new InstallationId("windows", technology, "first");
        var other = new InstallationId("windows", technology, "second");
        var tool = new InstallationObservation(id, "1.0.100", "first", "host");
        var second = tool with { Id = other, Source = "other host" };
        ProjectResult Match(string path, params InstallationObservation[] rows)
        {
            var project = new ProjectManifest(path, [], "global.json", new("1.0.100", "disable", false));
            if (technology == "nodejs")
            {
                project = project with { Node = new("JS", [new("engines", "^1")], "npm", [], [], []) };
                return new(project, NodeMatcher.Match(project, "windows", rows, default));
            }
            return new(project, DotNetSdkMatcher.Match(project, "windows", rows, default));
        }
        var ambiguous = Match("either", tool, second);
        var candidates = UpdateImpact.Reverse([ambiguous]);
        Assert.Equal("Unresolved", Assert.Single(candidates[id]).Confidence);
        Assert.Equal("Unresolved", Assert.Single(candidates[other]).Confidence);
        ProjectResult[] owners = [Match("a", tool), Match("b", tool), Match("stale", tool) with { Stale = true }];
        var reverse = UpdateImpact.Reverse(owners);
        Assert.Empty(reverse[new("linux", technology, "first")]);
        Assert.Equal(["a", "b"], reverse[id].Select(u => u.Path));
        var cache = new ReleaseCache(new(technology, technology), ["1.0.100", "2.0.100"], DateTimeOffset.UnixEpoch);
        var checks = new ReleaseChecks(new Offline());
        var report = await checks.CheckAsync(ScanSettings.InventoryOnly, [tool], owners, new([cache], []), default);
        Assert.Equal(["a", "b"], report.Rows.Select(r => r.ProjectPath));
        Assert.All(report.Rows, row =>
        {
            Assert.Equal(id, row.Target);
            Assert.Contains("excludes 2.0.100", row.Impact);
            Assert.Equal("1.0.100", row.Verdict.Compatible);
        });
        var empty = await checks.CheckAsync(ScanSettings.InventoryOnly, [tool], owners, null, default);
        Assert.All(empty.Rows, row => Assert.Contains("no stable release", row.Impact));
    }
}
