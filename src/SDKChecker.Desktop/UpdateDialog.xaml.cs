using System.Windows;

namespace SDKChecker.Desktop;

public partial class UpdateDialog : Window
{
    public UpdateDialog(ResultCard card)
    {
        InitializeComponent();
        DataContext = card;
    }

    private void Confirm(object sender, RoutedEventArgs e) => DialogResult = true;
}
