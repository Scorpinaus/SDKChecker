using System.IO;
using SDKChecker.Core;
using SDKChecker.Infrastructure.Storage;
using Xunit;

namespace SDKChecker.Desktop.Tests;

public sealed class GoCardsTests
{
    [Fact]
    public async Task RestoredEvidenceAndIndependentImpactRemainAdvisory()
    {
        var root = Directory.CreateTempSubdirectory("SDKChecker-go-cards-");
        try
        {
            string At(string name) => Path.Combine(root.FullName, name);
            var installation = new InstallationObservation(new("windows", "go", At("sdk")), "1.22.3",
                At("go1.22.3.exe"), GoVersion.Launcher) { ComponentName = "Go", Architecture = "amd64" };
            ProjectResult Owner(string name, string? minimum, bool linked = false)
            {
                var path = At(name);
                var go = new GoProject("private/app", new("1.21", null, false), [],
                    [new("require indirect", "private/dep", "v1.0.0"), new("checksum only", "private/other", "v1.1.1"),
                     new("vendor listing", "private/dep", "v1.0.0")], [])
                {
                    Architecture = "amd64", Workspace = At("go.work"),
                    WorkspaceRules = new(minimum, "go1.22.3", minimum == null),
                    Policy = new("auto", "GOENV", "auto", "default")
                };
                return new(new(path, [], null, null) { Go = go }, linked
                    ? new(SdkMatchStatus.Inferred, go.Rule, [installation.Id], new(path, installation.Id, go.Rule))
                    : new(SdkMatchStatus.Unavailable, go.Rule, [], null));
            }
            ProjectResult[] results = [Owner("allowed", "1.22.0", true), Owner("excluded", "1.23.0"),
                Owner("unknown", null), Owner("stale", "1.22.0", true) with { Stale = true }];
            var now = DateTimeOffset.UtcNow;
            var report = await new ReleaseChecks(new NeverFetch()).CheckAsync(ScanSettings.InventoryOnly,
                [installation], results, new([new(new("go", "amd64"), ["1.22.4"], now)], []), default);
            var snapshot = new ScanSnapshot("desktop:workspace", now, now, [installation], [results[0].Match.Link!])
                { Desktop = new(null, results) { Releases = report } };
            var db = At("scan.db");
            Assert.True(await new SqliteScanStore(db).SaveAsync(snapshot, ScanStatus.Successful, default));
            var view = new ScanView((await new SqliteScanStore(db).LoadLatestDesktopAsync(default))!);
            Assert.Contains("1 Go", view.Summary);
            var project = Assert.Single(view.Projects, c => c.Title.StartsWith("Inferred · Go"));
            Assert.Contains("go 1.21", project.Details);
            Assert.Contains("go1.22.3", project.Details);
            Assert.Contains("Inferred Go 1.22.3", project.Details);
            Assert.Contains("vendor listing", project.Details);
            Assert.Contains(view.Dependencies, c => c.Title.Contains("Unverified") && c.Details.Contains("checksum only"));
            var installed = Assert.Single(view.Installed);
            Assert.Contains(At("allowed"), installed.Details);
            Assert.DoesNotContain(At("stale"), installed.Details);
            Assert.Equal(3, view.Updates.Count);
            Assert.Contains(view.Updates, c => c.Details.Contains(At("allowed")) && c.Details.Contains("Allowed by rule"));
            Assert.Contains(view.Updates, c => c.Details.Contains(At("excluded")) && c.Details.Contains("Incompatible"));
            Assert.Contains(view.Updates, c => c.Details.Contains(At("unknown")) && c.Details.Contains("Unknown · unsupported"));
            Assert.All(view.Updates, c =>
            {
                Assert.False(c.CanPreview);
                Assert.Contains("Advisory only", c.Details);
                Assert.Contains("Latest stable 1.22.4", c.Details);
            });
        }
        finally { root.Delete(true); }
    }

    private sealed class NeverFetch : IReleaseSource
    {
        public Task<IReadOnlyList<string>> FetchAsync(ReleaseKey key, CancellationToken token) =>
            throw new InvalidOperationException("Checks disabled");
    }
}
