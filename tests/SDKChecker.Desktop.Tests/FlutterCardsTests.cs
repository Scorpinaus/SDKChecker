using System.IO;
using SDKChecker.Core;
using SDKChecker.Infrastructure.Storage;
using Xunit;

namespace SDKChecker.Desktop.Tests;

public sealed class FlutterCardsTests
{
    [Fact]
    public async Task RestoredFlutterCardsKeepPairAndSinglePubEvidence()
    {
        var root = Directory.CreateTempSubdirectory("SDKChecker-flutter-view-");
        try
        {
            var home = root.FullName;
            var hash = new string('a', 40);
            var dart = new InstallationId("windows", "dart", Path.Combine(home, @"bin\cache\dart-sdk"));
            var sdk = new InstallationId("windows", "flutter", home);
            InstallationObservation[] rows = [
                new(sdk, "3.22.2", Path.Combine(home, "3.22.2"), "FVM") { ComponentName = "Flutter", Architecture = "x64",
                    Flutter = new("3.22.2", "stable", hash, "3.4.3", dart, true, true) },
                new(dart, "3.4.3", dart.CanonicalLocation, "Flutter bundle") { ComponentName = "Dart",
                    Dart = new(home, true, null, false), Architecture = "x64" }];
            ProjectResult Owner(string name, string rule, string flutter = ">=3.22.0")
            {
                var path = Path.Combine(home, name, "pubspec.yaml");
                var project = new DartProject(name, null, rule, null, [rule], true, false,
                    [new("flutter", "Declared", "sdk flutter · bundled", null),
                     new("flutter", "Locked · installation unverified", "sdk flutter · bundled", "0.0.0")], [])
                    { Flutter = new([new(flutter, rule)], "3.22.2", false) };
                return project.Resolve(new(path, [], null, null) { Dart = project }, rows, "windows");
            }
            ProjectResult[] projects = [Owner("accepted", "any"), Owner("excluded", "^3.4.0"),
                Owner("uncertain", ">=3.4.0", "<3.40.0"), Owner("missing", "^2.0.0"),
                Owner("historic", "any") with { Stale = true }];
            var now = DateTimeOffset.UtcNow;
            ReleaseCache cached = new(new("flutter", "windows-x64"), [$"3.22.2|3.4.3|{hash}", $"3.40.0|4.0.0|{hash}"], now);
            var report = await new ReleaseChecks(null!).CheckAsync(ScanSettings.InventoryOnly, rows, projects, new([cached], []), default);
            var snapshot = new ScanSnapshot("desktop:workspace", now, now, rows,
                projects.Take(3).SelectMany(p => new[] { p.Match.Link!, p.BundledDart!.Link! }).ToArray())
                { Desktop = new(null, projects) { Releases = report } };
            var db = Path.Combine(home, "scan.db");
            Assert.True(await new SqliteScanStore(db).SaveAsync(snapshot, ScanStatus.Successful, default));
            var view = new ScanView((await new SqliteScanStore(db).LoadLatestDesktopAsync(default))!);
            Assert.Contains("1 Flutter", view.Summary);
            Assert.Contains(view.Projects, c => c.Details.Contains(".fvmrc 3.22.2") && c.Details.Contains("bundled Dart · 3.4.3")
                && c.Details.Contains("Locked") && c.Details.Contains("Declared"));
            Assert.Equal(10, view.Dependencies.Count);
            Assert.Contains(view.Installed, c => c.Details.Contains(hash) && c.Details.Contains("stable"));
            Assert.All(view.Installed, c =>
            {
                Assert.Contains("accepted", c.Details);
                Assert.DoesNotContain("historic", c.Details);
            });
            var proposal = Assert.Single(view.Updates, c => c.Details.Contains("accepted"));
            Assert.Contains("Allowed by rule", proposal.Details);
            Assert.Contains("Incompatible", proposal.Details);
            Assert.Contains("Unknown · unsupported", proposal.Details);
            Assert.Contains("proposed Dart 4.0.0", proposal.Details);
            Assert.Contains(view.Updates, c => c.Details.Contains("missing") && c.Details.Contains("Incompatible"));
            Assert.All(view.Updates, c => Assert.False(c.CanPreview));
        }
        finally { root.Delete(true); }
    }
}
