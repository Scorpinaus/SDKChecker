using System.IO;
using SDKChecker.Core;
using SDKChecker.Infrastructure.Storage;
using Xunit;

namespace SDKChecker.Desktop.Tests;

public sealed class JavaCardsTests
{
    [Fact]
    public async Task JavaCardsRestoreObservedRolesDeclarationsCandidatesAndAdvisoryImpact()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var id = new InstallationId("windows", "java", Path.Combine(root.FullName, "Temurin"));
            var sdk = new InstallationObservation(id, "21.0.2+13", id.CanonicalLocation, "JAVA_HOME · release file and PE")
                { Java = new(true, "Eclipse Temurin", "hotspot"), Architecture = "x64", ComponentName = "Java JDK" };
            var runtime = sdk with
            {
                Id = new("windows", "java", Path.Combine(root.FullName, "JRE")), Version = "1.8.0_202-b08",
                Java = new(false, "Oracle", null), ComponentName = "Java JRE", Source = "First process PATH runtime (java.exe)"
            };
            var observations = new[] { sdk, sdk with { Source = "First process PATH compiler (javac.exe)" }, runtime };
            var owner = Path.Combine(root.FullName, "pom.xml");
            var project = new ProjectManifest(owner, [], null, null)
            {
                Java = new(true, [], [new("review.app", "module-info.java", [new("java.sql", true, true)])],
                    [new("21.0.2-tem", ".sdkmanrc")], [])
            };
            var ambiguous = project with { ProjectPath = Path.Combine(root.FullName, "other", "pom.xml") };
            var match = JavaMatcher.Match(project, "windows", observations, default);
            ProjectResult[] projects = [new(project, match), new(ambiguous, new(SdkMatchStatus.Ambiguous, "Unresolved fixture", [id], null))];
            var now = DateTimeOffset.Parse("2026-12-26T12:00:00Z");
            var key = new ReleaseKey("adoptium", "temurin-21-x64-hotspot-jdk");
            var releases = await new ReleaseChecks(new NeverFetch()).CheckAsync(ScanSettings.InventoryOnly, observations, projects,
                new([new(key, ["21.0.3+9", "21.0.2+13"], now)], []), default);
            var db = Path.Combine(root.FullName, "desktop.db");
            var store = new SqliteScanStore(db);
            var snapshot = new ScanSnapshot("desktop:workspace", now, now, observations, [match.Link!])
                { Desktop = new(null, projects) { Releases = releases } };
            Assert.True(await store.SaveAsync(snapshot, ScanStatus.Successful, default));
            var loaded = (await new SqliteScanStore(db).LoadLatestDesktopAsync(default))!;
            var forgedOwner = new WinGetTarget(id, "EclipseAdoptium.Temurin.21.JDK", "winget", "machine", sdk.Version!, "21.0.3+9", true, false);
            var view = new ScanView(loaded, [forgedOwner]);

            Assert.Contains("0 runtimes", view.Summary);
            Assert.Contains("2 Java", view.Summary);
            var card = Assert.Single(view.Installed, c => c.Title.Contains("Java JDK"));
            Assert.Contains("First process PATH compiler", card.Details);
            Assert.Contains("Eclipse Temurin", card.Details);
            Assert.Contains("JAVA_HOME", card.Details);
            Assert.Contains("Inferred project", card.Details);
            Assert.Contains("Unresolved candidate", card.Details);
            Assert.Contains(view.Installed, c => c.Title.Contains("Java JRE") && c.Details.Contains("First process PATH runtime"));
            Assert.Contains(view.Projects, c => c.Title.StartsWith("Inferred · Java") && c.Details.Contains("Declared JDK · 21.0.2-tem") &&
                c.Details.Contains("Inferred JDK 21.0.2+13"));
            Assert.Contains(view.Projects, c => c.Title.StartsWith("Unresolved · Ambiguous") && c.Details.Contains("Candidate 21.0.2+13"));
            Assert.Contains(view.Dependencies, c => c.Title == "Unverified · java.sql" && c.Details.Contains("static transitive java.sql"));
            var update = Assert.Single(view.Updates, c => c.Title.StartsWith("Impact of 21.0.3+9"));
            Assert.Contains("Incompatible · 21.0.2-tem excludes 21.0.3+9", update.Details);
            Assert.Contains("Compatible 21.0.2+13", update.Details);
            Assert.Contains("cached", update.Details);
            Assert.Contains("MSI can replace an existing patch", update.Details);
            Assert.Contains("Unknown · Unresolved candidate", update.Details);
            Assert.All(view.Updates, c => Assert.False(c.CanPreview));
            Assert.Null(UpdatePreview.Evaluate(loaded.Desktop!.Releases!.Rows[0] with { Key = new("java", "jdk") },
                Inventory.FromObservations(loaded.Observations)[0], [forgedOwner]).Target);
            Assert.Null(await new UpdateExecution(new NeverUpdate(), store).ExecuteAsync(forgedOwner, true, default));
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
