using System.Windows;

namespace VncHarbor.App;

public partial class ApplicationDialog : Window
{
    private readonly ManagerLifecycle lifecycle;

    internal ApplicationDialog(ManagerLifecycle lifecycle)
    {
        InitializeComponent();
        this.lifecycle = lifecycle;
        MinimizeBox.IsChecked = lifecycle.MinimizeToTray;
        Loaded += (_, _) => MinimizeBox.Focus();
    }

    private void Save(object sender, RoutedEventArgs e)
    {
        try { lifecycle.SaveCloseBehavior(MinimizeBox.IsChecked == true); }
        catch (Exception)
        {
            Feedback.Text = "Could not save application settings. Check file permissions and retry.";
            return;
        }
        DialogResult = true;
    }
}
