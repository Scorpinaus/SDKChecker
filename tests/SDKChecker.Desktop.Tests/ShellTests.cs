using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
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
                var uri = new Uri($"/SDKChecker.Desktop;component/{app.StartupUri}", UriKind.Relative);
                var window = (Window)Application.LoadComponent(uri);
                CheckLayout(window);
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

    private static void CheckLayout(Window window)
    {
        var root = Assert.IsType<DockPanel>(window.Content);
        var tabs = Assert.Single(root.Children.OfType<TabControl>());
        var items = tabs.Items.Cast<TabItem>().ToArray();
        Assert.Equal(new[] { "Dashboard", "Installed", "Projects" }, items.Select(i => i.Header));
        var focus = window.GetBindingExpression(FocusManager.FocusedElementProperty)!;
        Assert.Same(items[0], window.FindName(focus.ParentBinding.ElementName));
        Assert.Equal(0, tabs.SelectedIndex);
        var views = items.Select(i => i.Content).ToArray();
        Assert.Equal(3, views.Distinct().Count());

        foreach (int index in new[] { 0, 1, 2, 0 })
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
                var view = Assert.IsType<ContentControl>(tabs.SelectedContent);
                var message = Assert.IsType<TextBlock>(view.Content);
                Assert.Contains("Refresh", new TextRange(message.ContentStart, message.ContentEnd).Text);
                Assert.Equal(TextWrapping.Wrap, message.TextWrapping);
                Assert.InRange(message.ActualWidth, 1, size.Width);
                Assert.True(message.ActualHeight > 0);
            }
        }
    }
}
