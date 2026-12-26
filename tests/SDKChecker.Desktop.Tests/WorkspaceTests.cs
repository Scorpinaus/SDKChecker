using SDKChecker.Core;
using Xunit;

namespace SDKChecker.Desktop.Tests;

public class WorkspaceTests
{
    [Fact]
    public void ConfirmedAndCandidateUsesStaySeparateAcrossAllViews()
    {
        var id = new InstallationId("windows", "python", "python.exe");
        var row = new InstallationObservation(id, "3.12", "alias", "test");
        ProjectResult Owner(string path, PythonProject python) =>
            new(new(path, [], null, null) { Python = python }, python.Match(path));
        var linked = Owner("configured", new([id], []) { ConfiguredDefault = id });
        var possible = Owner("possible", new([id], ["Incomplete"]));
        var stale = Owner("historical", new([id], [])) with { Stale = true };
        var update = new UpdateRow(new("python", "python"), "python.exe", "3.12", null,
            new(VersionStatus.Outdated, "3.14", "3.14"), "cached", default)
            { Target = id, ProjectPath = "configured", Impact = "Unknown · interpreter constraints were not evaluated" };
        var view = new ScanView(new("desktop", default, default, [row], [linked.Match.Link!])
            { Desktop = new(null, [linked, possible, stale]) { Releases = new([], [update]) } });
        Assert.StartsWith("Confirmed", view.Projects[0].Title);
        Assert.StartsWith("Unresolved", view.Projects[1].Title);
        Assert.Equal(2, view.Warnings.Count);
        foreach (var card in new[] { Assert.Single(view.Installed), Assert.Single(view.Updates) })
        {
            Assert.Contains("Confirmed", card.Details);
            Assert.Contains("Unresolved candidate · possible", card.Details);
            Assert.DoesNotContain("historical", card.Details);
        }
        Assert.Contains("Affected projects · 1", view.Updates[0].Details);
        Assert.Contains("Unknown · interpreter", view.Updates[0].Details);
    }

    [Fact]
    public void PackageImpactGroupsOwnersBySourceAndProposal()
    {
        var row = new UpdateRow(new("npm", "demo"), "a", "1.0.0", "^1",
            new(VersionStatus.Incompatible, "2.0.0", "1.0.0"), "cached", default)
            { ProjectPath = "a", Impact = "Incompatible · ^1 excludes 2.0.0" };
        var rows = new[] { row, row with { ProjectPath = "b", Impact = "Unknown · unsupported" },
            row with { Key = new("nuget", "demo"), ProjectPath = "other" } };
        var view = new ScanView(new("desktop", default, default, [], [])
            { Desktop = new(null, []) { Releases = new([], rows) } });
        Assert.Equal(2, view.Updates.Count);
        var details = view.Updates[0].Details;
        Assert.Contains("Affected projects · 2", details);
        Assert.Contains("Package · a\nIncompatible", details);
        Assert.Contains("Package · b\nUnknown", details);
        Assert.DoesNotContain("other", details);
    }

    [Fact]
    public void UpdateCardShowsEvidenceAndOriginalCheckTime()
    {
        var stamp = DateTimeOffset.Parse("2026-01-01T01:02:03Z");
        var row = new UpdateRow(new("npm", "react"), "app/package.json", "1.0.0", "^1",
            new(VersionStatus.Incompatible, "2.0.0", "1.2.0"), "Offline · cached", stamp);
        var view = new ScanView(new("desktop", default, stamp.AddDays(2), [], [])
            { Desktop = new(null, []) { Releases = new([], [row]) } });
        var card = Assert.Single(view.Updates);
        Assert.Equal("Incompatible · npm · react", card.Title);
        Assert.Contains("Observed 1.0.0 · Latest stable 2.0.0 · Compatible 1.2.0", card.Details);
        Assert.Contains($"Offline · cached · {stamp.ToLocalTime():yyyy-MM-dd HH:mm:ss zzz}", card.Details);
        Assert.Contains("app/package.json", card.Details);
    }

