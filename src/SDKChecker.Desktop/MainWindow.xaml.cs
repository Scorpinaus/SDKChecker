using System.Windows;
using System.IO;
using Microsoft.Win32;
using SDKChecker.Core;
using SDKChecker.Infrastructure;
using SDKChecker.Infrastructure.DotNet;
using SDKChecker.Infrastructure.Storage;

namespace SDKChecker.Desktop;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        var workspace = CreateWorkspace();
        DataContext = workspace;
        Loaded += async (_, _) => await workspace.RestoreAsync();
        Closing += (_, e) =>
        {
            if (!workspace.Updating) return;
            e.Cancel = true;
            workspace.Cancel.Execute(null);
        };
        Closed += (_, _) => workspace.Cancel.Execute(null);
    }

    private WorkspaceViewModel CreateWorkspace()
    {
#if DEBUG
        if (Environment.GetCommandLineArgs().Contains("--simulate-winget"))
        {
            var mode = Environment.GetEnvironmentVariable("SDKCHECKER_SIMULATION") switch
            {
                "failure" => SimulationMode.Failure,
                "changed" => SimulationMode.Changed,
                "mismatch" => SimulationMode.Mismatch,
                _ => SimulationMode.Success
            };
            Title = $"SDKChecker · WinGet simulation · {mode}";
            var fixture = new UpdateSimulation(mode, 4000);
            var path = Environment.GetEnvironmentVariable("SDKCHECKER_SIMULATION_DB") ??
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "SDKChecker", "simulation.db");
            return new(fixture, fixture, () => null, () => null,
                card => new UpdateDialog(card) { Owner = this }.ShowDialog(), fixture.Targets,
                new UpdateExecution(fixture, new SqliteScanStore(path)));
        }
#endif
        var store = new SqliteScanStore();
        var scan = new DesktopScan(DotNetDiscovery.CreateRegistry(), new ProjectDiscovery(), store, new ReleaseChecks(new ReleaseSource()));
        return new(scan, store, PickFolder, PickProject);
    }

    private string? PickProject()
    {
        var dialog = new OpenFileDialog { Title = "Pin a project", Filter = "Project manifests|*.csproj;*.fsproj;*.vbproj;package.json;pyproject.toml;requirements.txt;module-info.java;pom.xml;settings.gradle;settings.gradle.kts;build.gradle;build.gradle.kts;go.mod;go.work;Cargo.toml;pubspec.yaml;composer.json;*.php;*.vcxproj;CMakePresets.json;CMakeLists.txt;vcpkg.json;*.cpp;*.c;*.cc;*.cxx" };
        return dialog.ShowDialog(this) == true ? dialog.FileName : null;
    }

    private string? PickFolder()
    {
        var dialog = new OpenFolderDialog { Title = "Select a folder or drive" };
        return dialog.ShowDialog(this) == true ? dialog.FolderName : null;
    }
}
