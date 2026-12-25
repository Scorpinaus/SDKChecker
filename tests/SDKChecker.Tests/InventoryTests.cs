using SDKChecker.Core;
using Xunit;

namespace SDKChecker.Tests;

public class InventoryTests
{
    private static readonly InstallationObservation Direct = new(
        new InstallationId("local", "sample-sdk", "/tools/sample"),
        "1.0", "/tools/sample", "manager");

    [Theory]
    [InlineData("local", "sample-sdk", "/other/sample")]
    [InlineData("local", "sample-sdk", "/tools/Sample")]
    [InlineData("container-1", "sample-sdk", "/tools/sample")]
    [InlineData("local", "other-sdk", "/tools/sample")]
    public void SameVersionWithDifferentIdentityStaysSeparate(string environment, string technology, string path)
    {
        var other = new InstallationObservation(new(environment, technology, path), "1.0", path, "manager");

        var inventory = Inventory.FromObservations([Direct, other]);

        Assert.Equal([Direct.Id, other.Id], inventory.Select(installation => installation.Id));
    }

    [Fact]
    public void AliasesCollapseIntoOneInstallationAndRetainDistinctEvidence()
    {
        var shim = new InstallationObservation(
            new InstallationId("local", "sample-sdk", "/tools/sample"), "1.0", "/bin/sample", "PATH");
        var link = shim with { ObservedLocation = "/usr/bin/sample", Version = null };
        var listing = shim with { Source = "manager" };

        var inventory = Inventory.FromObservations([shim, Direct, link, shim, listing]);

        var installation = Assert.Single(inventory);
        Assert.Equal(Direct.Id, installation.Id);
        Assert.Equal(["/bin/sample", "/usr/bin/sample"], installation.Aliases);
        Assert.Equal([shim, Direct, link, listing], installation.Evidence);
    }
}
