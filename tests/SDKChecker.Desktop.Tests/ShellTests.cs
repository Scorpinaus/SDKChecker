using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using SDKChecker.Core;
using Xunit;

namespace SDKChecker.Desktop.Tests;

public class ShellTests
{
    [Fact]
    public void ShellKeepsViewsAndSelectionAcrossNavigationAndResizing()
    {
        // WPF needs an STA thread. Lay out the content without showing a window.
        ExceptionDispatchInfo? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                var app = new App();
                app.InitializeComponent();
#pragma warning disable WPF0001 // Inspect the Fluent theme configured in App.xaml.
                Assert.Equal(ThemeMode.Dark, app.ThemeMode);
#pragma warning restore WPF0001
                var window = new MainWindow();
                CheckLayout(window);
                CheckPopulatedLayout(window);
                CheckUpdateDialog();
                window.Close();
                app.Shutdown();
            }
            catch (Exception error)
            {
                failure = ExceptionDispatchInfo.Capture(error);
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        failure?.Throw();
    }

    private static void CheckUpdateDialog()
    {
        var card = new ResultCard("Preview", new string('x', 1200));
        var dialog = new UpdateDialog(card);
        var root = Assert.IsType<DockPanel>(dialog.Content);
        var size = new Size(330, 200);
        root.Measure(size);
        root.Arrange(new Rect(size));
        root.UpdateLayout();
        var buttons = root.Children.OfType<WrapPanel>().Single().Children.OfType<Button>().ToArray();
        Assert.Equal(2, buttons.Length);
        Assert.True(buttons[0].IsCancel);
        Assert.False(buttons[1].IsDefault);
        Assert.Equal("CancelButton", dialog.GetBindingExpression(FocusManager.FocusedElementProperty)!.ParentBinding.ElementName);
        var scroll = root.Children.OfType<ScrollViewer>().Single();
        Assert.True(scroll.ActualHeight > 0);
        Assert.Equal(TextWrapping.Wrap, Assert.IsType<TextBlock>(scroll.Content).TextWrapping);
        dialog.Close();
    }

    private static void CheckPopulatedLayout(Window window)
    {
        var path = new string('a', 140);
        var row = new InstallationObservation(new("windows", "dotnet-sdk", path), "10.0.303", path, "host");
        var project = new DotNetProject(path + ".csproj", ["net8.0"], null, null);
        var match = DotNetSdkMatcher.Match(project, "windows", [row], default);
        var java = new InstallationObservation(new("windows", "java", path + "jdk"), "21.0.2+13", path + "jdk", "JAVA_HOME")
            { Java = new(true, "Eclipse Temurin", "hotspot"), ComponentName = "Java JDK", Architecture = "x64" };
        var module = new ProjectManifest(path + "pom.xml", [], null, null)
            { Java = new(true, [], [new("demo", path + "module-info.java", [new("java.sql", true, true)])], [], []) };
        var javaMatch = JavaMatcher.Match(module, "windows", [java], default);
        var maven = new InstallationObservation(new("windows", "maven", path + "maven"), "3.9.6", path + "mvn.cmd", MavenVersion.FirstPath)
            { ComponentName = "Apache Maven" };
        var pom = new ProjectManifest(path + "maven-pom.xml", [], null, null)
            { Maven = new("3.9.6", null, ["[3.9,4)"], false, false, [], [], [new("test", "dependency", null, "test", false)], [], [], []) };
        var mavenMatch = MavenMatcher.Match(pom, "windows", [maven], default);
        var gradle = new InstallationObservation(new("windows", "gradle", path + "cache"), "8.5", path + "gradle", GradleVersion.Cache + "bin");
        var build = new ProjectManifest(path + "settings.gradle.kts", [], null, null)
            { Gradle = new([], [":child"], "8.5", "bin", false, null, null, [17], false, [new("runtimeClasspath", "a:b", "1.0", true)], []) };
        var gradleResult = GradleMatcher.Resolve(build, "windows", [gradle], default);
        var go = new InstallationObservation(new("windows", "go", path + "Go"), "1.21.9", path + "go.exe", GoVersion.FirstPath)
            { ComponentName = "Go", Architecture = "amd64" };
        var app = new ProjectManifest(path + "go.mod", [], null, null)
            { Go = new("fixture/app", new("1.22.0", "go1.22.3", false), [], [new("checksum only", "fixture/lib", "v1.0.0")], []) };
        var goResult = new ProjectResult(app, new(SdkMatchStatus.Unavailable, "1.21.9 fails minimum 1.22.0", [], null));
        var results = new ScanView(new("test", DateTimeOffset.Now, DateTimeOffset.Now, [row, java, maven, gradle, go], [])
            { Desktop = new(path, [new(project, match), new(module, javaMatch), new(pom, mavenMatch), gradleResult, goResult])
                {
                    Releases = new([], [new(new("dotnet-sdk", "dotnet-sdk"), path, row.Version, null,
                        new(VersionStatus.Outdated, "11.0.100", "11.0.100"), "Offline · cached", DateTimeOffset.Now),
                        new(new("adoptium", "temurin-21-x64-hotspot-jdk"), path, java.Version, null,
                            new(VersionStatus.Outdated, "21.0.3+9", null), "Disabled · cached", DateTimeOffset.Now)
                            { Target = java.Id, Impact = "Unknown · no project constraint available" },
                        new(GradleVersion.Current, gradle.ObservedLocation, gradle.Version, build.Gradle.Rule,
                            new(VersionStatus.Incompatible, "9.9.4", null), "Disabled · cached", DateTimeOffset.Now)
                            { Target = gradle.Id, ProjectPath = build.ProjectPath, Impact = "Incompatible · wrapper 8.5 excludes 9.9.4" },
                        new(new("go", "amd64"), app.ProjectPath, null, app.Go.Rule,
                            new(VersionStatus.Unknown, "1.22.4", "1.22.4"), "Disabled · cached", DateTimeOffset.Now)
                            { ProjectPath = app.ProjectPath, Impact = "Allowed by rule · go 1.22.0 accepts 1.22.4" },
                        new(MavenVersion.Stable3, maven.ObservedLocation, maven.Version, pom.Maven.VersionRule,
                            new(VersionStatus.Incompatible, "3.10.3", null), "Disabled · cached", DateTimeOffset.Now)
                            { Target = maven.Id, ProjectPath = pom.ProjectPath, Impact = "Incompatible · wrapper 3.9.6 excludes 3.10.3" }])
                } });
        window.DataContext = new { Results = results, Folder = path, Busy = false, Status = "Showing saved results" };
        var root = (DockPanel)window.Content;
        var tabs = root.Children.OfType<TabControl>().Single();
        for (int i = 0; i < 5; i++)
        {
            tabs.SelectedIndex = i;
            foreach (var size in new[] { new Size(880, 540), new Size(410, 270) })
            {
                root.Measure(size);
                root.Arrange(new Rect(size));
                root.UpdateLayout();
                var list = ((DockPanel)tabs.SelectedContent).Children.OfType<ListBox>().Single();
                Assert.Equal(5, list.Items.Count);
                Assert.True(list.ActualHeight > 0, $"No room for list in tab {i} at {size}");
                Assert.InRange(list.ActualWidth, 1, size.Width);
                Assert.Equal(ScrollBarVisibility.Disabled, ScrollViewer.GetHorizontalScrollBarVisibility(list));
            }
        }
    }

