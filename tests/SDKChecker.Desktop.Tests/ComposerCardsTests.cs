using System.IO;
using SDKChecker.Core;
using SDKChecker.Infrastructure;
using SDKChecker.Infrastructure.Storage;
using Xunit;

namespace SDKChecker.Desktop.Tests;

public sealed class ComposerCardsTests
{
    [Fact]
    public async Task ReloadPreservesBothMatchesAndIndividualImpact()
    {
        var root = Directory.CreateTempSubdirectory("SDKChecker-composer-ui-");
        try
        {
            var id = new InstallationId("windows", "composer", Path.Combine(root.FullName, "composer.phar"));
            InstallationObservation[] rows = [
                new(id, "2.7.1", "composer.bat", "First PATH #1") { Composer = new(true, 1, true, false), ComponentName = "Composer" },
                new(new("windows", "php", "php"), "8.3.4", "php.exe", "fixture")];
            void Write(string name, string file, string content)
            {
                var path = Path.Combine(root.FullName, name, file);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, content);
            }
            Write("accept", "composer.json", """{"require":{"composer":">=2","php":"^8.2"}}""");
            Write("reject", "composer.json", """
                {"require":{"composer":"^2.6","php":"^8.2","lib/test":"^1","composer-plugin-api":"^2"},
                 "config":{"platform":{"php":"8.1"}}}
                """);
            Write("reject", "composer.lock", """{"packages":[{"name":"lib/test","version":"1.2.0"}]}""");
            Write("reject", "vendor/composer/installed.json", """[{"name":"lib/test","version":"1.1.0"}]""");
            Write("api", "composer.json", """{"require":{"composer-runtime-api":"^2"}}""");
            Write("missing", "composer.json", """{"require":{"composer":"^1"}}""");
            Write("historic", "composer.json", """{"require":{"composer":"^2"}}""");
            var found = await new ProjectDiscovery().DiscoverAsync(ScanSettings.ForFolder(root.FullName), [], new Progress<string>(), default);
            var projects = found.Projects.Select(p => new ProjectResult(p, p.Php!.Match(p.ProjectPath, rows, "windows"))
            {
                ComposerMatch = p.Php.Composer!.Match(p.ProjectPath, rows, "windows"),
                Stale = p.ProjectPath.Contains("historic")
            }).ToArray();
            var now = DateTimeOffset.UtcNow;
            ReleaseCache cached = new(new("composer", "phar"), ["2.9.0|7.2.5", "3.0.0|8.2.0"], now);
            var report = await new ReleaseChecks(null!).CheckAsync(ScanSettings.InventoryOnly, rows, projects, new([cached], []), default);
            var snapshot = new ScanSnapshot("desktop:workspace", now, now, rows, []) { Desktop = new(null, projects) { Releases = report } };
            var db = Path.Combine(root.FullName, "scan.db");
            Assert.True(await new SqliteScanStore(db).SaveAsync(snapshot, ScanStatus.Successful, default));
            var view = new ScanView((await new SqliteScanStore(db).LoadLatestDesktopAsync(default))!);
            Assert.Contains("1 Composer", view.Summary);
            Assert.Equal(5, view.Projects.Count);
            var project = Assert.Single(view.Projects, c => c.Title.Contains("reject"));
            foreach (var term in new[] { "Composer CLI", "2.7.1", "composer-plugin-api", "discrepancy", "Conflict",
                "declared require ^1", "locked packages 1.2.0", "observed 1.1.0" })
                Assert.Contains(term, project.Details);
            Assert.Contains("Conflict", Assert.Single(view.Dependencies).Title);
            var installation = Assert.Single(view.Installed, c => c.Title.Contains("Composer"));
            foreach (var term in new[] { "First PATH", "Launcher PHP unknown", "accept", "reject", "Unresolved candidate" })
                Assert.Contains(term, installation.Details);
            Assert.DoesNotContain("historic", installation.Details);
            var proposal = Assert.Single(view.Updates, c => c.Title.Contains("composer") && c.Details.Contains("accept"));
            foreach (var term in new[] { "Allowed by rule", "Incompatible", "API compatibility unknown", "self-update", "plugins" })
                Assert.Contains(term, proposal.Details);
            Assert.Contains(view.Updates, c => c.Details.Contains("missing") && c.Details.Contains("Incompatible"));
            Assert.Contains(view.Updates, c => c.Details.Contains("composer-runtime-api") && c.Details.Contains("Unknown"));
            Assert.All(view.Updates, c => Assert.False(c.CanPreview));
        }
        finally { root.Delete(true); }
    }
}
