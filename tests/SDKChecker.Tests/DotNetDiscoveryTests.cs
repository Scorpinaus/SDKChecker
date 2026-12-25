using SDKChecker.Core;
using SDKChecker.Infrastructure.DotNet;
using Xunit;

namespace SDKChecker.Tests;

public class DotNetDiscoveryTests
{
    private static readonly DotNetHost Host = new(@"C:\Program Files\dotnet\dotnet.exe", "x64");

    private sealed class FakeProcess(Func<string, string, CancellationToken, ListingResult> run) : IDotNetProcess
    {
        public Task<ListingResult> ListAsync(string executable, string option, CancellationToken token)
            => Task.FromResult(run(executable, option, token));
    }

    private static IInstallationDetector Detector(ListingResult result, string alias = "dotnet") =>
        DotNetDiscovery.CreateRegistry(() => [Host], new FakeProcess((_, _, _) => result), path => path)
            .Find(alias)!.Detector!;

    [Fact]
    public async Task SdkInventoryKeepsVersionsAndRootsButGroupsAliases()
    {
        var other = new DotNetHost(@"D:\tools\dotnet.exe", "arm64");
        var calls = 0;
        var process = new FakeProcess((exe, option, _) =>
        {
            calls++;
            Assert.Equal("--list-sdks", option);
            return new(0, exe == Host.Executable ? """
                8.0.100 [C:\Program Files\dotnet\sdk]
                10.0.100-preview.2 [C:\Program Files\dotnet\sdk]
                8.0.100 [C:\alias\sdk]
                """ : @"8.0.100 [D:\tools\sdk]", "");
        });
        var registry = DotNetDiscovery.CreateRegistry(
            () => [Host, Host with { Executable = Host.Executable.ToUpperInvariant() }, other],
            process, path => path.Replace(@"C:\alias", @"C:\Program Files\dotnet"));
        var observations = await registry.Find("dotnet")!.Detector!.DetectAsync("windows", default);
        var inventory = Inventory.FromObservations(observations);

        Assert.Equal(2, calls);
        Assert.Equal(3, inventory.Count);
        Assert.Equal(new InstallationId("windows", "dotnet-sdk", @"C:\Program Files\dotnet\sdk\8.0.100"),
            inventory[0].Id);
        Assert.Equal(@"C:\alias\sdk\8.0.100", Assert.Single(inventory[0].Aliases));
        Assert.Equal("10.0.100-preview.2", inventory[1].Evidence.Single().Version);
        Assert.Equal(@"D:\tools\sdk\8.0.100", inventory[2].Id.CanonicalLocation);
        Assert.Equal("arm64", inventory[2].Evidence.Single().Architecture);
    }

    [Fact]
    public async Task SharedFrameworksAtSameVersionStayDistinct()
    {
        var detector = Detector(new(0, """
            Microsoft.NETCore.App 10.0.11 [C:\dotnet\shared\Microsoft.NETCore.App]
            Microsoft.AspNetCore.App 10.0.11 [C:\dotnet\shared\Microsoft.AspNetCore.App]
            """, ""), "dotnet-runtime-core");
        var rows = await detector.DetectAsync("local", default);
        Assert.Equal(2, Inventory.FromObservations(rows).Count);
        Assert.Equal(["Microsoft.NETCore.App", "Microsoft.AspNetCore.App"], rows.Select(r => r.ComponentName));
        Assert.All(rows, row =>
        {
            Assert.Equal("dotnet-runtime", row.Id.TechnologyId);
            Assert.Equal("x64", row.Architecture);
            Assert.Equal("10.0.11", row.Version);
            Assert.Equal($@"C:\dotnet\shared\{row.ComponentName}\10.0.11", row.ObservedLocation);
            Assert.EndsWith("--list-runtimes", row.Source);
        });
    }

    [Theory]
    [InlineData("dotnet", "8.0.100 [C:\\sdk]\r\nunexpected")]
    [InlineData("dotnet", @"latest [C:\sdk]")]
    [InlineData("dotnet", @"8.0.100+.. [C:\sdk]")]
    [InlineData("dotnet", "8.0.100 [relative]")]
    [InlineData("dotnet-runtime", @"8.0.100 [C:\sdk]")]
    [InlineData("dotnet-runtime", @"Microsoft.NETCore.App 8.0.1 [C:\shared\Other]")]
    public async Task RejectsMalformedOrMixedListings(string alias, string output)
    {
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            Detector(new(0, output, ""), alias).DetectAsync("local", default));
    }

    [Theory]
    [InlineData(1, "")]
    [InlineData(0, "host error")]
    public async Task FailedCommandCannotReturnValidLookingRows(int exit, string error)
    {
        await Assert.ThrowsAsync<IOException>(() =>
            Detector(new(exit, @"8.0.100 [C:\sdk]", error)).DetectAsync("local", default));
    }

    [Fact]
    public async Task RuntimeOnlyHostCanHaveNoSdks()
    {
        Assert.Empty(await Detector(new(0, "", "")).DetectAsync("local", default));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MissingOrDisappearingHostFailsScan(bool disappeared)
    {
        var registry = DotNetDiscovery.CreateRegistry(() => disappeared ? [Host] : [],
            new FakeProcess((_, _, _) => throw new FileNotFoundException(Host.Executable)), path => path);
        await Assert.ThrowsAsync<FileNotFoundException>(() =>
            registry.Find("dotnet")!.Detector!.DetectAsync("local", default));
    }

    [Fact]
    public async Task RealRunnerPropagatesMissingExecutable()
    {
        var missing = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid()}.exe");
        var registry = DotNetDiscovery.CreateRegistry(() => [new DotNetHost(missing, null)],
            new DotNetProcess(), path => path);
        var error = await Assert.ThrowsAsync<System.ComponentModel.Win32Exception>(() =>
            registry.Find("dotnet")!.Detector!.DetectAsync("local", default));
        Assert.Equal(2, error.NativeErrorCode);
    }

    [Fact]
    public void WindowsDirectoryIdentityResolvesDifferentCasing()
    {
        if (!OperatingSystem.IsWindows()) return;
        var directory = Directory.CreateTempSubdirectory("DotNetAlias");
        try
        {
            var alias = Path.Combine(directory.Parent!.FullName, directory.Name.ToUpperInvariant());
            Assert.Equal(WindowsHosts.CanonicalDirectory(directory.FullName), WindowsHosts.CanonicalDirectory(alias));
        }
        finally
        {
            directory.Delete();
        }
    }

    [Fact]
    public async Task CancellationReachesProcessAndDiscardsOutput()
    {
        using var cancel = new CancellationTokenSource();
        var registry = DotNetDiscovery.CreateRegistry(() => [Host], new FakeProcess((_, _, token) =>
        {
            Assert.Equal(cancel.Token, token);
            cancel.Cancel();
            return new(0, "", "");
        }), path => path);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            registry.Find("dotnet")!.Detector!.DetectAsync("local", cancel.Token));
    }
}