    private static void CheckLayout(Window window)
    {
        Assert.IsType<WorkspaceViewModel>(window.DataContext);
        Assert.Equal(new[] { Key.F5, Key.Escape }, window.InputBindings.Cast<KeyBinding>().Select(k => k.Key));
        var root = Assert.IsType<DockPanel>(window.Content);
        var tabs = Assert.Single(root.Children.OfType<TabControl>());
        var items = tabs.Items.Cast<TabItem>().ToArray();
        Assert.Equal(new[] { "Dashboard", "Installed", "Projects", "Dependencies", "Updates", "Settings" }, items.Select(i => i.Header));
        var focus = window.GetBindingExpression(FocusManager.FocusedElementProperty)!;
        Assert.Same(items[0], window.FindName(focus.ParentBinding.ElementName));
        Assert.Equal(0, tabs.SelectedIndex);
        var views = items.Select(i => i.Content).ToArray();
        Assert.Equal(6, views.Distinct().Count());

        foreach (int index in new[] { 0, 1, 2, 3, 4, 5, 0 })
        {
            tabs.SelectedIndex = index;
            foreach (var size in new[] { new Size(880, 540), new Size(410, 270) })
            {
                root.Measure(size);
                root.Arrange(new Rect(size));
                root.UpdateLayout();
                Assert.Same(views[index], tabs.SelectedContent);
                Assert.True(items[index].Focusable);
                Assert.NotNull(items[index].FocusVisualStyle);
                if (index == 5)
                {
                    var scroll = Assert.IsType<ScrollViewer>(tabs.SelectedContent);
                    Assert.True(scroll.ViewportHeight > 0);
                    var settings = Assert.IsType<StackPanel>(scroll.Content);
                    var toolchains = Assert.Single(settings.Children.OfType<TextBox>(), t =>
                        System.Windows.Automation.AutomationProperties.GetName(t) == "Approved local Maven toolchains.xml");
                    Assert.True(toolchains.Focusable);
                    continue;
                }
                var view = Assert.IsType<DockPanel>(tabs.SelectedContent);
                var message = index == 2 ? ((DockPanel)view.Children[0]).Children.OfType<TextBlock>().Single()
                    : Assert.IsType<TextBlock>(view.Children[0]);
                Assert.Contains("Refresh", message.Text);
                Assert.Equal(TextWrapping.Wrap, message.TextWrapping);
                Assert.InRange(message.ActualWidth, 1, size.Width);
                Assert.True(message.ActualHeight > 0);
            }
        }
    }
}
