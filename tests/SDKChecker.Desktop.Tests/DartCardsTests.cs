using System.IO;
using SDKChecker.Core;
using SDKChecker.Infrastructure.Storage;
using Xunit;

namespace SDKChecker.Desktop.Tests;

public sealed class DartCardsTests
{
    [Fact]
    public async Task RestoredDartShowsOwnersAndSeparateEvidence()
    {
        var root = Directory.CreateTempSubdirectory("SDKChecker-dart-view-");
        try
        {
            var home = root.FullName;
            var item = new InstallationObservation(new("windows", "dart", home), "3.4.2", home, "First PATH")
                { ComponentName = "Dart", Dart = new(null, false, 1, true), Architecture = "x64" };
            ProjectResult Owner(string name, string rule)
            {
                var path = Path.Combine(home, name, "pubspec.yaml");
                var dart = new DartProject(name, null, rule, null, [rule], false, false,
                    [new("foo", "Declared", "hosted", "^1.0.0"), new("foo", "Locked · installation unverified", "hosted", "1.1.0"),
                     new("foo", "Mapped · observed local pubspec", "package_config", "1.2.0")], []);
                return dart.Resolve(new(path, [], null, null) { Dart = dart }, [item], "windows");
            }
            ProjectResult[] results = [Owner("accepted", "^3.3.0"), Owner("excluded", "3.4.2"), Owner("unknown", "invalid"), Owner("missing", "^2.0.0"),
                Owner("historical", "any") with { Stale = true }];
            var now = DateTimeOffset.UtcNow;
            var report = await new ReleaseChecks(new Disabled()).CheckAsync(ScanSettings.InventoryOnly,
                [item], results, new([new(new("dart", "x64"), ["3.5.0", "4.0.0-dev"], now)], []), default);
            var snapshot = new ScanSnapshot("desktop:workspace", now, now, [item],
                results.Take(2).Select(r => r.Match.Link!).ToArray()) { Desktop = new(null, results) { Releases = report } };
            var db = Path.Combine(home, "scan.db");
            Assert.True(await new SqliteScanStore(db).SaveAsync(snapshot, ScanStatus.Successful, default));
            var view = new ScanView((await new SqliteScanStore(db).LoadLatestDesktopAsync(default))!);
            Assert.Contains("1 Dart", view.Summary);
            Assert.Contains(view.Projects, c => c.Details.Contains("Declared") && c.Details.Contains("observed local") && c.Details.Contains("Locked"));
            Assert.Contains(view.Dependencies, c => c.Details.Contains("unverified"));
            var installed = Assert.Single(view.Installed);
            Assert.Contains("accepted", installed.Details);
            Assert.DoesNotContain("historical", installed.Details);
            var proposal = Assert.Single(view.Updates, c => c.Details.Contains("accepted"));
            Assert.Contains("Allowed by rule", proposal.Details);
            Assert.Contains("Incompatible", proposal.Details);
            Assert.Contains(view.Updates, c => c.Details.Contains("unknown") && c.Details.Contains("Unknown"));
            Assert.Contains(view.Updates, c => c.Details.Contains("missing") && c.Details.Contains("Incompatible"));
            Assert.All(view.Updates, c => Assert.False(c.CanPreview));
        }
        finally { root.Delete(true); }
    }

    private sealed class Disabled : IReleaseSource
    {
        public Task<IReadOnlyList<string>> FetchAsync(ReleaseKey key, CancellationToken token) =>
            throw new InvalidOperationException();
    }
}
