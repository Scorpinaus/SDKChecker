using SDKChecker.Core;
using Xunit;

namespace SDKChecker.Tests;

public class TechnologyRegistryTests
{
    private static readonly Technology Sample = new(
        Id: "sample-sdk",
        DisplayName: "Sample SDK",
        Aliases: ["sample"],
        DiscoveryHints: ["samplec"],
        ProjectMarkers: ["sample.toml"],
        Capabilities: TechnologyCapabilities.ProjectRecognition);

    [Fact]
    public void DataOnlyRegistrationExtendsBuiltInsWithoutChangingThem()
    {
        var registry = new TechnologyRegistry([.. TechnologyRegistry.BuiltIn.Entries, Sample]);

        Assert.Same(Sample, registry.Find("sample-sdk"));
        Assert.Same(Sample, registry.Find("SAMPLE"));
        Assert.Null(TechnologyRegistry.BuiltIn.Find("sample"));
        Assert.Equal("dotnet-sdk", registry.Find("dotnet")?.Id);
        Assert.NotNull(registry.Find("dotnet-runtime"));
    }

    [Theory]
    [InlineData("SAMPLE")]
    [InlineData("sample-sdk")]
    [InlineData(" ")]
    public void RejectsAmbiguousOrBlankNames(string name)
    {
        var other = Sample with { Id = "other", Aliases = [name] };
        Assert.Throws<ArgumentException>(() => new TechnologyRegistry([Sample, other]));
    }

    [Fact]
    public async Task RegisteredDetectorProducesInventoryEvidence()
    {
        var registry = new TechnologyRegistry([Sample with
        {
            Capabilities = Sample.Capabilities | TechnologyCapabilities.InstallationDiscovery,
            Detector = new SampleDetector()
        }]);

        var detector = Assert.IsAssignableFrom<IInstallationDetector>(registry.Find("sample")?.Detector);
        var observations = await detector.DetectAsync("local", CancellationToken.None);
        var installation = Assert.Single(Inventory.FromObservations(observations));
        Assert.Equal(new InstallationId("local", Sample.Id, "/tools/sample"), installation.Id);
    }

    private sealed class SampleDetector : IInstallationDetector
    {
        public Task<IReadOnlyList<InstallationObservation>> DetectAsync(
            string environmentId, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var id = new InstallationId(environmentId, Sample.Id, "/tools/sample");
            return Task.FromResult<IReadOnlyList<InstallationObservation>>(
                [new(id, "1.0", "/tools/sample", "fixture")]);
        }
    }
}
