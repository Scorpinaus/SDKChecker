using System.IO;
using SDKChecker.Core;
using SDKChecker.Infrastructure.Storage;
using Xunit;

namespace SDKChecker.Desktop.Tests;

public sealed class CppCardsTests
{
    [Fact]
    public async Task ReloadKeepsConfigurationEvidenceAndAdvisoryImpact()
    {
        var root = Directory.CreateTempSubdirectory("SDKChecker-cpp-cards-");
        try
        {
            var kit = new CppInstallation("MSVC", "x64", "x64", "Visual Studio Installer", "17.8.1", "14.38.33130");
            var clang = new CppInstallation("Clang", "x64", "x64", "Standalone LLVM");
            InstallationObservation Row(string path, string version, CppInstallation build) =>
                new(new("windows", "cpp", path), version, path, "First PATH #1")
                    { ComponentName = build.Family, Cpp = build, Architecture = build.Target };
            InstallationObservation[] rows = [
                Row(@"C:\VS\cl.exe", "19.38", kit), Row(@"C:\BuildTools\cl.exe", "19.38", kit),
                Row(@"C:\LLVM\bin\clang.exe", "18.1.2", clang)];
            var config = new CppConfiguration("Debug|x64", "x64", "v143", "10.0.22621.0", null, null, false);
            var preset = new CppConfiguration("llvm", null, null, null, rows[2].ObservedLocation, "Ninja", false);
            ProjectResult Owner(string path, params CppConfiguration[] configs)
            {
                var cpp = new CppProject(configs, [], []);
                return cpp.Resolve(new(path, [], null, null) { Cpp = cpp }, rows, "windows");
            }
            var packages = new CppProject([], ["fmt", "Baseline · not a lock"], ["fmt 10.0.0 · x64-windows"]);
            ProjectResult[] projects = [
                Owner("app.vcxproj", config), Owner("CMakePresets.json", config, preset),
                Owner("old", preset) with { Stale = true },
                packages.Resolve(new("vcpkg.json", [], null, null) { Cpp = packages }, rows, "windows")];
            var now = DateTimeOffset.UtcNow;
            ReleaseCache cache = new(new("cpp", "llvm-windows-x64"), ["19.1.0", "20.0.0-rc1"], now);
            var report = await new ReleaseChecks(null!).CheckAsync(ScanSettings.InventoryOnly, rows, projects, new([cache], []), default);
            var proposal = kit with { ToolsetVersion = "14.29.1" };
            var simulated = new[] { config, config with { Toolset = "v142" }, config with { Uncertain = true } }
                .Select((c, n) => c.SimulateReplacement($"owner{n}.vcxproj", rows[0].Id, null, proposal));
            report = report with { Rows = [.. report.Rows, .. simulated] };
            var snapshot = new ScanSnapshot("desktop:workspace", now, now, rows, [])
                { Desktop = new(null, projects) { Releases = report } };
            var db = Path.Combine(root.FullName, "scan.db");
            Assert.True(await new SqliteScanStore(db).SaveAsync(snapshot, ScanStatus.Successful, default));
            var restored = (await new SqliteScanStore(db).LoadLatestDesktopAsync(default))!;
            var view = new ScanView(restored);
            Assert.Contains("3 C/C++", view.Summary);
            var mixed = Assert.Single(view.Projects, c => c.Title.Contains("CMakePresets"));
            foreach (var term in new[] { "Candidate", "v143", "10.0.22621.0", "Inferred", "18.1.2", "Ninja" })
                Assert.Contains(term, mixed.Details);
            Assert.Equal(2, view.Installed.Count(c => c.Details.Contains("Unresolved candidate") &&
                c.Details.Contains("17.8.1") && c.Details.Contains("14.38.33130")));
            Assert.Contains("Inferred project", Assert.Single(view.Installed, c => c.Title.Contains("Clang")).Details);
            Assert.DoesNotContain(view.Installed, c => c.Details.Contains("· old"));
            var dependency = Assert.Single(view.Dependencies);
            Assert.Contains("Observed · fmt 10.0.0 · x64-windows", dependency.Details);
            Assert.DoesNotContain("x86", dependency.Details);
            var update = Assert.Single(view.Updates, c => c.Title.Contains("19.1.0"));
            foreach (var term in new[] { "Allowed by rule", "Compatible 19.1.0", "ABI", "runtime", "target", "Windows SDK" })
                Assert.Contains(term, update.Details);
            Assert.Equal(2, view.Updates.Count(c => c.Title.Contains("unsupported") && c.Details.Contains("Unknown · Unresolved candidate")));
            Assert.All(view.Updates, c => Assert.False(c.CanPreview));
            var replacement = Assert.Single(view.Updates, c => c.Title.Contains("simulated-toolset"));
            foreach (var term in new[] { "Incompatible", "Allowed by rule", "Unknown · unsupported", "Proposed family v142", "Simulation only" })
                Assert.Contains(term, replacement.Details);
        }
        finally { root.Delete(true); }
    }
}
