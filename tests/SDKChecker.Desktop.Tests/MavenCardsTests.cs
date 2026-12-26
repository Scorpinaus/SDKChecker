using System.IO;
using SDKChecker.Core;
using SDKChecker.Infrastructure.Storage;
using Xunit;

namespace SDKChecker.Desktop.Tests;

public sealed class MavenCardsTests
{
    [Fact]
    public async Task MavenCardsRestoreDeclaredSelectedAndObservedEvidenceAndAdvisoryImpact()
    {
        var root = Directory.CreateTempSubdirectory("SDKChecker-maven-cards-");
        try
        {
            string At(string path) => Path.Combine(root.FullName, path);
            var cli = new InstallationObservation(new("windows", "maven", At("cli")), "3.9.6", At(@"cli\bin\mvn.cmd"), MavenVersion.FirstPath)
                { ComponentName = "Apache Maven" };
            var cached = cli with { Id = new("windows", "maven", At("cache")), Source = MavenVersion.WrapperCache, ObservedLocation = At("cache") };
            var compiler = new InstallationObservation(new("windows", "java", At("jdk17")), "17.0.9", At("jdk17"), "Observed JDK metadata")
                { ComponentName = "Java JDK", Java = new(true, "Oracle", "hotspot") };
            var launch = compiler with
            {
                Id = new("windows", "java", At("jdk21")), Version = "21.0.2", ObservedLocation = At("jdk21"), Source = "JAVA_HOME"
            };
            InstallationObservation[] observations = [cli, cached, compiler, launch];
            var pom = new ProjectManifest(At("pom.xml"), [], null, null)
            {
                Maven = new("3.9.6", null, ["[3.9,4)"], false, false, [At(@"app\pom.xml")], [],
                    [new("example", "direct", "${unset}", "test", false), new("example", "managed", "1.0", "compile", true)],
                    ["11"], [new("17", "review", false)], [])
            };
            var missing = pom with
            {
                ProjectPath = At(@"missing\pom.xml"),
                Maven = pom.Maven! with { WrapperVersion = "3.8.9", EnforcerRules = [], JdkRequests = [], Modules = [], Dependencies = [] }
            };
            var main = new ProjectResult(pom, MavenMatcher.Match(pom, "windows", observations, default))
            {
                MavenJdkMatch = MavenMatcher.MatchJdk(pom, "windows", observations, [new(At("jdk17"), "17", "review")], default)
            };
            var notObserved = new ProjectResult(missing, MavenMatcher.Match(missing, "windows", observations, default));
            var stale = main with { Stale = true, Project = pom with { ProjectPath = At(@"stale\pom.xml") } };
            ProjectResult[] projects = [main, notObserved, stale];
            var now = DateTimeOffset.Parse("2026-12-26T12:00:00Z");
            var releases = await new ReleaseChecks(new NeverFetch()).CheckAsync(ScanSettings.InventoryOnly, observations, projects,
                new([new(MavenVersion.Stable3, ["3.9.6", "3.10.3", "4.0.0", "4.0.0-rc-7"], now)], []), default);
            var db = At("desktop.db");
            var store = new SqliteScanStore(db);
            var snapshot = new ScanSnapshot("desktop:workspace", now, now, observations, [main.Match.Link!, main.MavenJdkMatch!.Link!])
                { Desktop = new(null, projects) { Releases = releases } };
            Assert.True(await store.SaveAsync(snapshot, ScanStatus.Successful, default));
            var loaded = (await new SqliteScanStore(db).LoadLatestDesktopAsync(default))!;
            var forged = new WinGetTarget(cached.Id, "Fixture.Maven", "winget", "user", "3.9.6", "3.10.3", true, false);
            var view = new ScanView(loaded, [forged]);
            Assert.Contains("2 Maven", view.Summary);
            var project = Assert.Single(view.Projects, c => c.Title.StartsWith("Inferred · Maven"));
            Assert.Contains("Declared wrapper distribution · 3.9.6", project.Details);
            Assert.Contains("Declared Enforcer rule · [3.9,4)", project.Details);
            Assert.Contains("Observed Maven distribution 3.9.6", project.Details);
            Assert.Contains("Confirmed · JDK", project.Details);
            Assert.Contains("Observed JDK 17.0.9", project.Details);
            Assert.Contains("Compiler output release · 11", project.Details);
            Assert.Contains(At(@"app\pom.xml"), project.Details);
            Assert.DoesNotContain(At("jdk21"), project.Details);
            Assert.Contains(view.Projects, c => c.Title.StartsWith("Unresolved · Maven") && c.Details.Contains("No matching extracted distribution"));
            var extracted = Assert.Single(view.Installed, c => c.Details.Contains(MavenVersion.WrapperCache));
            Assert.Contains($"Inferred project · {pom.ProjectPath}", extracted.Details);
            Assert.DoesNotContain(stale.Project.ProjectPath, extracted.Details);
            Assert.Contains(view.Installed, c => c.Details.Contains(MavenVersion.FirstPath) && c.Details.Contains("No linked projects"));
            Assert.Contains(view.Installed, c => c.Details.Contains(At("jdk17")) && c.Details.Contains("Confirmed project"));
            Assert.Contains(view.Installed, c => c.Details.Contains(At("jdk21")) && c.Details.Contains("JAVA_HOME") && c.Details.Contains("No linked projects"));
            var update = Assert.Single(view.Updates, c => c.Details.Contains(At("cache")));
            Assert.Contains("Incompatible", update.Details);
            Assert.Contains("Latest stable 3.10.3 · Compatible 3.9.6", update.Details);
            Assert.Contains("Disabled · cached", update.Details);
            Assert.Contains("Advisory only", update.Details);
            Assert.Contains(view.Updates, c => c.Details.Contains(missing.ProjectPath) && c.Details.Contains("Observed unknown"));
            Assert.All(view.Updates, c => Assert.False(c.CanPreview));
            Assert.Contains(view.Dependencies, c => c.Title == "Unverified direct dependency · example:direct" &&
                c.Details.Contains("${unset}") && c.Details.Contains("Observed version · unknown"));
            Assert.Contains(view.Dependencies, c => c.Title == "Managed declaration · example:managed");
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
