using System.Text.Json;
using SDKChecker.Core;
using SDKChecker.Infrastructure;
using SDKChecker.Infrastructure.Cpp;
using SDKChecker.Infrastructure.DotNet;
using SDKChecker.Infrastructure.Storage;
using Xunit;

namespace SDKChecker.Tests;

public sealed class CppTests : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("SDKChecker-cpp-");
    private readonly Dictionary<string, string> env = new();
    private string At(string file) => Path.GetFullPath(Path.Combine(root.FullName, file));
    private string Write(string file, string text = "")
    {
        var path = At(file);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }
    public void Dispose() => root.Delete(true);
    private const string Kit = "VC/Tools/MSVC/14.38.33130";
    private const string Cl = Kit + "/bin/Hostx64/x64/cl.exe";
    private const string Xml = """
        <Project xmlns="http://schemas.microsoft.com/developer/msbuild/2003">
          <PropertyGroup><WindowsTargetPlatformVersion>10.0.22621.0</WindowsTargetPlatformVersion></PropertyGroup>
          <PropertyGroup Condition="'$(Configuration)|$(Platform)'=='Debug|x64'"><PlatformToolset>v143</PlatformToolset></PropertyGroup>
          <PropertyGroup Condition="'$(Configuration)|$(Platform)'=='Release|Win32'"><PlatformToolset>v142</PlatformToolset></PropertyGroup>
        </Project>
        """;
    private string Listing => JsonSerializer.Serialize(new[] { "VS", "BuildTools" }.Select(name => new
        { installationPath = At(name), installationVersion = "17.8.1" }));

    private CppDetector Detector() => new(env.GetValueOrDefault, file => Path.GetFileName(file) switch
    {
        "cl.exe" => ("x64", "19.38.33130.0"), "clang.exe" => ("x64", "18.1.2.0"),
        "gcc.exe" => ("x64", "13.2.0"), _ => throw new InvalidOperationException()
    }, _ => Task.FromResult((0, Listing)));

    private string Layout()
    {
        Write("VS/" + Cl);
        Write("BuildTools/" + Cl);
        Write("VS/" + Kit + "/bin/Hostx64/x86/cl.exe");
        Write("VS/" + Kit + "/bin/Hostx86/x86/cl.exe");
        Write("msys64/ucrt64/bin/gcc.exe");
        Write("msys64/mingw64/bin/gcc.exe");
        var clang = Write("Program Files/LLVM/bin/clang.exe");
        env["ProgramFiles"] = At("Program Files");
        env["MSYSTEM"] = "UCRT64";
        env["VCToolsInstallDir"] = At("BuildTools/" + Kit);
        env["PATH"] = string.Join(';', Path.GetDirectoryName(At("VS/" + Cl)), Path.GetDirectoryName(At("BuildTools/" + Cl)),
            At("msys64/ucrt64/bin"), Path.GetDirectoryName(clang), Path.GetDirectoryName(clang)!.ToUpperInvariant());
        return clang;
    }

    [Fact]
    public async Task InventorySeparatesHostsFamiliesAndShellHints()
    {
        Layout();
        var rows = await Detector().DetectAsync("windows", default);
        var inventory = Inventory.FromObservations(rows);
        Assert.Equal(6, inventory.Count);
        var clang = Assert.Single(inventory, i => i.Evidence[0].Cpp!.Family == "Clang");
        Assert.Equal(3, clang.Evidence.Count);
        Assert.Single(clang.Aliases);
        Assert.Equal("18.1.2", clang.Evidence[0].Version);
        Assert.Contains(rows, r => r.Source.StartsWith("First PATH") && r.Id.CanonicalLocation == At("VS/" + Cl));
        Assert.Contains(rows, r => r.Source.StartsWith("Shadowed PATH") && r.Id.CanonicalLocation == At("BuildTools/" + Cl));
        Assert.Contains(rows, r => r.Source.EndsWith(" · VCToolsInstallDir") && r.Cpp!.Toolset == "v143");
        Assert.Contains(rows, r => r.Source == "pacman · MSYSTEM" && r.Version == "13.2.0");
        Assert.Contains(rows, r => r.Cpp!.System == "mingw64" && r.Source.Contains("differs"));
        Assert.Single(rows, r => r.Cpp!.Target == "x86" && r.Cpp.Host == "x64");
        Assert.DoesNotContain(rows, r => r.Cpp!.Host == "x86");
        var other = await Detector().DetectAsync("other", default);
        Assert.Equal(12, Inventory.FromObservations(rows.Concat(other)).Count);
    }

    [Fact]
    public async Task MixedTreeReloadAndPartialScope()
    {
        var clang = Layout();
        Write("app/test.sln");
        Write("app/test.csproj", "<Project/>");
        var vc = Write("app/test.vcxproj", Xml);
        Write("app/CMakeLists.txt", "execute_process(COMMAND secret)");
        Write("app/CMakePresets.json", JsonSerializer.Serialize(new { configurePresets = new[] {
            new { name = "local", generator = "Ninja", cacheVariables = new { CMAKE_CXX_COMPILER = clang } }
        } }));
        Write("app/vcpkg.json", """
            {"dependencies":["fmt",{"name":"curl","features":["ssl"],"version>=":"8.2.0"}],
             "features":{"gui":{"dependencies":["qt"]}},"builtin-baseline":"0123456789012345678901234567890123456789",
             "overrides":[{"name":"fmt","version":"10.0.0"}],"registries":["https://secret@example.com"]}
            """);
        Write("app/vcpkg_installed/vcpkg/status", "Package: fmt\nVersion: 10.0.0\nArchitecture: x64-windows\nStatus: install ok installed\n");
        Write("app/vcpkg_installed/nested.csproj");
        Write("app/CMakeFiles/hidden.vcxproj", Xml);
        Write("app/nested/main.c");
        Write("app/excluded/a.cpp");
        var pin = Write("outside/CMakeLists.txt");
        var spy = new Reject();
        var registry = DotNetDiscovery.CreateRegistry(() => [], spy, p => p, cpp: Detector());
        var db = At("temp.db");
        var scan = new DesktopScan(new([registry.Find("msvc")!]), new ProjectDiscovery(), new SqliteScanStore(db), new ReleaseChecks(null!));
        var settings = new ScanSettings(false, [At("app"), At("app/nested")], [At("app/excluded")], [vc, pin]);
        var saved = await scan.RefreshAsync(settings, new Progress<string>(), default);
        Assert.Equal(0, spy.Calls);
        var restored = (await new SqliteScanStore(db).LoadLatestDesktopAsync(default))!;
        var projects = restored.Desktop!.Projects;
        Assert.Equal(6, projects.Count);
        Assert.Single(projects, p => p.Project.ProjectPath.EndsWith(".csproj"));
        var visual = Assert.Single(projects, p => p.Project.ProjectPath == vc);
        Assert.Equal(SdkMatchStatus.Ambiguous, visual.Match.Status);
        Assert.Equal(2, visual.Match.Candidates.Count);
        Assert.Contains("10.0.22621.0", visual.Match.Evidence);
        Assert.Empty(Assert.Single(visual.AdditionalCppMatches).Candidates);
        var build = restored.Observations.First(r => r.Id == visual.Match.Candidates[0]).Cpp!;
        Assert.Equal("17.8.1", build.InstanceVersion);
        Assert.Equal("14.38.33130", build.ToolsetVersion);
        var config = visual.Project.Cpp!.Configurations[0];
        Assert.StartsWith("Incompatible", config.SimulateReplacement(vc, visual.Match.Candidates[0], build.Toolset, build with { ToolsetVersion = "14.29.1" }).Impact);
        Assert.Equal(clang, Assert.Single(restored.ProjectLinks).InstallationId.CanonicalLocation);
        var reverse = UpdateImpact.Reverse(projects);
        Assert.All(visual.Match.Candidates, id => Assert.Equal("Unresolved", Assert.Single(reverse[id]).Confidence));
        var packages = Assert.Single(projects, p => p.Project.ProjectPath.EndsWith("vcpkg.json")).Project.Cpp!;
        Assert.Contains("Override fmt 10.0.0", packages.Declarations);
        Assert.Contains("gui · qt", packages.Declarations);
        Assert.Contains("curl[ssl] >= 8.2.0", packages.Declarations);
        Assert.Contains(packages.Declarations, d => d.Contains("not a lock"));
        Assert.Equal("fmt 10.0.0 · x64-windows", Assert.Single(packages.Observations));
        Assert.DoesNotContain("secret", JsonSerializer.Serialize(restored));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            scan.RefreshAsync(settings, new Progress<string>(), new CancellationToken(true)));
        Assert.Equal(saved.CompletedAt, (await scan.RestoreAsync(default))!.CompletedAt);
        var partial = await scan.RefreshAsync(ScanSettings.ForFolder(At("outside")), new Progress<string>(), default);
        Assert.Equal(5, partial.Desktop!.Projects.Count(p => p.Stale));
        Assert.Empty(UpdateImpact.Reverse(partial.Desktop.Projects));
    }

    [Theory]
    [InlineData("truncated")]
    [InlineData("nonzero")]
    [InlineData("timeout")]
    [InlineData("absent")]
    [InlineData("oversize")]
    public async Task InvalidListingNeverProducesKits(string mode)
    {
        Write("VS/" + Cl);
        var detector = new CppDetector(_ => null, _ => throw new Xunit.Sdk.XunitException("unexpected probe"), _ => mode switch
        {
            "timeout" => throw new TimeoutException(),
            "absent" => throw new FileNotFoundException(),
            "nonzero" => Task.FromResult((1, Listing)),
            "oversize" => Task.FromResult((0, Listing + new string(' ', 1024 * 1024))),
            _ => Task.FromResult((0, Listing[..^1]))
        });
        Assert.Empty(await detector.DetectAsync("windows", default));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => detector.DetectAsync("windows", new CancellationToken(true)));
    }

    [Theory]
    [InlineData("../secret/clang.exe")]
    [InlineData(@"\\private\secret\clang.exe")]
    [InlineData(@"C:\tools\..\secret\clang.exe")]
    [InlineData(@"C:\tools\$env{secret}\clang.exe")]
    [InlineData(@"https://user:secret@host/clang.exe")]
    public async Task PresetPathsAreDataOnly(string path)
    {
        Write("CMakePresets.json", JsonSerializer.Serialize(new { include = new[] { "../secret" }, configurePresets = new[] {
            new { name = "bad", cacheVariables = new { CMAKE_C_COMPILER = path } }
        } }));
        var result = await Discover();
        Assert.DoesNotContain("secret", JsonSerializer.Serialize(result));
        Assert.True(Assert.Single(Assert.Single(result.Projects).Cpp!.Configurations).Uncertain);
    }

    private Task<DiscoveryResults> Discover() => new ProjectDiscovery().DiscoverAsync(
        ScanSettings.ForFolder(root.FullName), [], new Progress<string>(), default);

    [Fact]
    public async Task UnsupportedAndConflictingRequestsStayUnknown()
    {
        var clang = Layout();
        Write("conflict.vcxproj", Xml.Replace("v143</PlatformToolset>", "v143</PlatformToolset><PlatformToolset>v142</PlatformToolset>"));
        Write("import.vcxproj", Xml.Replace("</Project>", "<Import Project=\"../secret\"/></Project>"));
        Write("macro.vcxproj", Xml.Replace("v143", "$(secret)"));
        Write("CMakePresets.json", JsonSerializer.Serialize(new { configurePresets = new object[] {
            new { name = "mismatch", architecture = "Win32", cacheVariables = new { CMAKE_C_COMPILER = clang } },
            new { name = "vs", generator = "Visual Studio 17 2022", toolset = "v143", architecture = "x64" },
            new { name = "unsupported", inherits = "secret", cacheVariables = new { CMAKE_C_COMPILER = clang } }
        } }));
        var found = await Discover();
        var rows = await Detector().DetectAsync("windows", default);
        Assert.DoesNotContain("secret", JsonSerializer.Serialize(found));
        Assert.All(found.Projects, p => Assert.Null(p.Cpp!.Resolve(p, rows, "windows").Match.Link));
        var preset = found.Projects.Single(p => p.ProjectPath.EndsWith("json"));
        var extra = preset.Cpp!.Resolve(preset, rows, "windows").AdditionalCppMatches;
        Assert.Equal(2, extra[0].Candidates.Count);
        Assert.Empty(extra[1].Candidates);
    }

    [Fact]
    public async Task BoundedAndUnavailableMetadata()
    {
        Write("a.vcxproj", "<!DOCTYPE x><Project/>");
        Write("bad.vcxproj", new string(' ', 600000));
        Write("CMakePresets.json", "{");
        Write("vcpkg.json", """{"dependencies":["zlib"]}""");
        var path = Write("vcpkg_installed/vcpkg/status", "Package: zlib\nStatus: install ok installed");
        using var held = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None);
        var found = await Discover();
        Assert.Equal(4, found.Skipped.Count);
        Assert.Empty(found.Projects.Single(p => p.ProjectPath == At("vcpkg.json")).Cpp!.Observations);
    }

    [Fact]
    public async Task StableFeedIsPlatformSpecificPrivateAndAdvisory()
    {
        Layout();
        var rows = await Detector().DetectAsync("windows", default);
        var http = new Recorded();
        var source = new ReleaseSource(new HttpClient(http));
        var checks = new ReleaseChecks(source);
        var settings = ScanSettings.InventoryOnly;
        await checks.CheckAsync(settings, rows, [], null, default);
        Assert.Empty(await source.FetchAsync(new("cpp", "llvm-windows-x64", "preview"), default));
        Assert.Empty(await source.FetchAsync(new("cpp", "private"), default));
        Assert.Equal(0, http.Calls);
        settings = settings with { OnlineChecks = true };
        var report = await checks.CheckAsync(settings, rows, [], null, default);
        var row = Assert.Single(report.Rows, r => r.Verdict.LatestStable != null);
        Assert.Equal("19.1.0", row.Verdict.LatestStable);
        Assert.Equal(VersionStatus.Outdated, row.Verdict.Status);
        Assert.Equal(1, http.Calls);
        Assert.Empty(await source.FetchAsync(new("cpp", "llvm-windows-x86"), default));
        http.Preview = true;
        Assert.Empty(await source.FetchAsync(row.Key, default));
        http.Offline = true;
        var offline = await checks.CheckAsync(settings, rows, [], report, default);
        Assert.Equal(row.CheckedAt, Assert.Single(offline.Cache).CheckedAt);
        Assert.Contains(offline.Rows, r => r.Origin.Contains("Offline") && r.CheckedAt == row.CheckedAt);
        var target = new WinGetTarget(row.Target!, "Fixture.LLVM", "winget", "user", "18.1.2", "19.1.0", true, false);
        Assert.Null(UpdatePreview.Evaluate(row, Inventory.FromObservations(rows).Single(i => i.Id == row.Target), [target]).Target);
        Assert.Null(await new UpdateExecution(null!, null!).ExecuteAsync(target, true, default));
    }

    [Theory]
    [InlineData("18.1.2-rc1")]
    [InlineData("invalid")]
    [InlineData("1.2")]
    public async Task UnidentifiedClangCannotRequestReleases(string version)
    {
        Layout();
        var detector = new CppDetector(env.GetValueOrDefault, _ => ("x64", version), _ => Task.FromResult((0, "[]")));
        var rows = await detector.DetectAsync("windows", default);
        var settings = ScanSettings.InventoryOnly with { OnlineChecks = true };
        var report = await new ReleaseChecks(null!).CheckAsync(settings, rows, [], null, default);
        Assert.Empty(report.Cache);
        Assert.All(report.Rows, row => Assert.Null(row.Verdict.LatestStable));
    }

    [Fact]
    public async Task JunctionAliasAndLinkedStatus()
    {
        var clang = Layout();
        var alias = At("app/vcpkg_installed");
        Write("app/vcpkg.json", "{}");
        Write("Program Files/LLVM/bin/vcpkg/status", "Package: fmt\nStatus: install ok installed\nArchitecture: x86-windows");
        var start = new System.Diagnostics.ProcessStartInfo("powershell.exe")
        {
            UseShellExecute = false, CreateNoWindow = true,
            ArgumentList = { "-NoProfile", "-NonInteractive", "-Command",
                "$ErrorActionPreference='Stop'; $null=New-Item -ItemType Junction -Path $env:TEST_LINK -Target $env:TEST_ROOT" }
        };
        start.Environment["TEST_LINK"] = alias;
        start.Environment["TEST_ROOT"] = Path.GetDirectoryName(clang);
        using var process = System.Diagnostics.Process.Start(start)!;
        await process.WaitForExitAsync();
        Assert.Equal(0, process.ExitCode);
        try
        {
            env["PATH"] = alias;
            var rows = await Detector().DetectAsync("windows", default);
            var inventory = Assert.Single(Inventory.FromObservations(rows), r => r.Id.CanonicalLocation == clang);
            Assert.Equal(Path.Combine(alias, "clang.exe"), Assert.Single(inventory.Aliases));
            var found = await Discover();
            Assert.DoesNotContain("x86-windows", JsonSerializer.Serialize(found));
            Assert.Single(found.Skipped);
        }
        finally { Directory.Delete(alias); }
    }

    [Fact]
    public void SimulatedReplacementEvaluatesEachOwnerWithoutAnObservedVersion()
    {
        var proposed = new CppInstallation("MSVC", "x64", "x64", "Visual Studio Installer", "16.11", "14.29.30133");
        var rule = new CppConfiguration("Debug|x64", "x64", "v142", null, null, null, false);
        var id = new InstallationId("windows", "cpp", At(Cl));
        Assert.StartsWith("Allowed by rule", rule.SimulateReplacement("a", id, null, proposed).Impact);
        Assert.StartsWith("Incompatible", (rule with { Toolset = "v143" }).SimulateReplacement("b", id, null, proposed).Impact);
        Assert.StartsWith("Unknown", (rule with { Uncertain = true }).SimulateReplacement("c", id, null, proposed).Impact);
        Assert.Null(rule.Allows(proposed with { Host = "x86" }));
        Assert.Equal("v143", (proposed with { ToolsetVersion = "14.40.33807" }).Toolset);
        Assert.Null((proposed with { ToolsetVersion = "14.50.1" }).Toolset);
    }

    private sealed class Reject : IDotNetProcess
    {
        public int Calls;
        public Task<ListingResult> ListAsync(string executable, string argument, CancellationToken token)
        {
            Calls++;
            throw new InvalidOperationException();
        }
    }

    private sealed class Recorded : HttpMessageHandler
    {
        public int Calls;
        public bool Preview;
        public bool Offline;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Calls++;
            Assert.Equal("https://api.github.com/repos/llvm/llvm-project/releases/latest", request.RequestUri!.AbsoluteUri);
            if (Offline) throw new HttpRequestException();
            return Task.FromResult(new HttpResponseMessage { Content = new StringContent(JsonSerializer.Serialize(new
            {
                draft = false, prerelease = Preview, tag_name = "llvmorg-19.1.0",
                assets = new[] { new { name = "LLVM-19.1.0-win64.exe" } }
            })) });
        }
    }
}
