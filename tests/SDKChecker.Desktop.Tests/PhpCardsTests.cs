using System.IO;
using SDKChecker.Core;
using SDKChecker.Infrastructure.Storage;
using Xunit;

namespace SDKChecker.Desktop.Tests;

public sealed class PhpCardsTests
{
    [Fact]
    public async Task RestoredCardsDistinguishPlatformPathIsolationAndPatchImpact()
    {
        var root = Directory.CreateTempSubdirectory("SDKChecker-php-cards-");
        try
        {
            var id = new InstallationId("windows", "php", root.FullName);
            InstallationObservation[] rows = [
                new(id, "8.3.4", root.FullName, "First PATH #1") { ComponentName = "PHP CLI", Architecture = "x64",
                    Php = new("NTS", "VS16", true, 1, true, ["PHPRC set"], ["extension=intl"], ["php_intl.dll"]) }];
            ProjectResult Owner(string name, string rule)
            {
                var path = Path.Combine(root.FullName, name, "composer.json");
                var php = new PhpProject(rule, "<9", "8.1", ["require · ext-intl *"], "8.3", 1, false, false)
                    { Isolation = "8.3" };
                return new(new(path, [], null, null) { Php = php }, php.Match(path, rows, "windows"));
            }
            ProjectResult[] projects = [Owner("accepted", "^8.3"), Owner("excluded", "<8.3.8"),
                Owner("uncertain", "^8.3 || ^9"), Owner("missing", "^7.4"), Owner("historic", "^8") with { Stale = true }];
            var now = DateTimeOffset.UtcNow;
            ReleaseCache cached = new(new("php", "8.3-nts-vs16-x64"), ["8.3.6", "8.3.9", "9.0.0"], now);
            var report = await new ReleaseChecks(null!).CheckAsync(ScanSettings.InventoryOnly, rows, projects, new([cached], []), default);
            var snapshot = new ScanSnapshot("desktop:workspace", now, now, rows, projects.Take(2).Select(p => p.Match.Link!).ToArray())
                { Desktop = new(null, projects) { Releases = report } };
            var db = Path.Combine(root.FullName, "scan.db");
            Assert.True(await new SqliteScanStore(db).SaveAsync(snapshot, ScanStatus.Successful, default));
            var view = new ScanView((await new SqliteScanStore(db).LoadLatestDesktopAsync(default))!);
            Assert.Contains("1 PHP", view.Summary);
            var app = Assert.Single(view.Projects, c => c.Title.Contains("accepted"));
            foreach (var term in new[] { "require.php ^8.3", "require-dev.php <9", "config.platform.php · 8.1",
                "discrepancy", "Herd site isolation 8.3", "global PATH", "8.3.4", "availability unknown" })
                Assert.Contains(term, app.Details);
            Assert.Equal(5, view.Dependencies.Count);
            var installed = Assert.Single(view.Installed);
            foreach (var term in new[] { "NTS", "VS16", "File only", "INI declaration", "PHPRC set", "Unresolved candidate", "accepted" })
                Assert.Contains(term, installed.Details);
            Assert.DoesNotContain("historic", installed.Details);
            Assert.DoesNotContain("missing", installed.Details);
            var proposal = Assert.Single(view.Updates, c => c.Details.Contains("accepted"));
            Assert.Contains("Allowed by rule", proposal.Details);
            Assert.Contains("Incompatible", proposal.Details);
            Assert.Contains("Compatible 8.3.6", proposal.Details);
            Assert.Contains("Unknown · Unresolved candidate", proposal.Details);
            Assert.Contains("Lifecycle", proposal.Details);
            Assert.Contains(view.Updates, c => c.Details.Contains("missing") && c.Details.Contains("Incompatible"));
            Assert.All(view.Updates, c => Assert.False(c.CanPreview));
        }
        finally { root.Delete(true); }
    }
}
