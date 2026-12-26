using System.Windows;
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
        var store = new SqliteScanStore();
        var scan = new DesktopScan(DotNetDiscovery.CreateRegistry(), new ProjectDiscovery(), store, new ReleaseChecks(new ReleaseSource()));
        var workspace = new WorkspaceViewModel(scan, store, PickFolder, PickProject);
        DataContext = workspace;
        Loaded += async (_, _) => await workspace.RestoreAsync();
        Closed += (_, _) => workspace.Cancel.Execute(null);
    }

    private string? PickProject()
    {
        var dialog = new OpenFileDialog { Title = "Pin a project", Filter = "Project manifests|*.csproj;*.fsproj;*.vbproj;package.json;pyproject.toml;requirements.txt" };
        return dialog.ShowDialog(this) == true ? dialog.FileName : null;
    }

    private string? PickFolder()
    {
        var dialog = new OpenFolderDialog { Title = "Select a folder or drive" };
        return dialog.ShowDialog(this) == true ? dialog.FolderName : null;
    }
}
