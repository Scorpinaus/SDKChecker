using SDKChecker.Core;
using Xunit;

namespace SDKChecker.Tests;

public class UpdatePreviewTests
{
    private static readonly InstallationId Id = new("windows", "nodejs", @"C:\Tool\node.exe");
    private static readonly WinGetTarget Target = new(Id, "Example.Tool", "winget", "machine", "1.0.0", "2.0.0", true, true);
    private static readonly Installation Tool = new(Id, [new(Id, "1.0.0", Id.CanonicalLocation, "fixture")]);
    private static readonly UpdateRow Row = new(new("nodejs", "nodejs"), Id.CanonicalLocation, "1.0.0", "^1",
        new(VersionStatus.Incompatible, "2.0.0", null), "fixture", default) { Target = Id, Impact = "Incompatible" };

    [Theory]
    [InlineData(true, "Administrator rights required")]
    [InlineData(false, "No elevation expected")]
    [InlineData(null, "Unknown")]
    public void OnlyExactOwnedUpgradeShowsPrivileges(bool? elevation, string expected)
    {
        var target = Target with { RequiresElevation = elevation };
        var preview = UpdatePreview.Evaluate(Row, Tool, [target]);
        Assert.Same(target, preview.Target);
        Assert.Contains(expected, preview.Guidance);
        Assert.Contains("1.0.0 → 2.0.0", preview.Guidance);
        Assert.Contains(Id.CanonicalLocation, preview.Guidance);
    }

    [Fact]
    public void MissingConflictingAndAmbiguousIdentitiesStayManual()
    {
        var other = Target with { Installation = new("windows", "nodejs", "another") };
        WinGetTarget[][] cases = [[], [other], [Target, other], [Target, Target with { PackageId = "Different" }],
            [Target with { Installation = new("wsl", "nodejs", Id.CanonicalLocation) }],
            [Target with { Installation = new("windows", "python", Id.CanonicalLocation) }],
            [Target with { OwnershipVerified = false }], [Target with { PackageId = "" }],
            [Target with { Source = " " }], [Target with { Scope = "unknown" }],
            [Target with { Installed = "1.1.0" }], [Target with { Proposed = "2.1.0" }]];
        foreach (var targets in cases)
        {
            var result = UpdatePreview.Evaluate(Row, Tool, targets);
            Assert.Null(result.Target);
            Assert.Contains("manually", result.Guidance);
        }
        var conflict = new Installation(Id, [Tool.Evidence[0], Tool.Evidence[0] with { Version = null }]);
        Assert.Null(UpdatePreview.Evaluate(Row, conflict, [Target]).Target);
        Assert.Null(UpdatePreview.Evaluate(Row with { Impact = null }, Tool, [Target]).Target);
        Assert.Null(UpdatePreview.Evaluate(Row, null, [Target]).Target);
    }

    [Theory]
    [InlineData("1.0.0")]
    [InlineData("0.9.0")]
    [InlineData("2.0.0-beta")]
    [InlineData("unknown")]
    public void MatchingStringsMustStillBeStableUpgrade(string proposed)
    {
        var row = Row with { Verdict = Row.Verdict with { LatestStable = proposed } };
        Assert.Null(UpdatePreview.Evaluate(row, Tool, [Target with { Proposed = proposed }]).Target);
    }

    [Theory]
    [InlineData("npm")]
    [InlineData("nuget")]
    [InlineData("pypi")]
    public void EvenMisattributedProjectPackagesCannotBeConfirmed(string source)
    {
        var result = UpdatePreview.Evaluate(Row with { Key = new(source, "demo") }, Tool, [Target]);
        Assert.Null(result.Target);
        Assert.Contains("Advisory only", result.Guidance);
    }
}