    [Fact]
    public void DependenciesFilterByOwnerOrStatusAndKeepStaleFrameworkEvidence()
    {
        var project = new ProjectManifest("client/package.json", [], null, null)
        {
            Node = new("TypeScript", [], "npm", [], [], []),
            Dependencies = new([], [new("react", "^18", "18.1.0", "18.2.0", DependencyStatus.Conflicting, true, "node_modules")], [])
        };
        var match = NodeMatcher.Match(project, "windows", [], default);
        var view = new ScanView(new("desktop", default, default, [], [])
        {
            Desktop = new(null, [new(project, match) { Stale = true }, new(project with { ProjectPath = "other/package.json", Dependencies = null }, match)])
        });
        view.DependencyFilter = "CLIENT";
        var card = Assert.Single(view.FilteredDependencies);
        Assert.Contains("Stale · Conflicting · react · Framework", card.Title);
        Assert.Contains("Declared  ^18     Locked  18.1.0     Observed  18.2.0", card.Details);
        view.DependencyFilter = "conflicting";
        Assert.Equal(card, Assert.Single(view.FilteredDependencies));
        view.DependencyFilter = "";
        Assert.Equal(2, view.FilteredDependencies.Count);
    }

    [Fact]
    public void PythonCardsDistinguishLocalEvidenceAndWarnings()
    {
        var row = new InstallationObservation(new("windows", "python", "Scripts/python.exe"), "3.11", "alias", "Active on PATH");
        var python = new PythonProject([row.Id], []);
        var match = python.Match("pyproject.toml");
        var project = new ProjectManifest("pyproject.toml", [], null, null) { Python = python };
        var broken = new PythonProject([], ["Missing interpreter"]);
        var view = new ScanView(new("desktop", default, default, [row], [match.Link!])
        {
            Desktop = new(null, [new(project, match), new(project with { Python = broken }, broken.Match("other"))])
        });
        Assert.Contains("0 runtimes", view.Summary);
        Assert.Contains("1 Python", view.Summary);
        Assert.Contains("Active on PATH", Assert.Single(view.Installed).Details);
        Assert.Contains("Inferred project", view.Installed[0].Details);
        Assert.Contains("Missing interpreter", Assert.Single(view.Warnings).Details);
        Assert.Contains("3.11", view.Projects[0].Details);
    }

    [Fact]
    public void NodeCardsKeepCountsEvidenceAndReverseLinksSeparate()
    {
        var row = new InstallationObservation(new("windows", "nodejs", "node.exe"), "22.4.1", "alias", "Active on PATH")
            { ComponentName = "Node.js" };
        var project = new ProjectManifest("app/package.json", [], null, null)
        {
            Node = new("TypeScript", [new(".nvmrc", "22")], "yarn", ["yarn.lock"], [], ["repo/package.json"])
        };
        var match = NodeMatcher.Match(project, "windows", [row], default);
        var view = new ScanView(new("desktop", default, default, [row], [match.Link!])
        {
            Desktop = new(null, [new(project, match)])
        });
        Assert.Contains("0 runtimes", view.Summary);
        Assert.Contains("1 Node.js", view.Summary);
        Assert.Contains("Inferred project · app/package.json", Assert.Single(view.Installed).Details);
        var card = Assert.Single(view.Projects);
        Assert.Contains("TypeScript", card.Title);
        Assert.Contains("yarn.lock", card.Details);
        Assert.Contains(".nvmrc", card.Details);
        Assert.Contains("Member of · repo/package.json", card.Details);
        Assert.Empty(view.Warnings);
    }

    private sealed class Fake : IDesktopScan, IScanSettingsStore
    {
        public ScanSettings? Settings;
        public Task<ScanSettings?> LoadSettingsAsync(CancellationToken token) => Task.FromResult(Settings);
        public Task SaveSettingsAsync(ScanSettings settings, CancellationToken token)
        {
            Settings = settings;
            return Task.CompletedTask;
        }

        public int Calls;
        public bool Fail;
        public TaskCompletionSource<ScanSnapshot> Pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<ScanSnapshot?> RestoreAsync(CancellationToken token)
        {
            if (Fail) throw new InvalidOperationException("Unreadable cache");
            return Task.FromResult<ScanSnapshot?>(new ScanSnapshot("desktop", default, default, [], [])
                { Desktop = new("saved", []) });
        }

        public Task<ScanSnapshot> RefreshAsync(ScanSettings settings, IProgress<string> progress, CancellationToken token)
        {
            Calls++;
            Assert.Contains("chosen", settings.Roots);
            if (Fail) throw new InvalidOperationException("Database busy");
            return Pending.Task.WaitAsync(token);
        }
    }

