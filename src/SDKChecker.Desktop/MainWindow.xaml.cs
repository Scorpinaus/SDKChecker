using System.Windows;
using Microsoft.Win32;
using SDKChecker.Core;
using SDKChecker.Infrastructure.DotNet;
using SDKChecker.Infrastructure.Storage;

namespace SDKChecker.Desktop;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        var scan = new DesktopScan(DotNetDiscovery.CreateRegistry(), new DotNetProjectReader(), new SqliteScanStore());
        var workspace = new WorkspaceViewModel(scan, PickFolder);
        DataContext = workspace;
        Loaded += async (_, _) => await workspace.RestoreAsync();
        Closed += (_, _) => workspace.Cancel.Execute(null);
    }

    private string? PickFolder()
    {
        var dialog = new OpenFolderDialog { Title = "Choose the folder containing your project files" };
        return dialog.ShowDialog(this) == true ? dialog.FolderName : null;
    }
}
