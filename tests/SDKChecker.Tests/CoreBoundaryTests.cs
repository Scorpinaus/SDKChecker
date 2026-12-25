using System.Reflection;
using System.Runtime.Versioning;
using Xunit;

namespace SDKChecker.Tests;

public class CoreBoundaryTests
{
    [Fact]
    public void CoreAssemblyIsPlatformNeutralAndIndependentOfOuterLayers()
    {
        var core = Assembly.Load("SDKChecker.Core");

        Assert.Null(core.GetCustomAttribute<TargetPlatformAttribute>());
        Assert.DoesNotContain(core.GetReferencedAssemblies(), reference =>
            reference.Name is "SDKChecker.Infrastructure" or "SDKChecker.Desktop"
                or "Microsoft.Data.Sqlite" or "SQLitePCLRaw.core" or "PresentationFramework" or "PresentationCore" or "WindowsBase");
    }
}