    [Fact]
    public async Task CommandsGuardOverlapAndRetainResultsUntilSuccess()
    {
        var scan = new Fake();
        var vm = new WorkspaceViewModel(scan, scan, () => "chosen", () => "pin.csproj");
        await vm.RestoreAsync();
        Assert.Equal("saved", Assert.Single(vm.Locations).Path);
        Assert.Equal(0, scan.Calls);
        var cached = vm.Results;
        vm.ChooseFolder.Execute(null);
        var pending = vm.RefreshAsync();
        Assert.True(vm.Busy);
        Assert.False(vm.Refresh.CanExecute(null));
        Assert.False(vm.ChooseFolder.CanExecute(null));
        vm.Refresh.Execute(null);
        Assert.Equal(1, scan.Calls);
        vm.Cancel.Execute(null);
        await pending;
        Assert.Contains("Cancelled", vm.Status);
        Assert.Same(cached, vm.Results);
        Assert.False(vm.Busy);
        scan.Fail = true;
        await vm.RefreshAsync();
        Assert.Contains("Database busy", vm.Status);
        Assert.Same(cached, vm.Results);
        scan.Fail = false;
        scan.Pending.SetResult(new("new", default, default, [], []) { Desktop = new("chosen", []) });
        await vm.RefreshAsync();
        Assert.NotSame(cached, vm.Results);
        Assert.Contains("No SDKs", vm.Results.InstalledHeading);
        Assert.Contains("No .csproj", vm.Results.ProjectsHeading);
        vm.ClearFolder.Execute(null);
        Assert.Empty(vm.Locations);
    }

    [Fact]
    public async Task SaveWithoutRefreshRestoresPinsExclusionsAndDriveChoice()
    {
        var fake = new Fake();
        var vm = new WorkspaceViewModel(fake, fake, () => "skip", () => "pin.csproj");
        Assert.True(vm.AllFixed);
        vm.Pin.Execute(null);
        vm.Pin.Execute(null);
        vm.Exclude.Execute(null);
        vm.ClearFolder.Execute(null);
        await vm.SaveAsync();
        var next = new WorkspaceViewModel(fake, fake, () => null, () => null);
        await next.RestoreAsync();
        Assert.False(next.AllFixed);
        Assert.Equal(2, next.Locations.Count());
        next.Remove.Execute(next.Locations.Single(l => l.Kind == "Pin"));
        Assert.Equal("skip", Assert.Single(next.Locations).Path);
        Assert.Equal(0, fake.Calls);
    }

    [Fact]
    public async Task RestoreFailureLeavesRefreshAvailable()
    {
        var fake = new Fake { Fail = true };
        var vm = new WorkspaceViewModel(fake, fake, () => null, () => null);
        await vm.RestoreAsync();
        Assert.Contains("Unreadable cache", vm.Status);
        Assert.True(vm.Refresh.CanExecute(null));
    }

    [Fact]
    public void DistinctInstallationsOnlyLinkByIdentityAndShowAllUncertainty()
    {
        var id = new InstallationId("windows", "dotnet-sdk", "first");
        var sdk = new InstallationObservation(id, "10.0.303", "first", "host") { Architecture = "x64" };
        var link = new ProjectLink("Demo.csproj", id, "Inferred");
        var projects = Enum.GetValues<SdkMatchStatus>().Select(status => new ProjectResult(
            new("Demo.csproj", ["net8.0"], "global.json", new("10.0.303", "disable", false)),
            new(status, "reason", [id], status is SdkMatchStatus.Inferred or SdkMatchStatus.Confirmed ? link : null))).ToArray();
        var view = new ScanView(new("test", default, default,
            [sdk, sdk with { ObservedLocation = "alias" }, sdk with { Id = new("windows", "dotnet-sdk", "second") }],
            [link]) { Desktop = new("folder", projects) });
        Assert.Equal(2, view.Installed.Count);
        Assert.Contains("alias", view.Installed[0].Details);
        Assert.Contains("Inferred project", view.Installed[0].Details);
        Assert.DoesNotContain("Demo.csproj", view.Installed[1].Details);
        Assert.Equal(5, view.Warnings.Count);
        Assert.Equal(7, view.Projects.Select(p => p.Title).Distinct().Count());
        Assert.Contains("Confirmed project", view.Installed[0].Details);
        Assert.Contains("Inferred SDK", view.Projects[0].Details);
    }
}
