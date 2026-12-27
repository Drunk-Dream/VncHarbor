using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using VncHarbor.Core;

namespace VncHarbor.App;

public partial class SettingsWindow : Window
{
    private readonly ApplicationPreferenceState preferences;
    private readonly ViewerInstallation? installation;
    private bool ready, closePending;

    internal SettingsWindow(ApplicationPreferenceState preferences, ViewerInstallation? installation, string? dataDirectory = null)
    {
        InitializeComponent();
        NativeWindowTheme.Attach(this);
        this.preferences = preferences;
        this.installation = installation;
        AboutPage.Configure(dataDirectory);
        MaxHeight = Math.Max(MinHeight, SystemParameters.WorkArea.Height - 24);
        MaxWidth = Math.Max(MinWidth, SystemParameters.WorkArea.Width - 24);
        SyncGeneral();
        ViewerPage.StateChanged += ViewerChanged;
        Closing += OnClosing;
        ready = true;
    }

    private void SyncGeneral()
    {
        // Changing the controls to reflect durable state must not trigger a
        // second write, particularly while rolling back a failed save.
        bool wasReady = ready;
        ready = false;
        try
        {
            ThemeBox.SelectedItem = ThemeBox.Items.Cast<ComboBoxItem>().Single(i => Equals(i.Tag, preferences.Current.Theme));
            MinimizeBox.IsChecked = preferences.Current.MinimizeToTray;
            TrayHelp.Visibility = preferences.Current.MinimizeToTray ? Visibility.Visible : Visibility.Collapsed;
        }
        finally { ready = wasReady; }
    }

    private void PageChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!ready || !ReferenceEquals(e.Source, Pages)) return;
        if (ViewerTab.IsSelected) ViewerPage.LoadOnce(installation);
    }

    private void GeneralChanged(object sender, RoutedEventArgs e)
    {
        if (!ready) return;
        var feedback = ReferenceEquals(sender, ThemeBox) ? ThemeFeedback : CloseFeedback;
        var next = ReferenceEquals(sender, ThemeBox)
            ? preferences.Current with { Theme = (ThemeBox.SelectedItem as ComboBoxItem)?.Tag as string ?? preferences.Current.Theme }
            : preferences.Current with { MinimizeToTray = MinimizeBox.IsChecked == true };
        if (next == preferences.Current) return;

        try
        {
            preferences.Save(next);
            feedback.Text = "";
            feedback.Visibility = Visibility.Collapsed;
        }
        catch (Exception)
        {
            feedback.Text = "Could not apply this setting. Check file permissions and try again.";
            feedback.Visibility = Visibility.Visible;
        }
        SyncGeneral();
    }

    private void ViewerChanged()
    {
        if (closePending && !ViewerPage.OperationRunning)
        {
            closePending = false;
            Dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(Close));
        }
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        // A dropdown handles its first Escape itself. Otherwise Escape is
        // equivalent to the standard native close button, not a discard.
        if (!e.Handled && e.Key == Key.Escape)
        {
            e.Handled = true;
            Close();
        }
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (!ViewerPage.OperationRunning) return;
        e.Cancel = true;
        closePending = true;
        ViewerPage.CancelPendingOperation();
    }
}
