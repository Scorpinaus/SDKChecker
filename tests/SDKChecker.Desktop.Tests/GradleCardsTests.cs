using System.IO;
using SDKChecker.Core;
using SDKChecker.Infrastructure.Storage;
using Xunit;

namespace SDKChecker.Desktop.Tests;

public sealed class GradleCardsTests
{
    [Fact]
    public async Task GradleCardsRestoreDeclaredSelectedAndObservedEvidenceAndAdvisoryImpact()
    {
        var root = Directory.CreateTempSubdirectory("SDKChecker-gradle-cards-");
        try
        {
            string At(string path) => Path.Combine(root.FullName, path);
            var cli = new InstallationObservation(new("windows", "gradle", At("cli")), "8.4", At(@"cli\bin\gradle.bat"), GradleVersion.FirstPath)
                { ComponentName = "Gradle" };
            var cache = cli with { Id = new("windows", "gradle", At("cache")), Version = "8.5",
                Source = GradleVersion.Cache + "bin", ObservedLocation = At("cache") };
            var jdk = new InstallationObservation(new("windows", "java", At("jdk")), "17.0.9", At("jdk"), "metadata")
                { Java = new(true, "Oracle", "hotspot") };
            InstallationObservation[] observations = [cli, cache, jdk];
            var p = new ProjectManifest(At("settings.gradle.kts"), [], null, null)
            {
                Gradle = new([], [":app"], "8.5", "bin", false, "8.4", At("jdk"), [17], false,
                    [new("implementation", "a:b", "1.0", false), new("runtimeClasspath", "a:b", "1.1", true)], [])
            };
            var main = GradleMatcher.Resolve(p, "windows", observations, default);
            ProjectResult Owner(string name, string? wrapper, int feature) => GradleMatcher.Resolve(
                p with { ProjectPath = At(name), Gradle = p.Gradle! with { WrapperVersion = wrapper, Compilers = [feature] } },
                "windows", observations, default);
            ProjectResult[] projects = [main, Owner("allowed", "9.9.4", 17), Owner("unknown", null, 28),
                Owner("stale", "8.5", 17) with { Stale = true }];
            var now = DateTimeOffset.Parse("2026-12-26T12:00:00Z");
            var releases = await new ReleaseChecks(new NeverFetch()).CheckAsync(ScanSettings.InventoryOnly, observations, projects,
                new([new(GradleVersion.Current, ["9.9.4"], now)], []), default);
            var db = At("desktop.db");
            var store = new SqliteScanStore(db);
            var snapshot = new ScanSnapshot("desktop:workspace", now, now, observations,
                [main.Match.Link!, main.GradleCompiler!.Link!, main.GradleRuntime!.Link!])
                { Desktop = new(null, projects) { Releases = releases } };
            Assert.True(await store.SaveAsync(snapshot, ScanStatus.Successful, default));
            var loaded = (await new SqliteScanStore(db).LoadLatestDesktopAsync(default))!;
            var forged = new WinGetTarget(cache.Id, "Fixture.Gradle", "winget", "user", "8.5", "9.9.4", true, false);
            var view = new ScanView(loaded, [forged]);
            Assert.Contains("2 Gradle", view.Summary);
            var project = Assert.Single(view.Projects, c => c.Title.StartsWith("Inferred · Gradle"));
            Assert.Contains("Declared wrapper · 8.5-bin", project.Details);
            Assert.Contains("Observed Gradle 8.5", project.Details);
            Assert.Contains("Confirmed · Run JVM", project.Details);
            Assert.Contains("Inferred · Compiler JDK", project.Details);
            Assert.Contains("Toolchain compatibility supported", project.Details);
            var cached = Assert.Single(view.Installed, c => c.Details.Contains(GradleVersion.Cache));
            Assert.Contains($"Inferred project · {p.ProjectPath}", cached.Details);
            Assert.DoesNotContain(At("stale"), cached.Details);
            Assert.Contains(view.Installed, c => c.Details.Contains(GradleVersion.FirstPath) && c.Details.Contains("Unresolved candidate"));
            Assert.Contains(view.Installed, c => c.Details.Contains(At("jdk")) && c.Details.Contains("Confirmed project"));
            var change = Assert.Single(view.Updates, c => c.Details.Contains(At("cache")));
            Assert.Contains("Incompatible", change.Details);
            Assert.Contains("Latest stable 9.9.4 · Compatible unknown", change.Details);
            Assert.Contains("wrapper change", change.Details);
            Assert.Contains(view.Updates, c => c.Details.Contains(At("allowed")) && c.Details.Contains("Allowed by rule"));
            Assert.Contains(view.Updates, c => c.Details.Contains(At("unknown")) && c.Details.Contains("Unknown · unsupported"));
            Assert.All(view.Updates, c => Assert.False(c.CanPreview));
            Assert.Contains(view.Dependencies, c => c.Details.Contains("Declared version · 1.0"));
            Assert.Contains(view.Dependencies, c => c.Details.Contains("Locked version · 1.1") && c.Details.Contains("Observed version · unknown"));
            Assert.Null(await new UpdateExecution(new NeverUpdate(), store).ExecuteAsync(forged, true, default));
            Assert.Empty(await store.RecentAsync(default));
        }
        finally { root.Delete(true); }
    }

    private sealed class NeverFetch : IReleaseSource
    {
        public Task<IReadOnlyList<string>> FetchAsync(ReleaseKey key, CancellationToken token) => throw new InvalidOperationException();
    }

    private sealed class NeverUpdate : ISimulatedWinGet
    {
        public Task<UpdateProbe> RescanAsync(CancellationToken token) => throw new InvalidOperationException();
        public Task<ProcessResult> RunAsync(WinGetTarget target, CancellationToken token) => throw new InvalidOperationException();
    }
}
