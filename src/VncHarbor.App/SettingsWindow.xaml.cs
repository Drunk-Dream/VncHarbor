using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using VncHarbor.Core;
using VncHarbor.App.Localization;

namespace VncHarbor.App;

public partial class SettingsWindow : Window
{
    private readonly ApplicationPreferenceState preferences;
    private readonly ViewerInstallation? installation;
    private readonly SettingsText text;
    private bool ready, closePending;

    internal SettingsWindow(ApplicationPreferenceState preferences, ViewerInstallation? installation, string? dataDirectory = null)
    {
        InitializeComponent();
        text = new SettingsText(this);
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
            LanguageBox.SelectedItem = LanguageBox.Items.Cast<ComboBoxItem>().Single(i => Equals(i.Tag, preferences.Current.Language));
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
        var feedback = ReferenceEquals(sender, ThemeBox) ? ThemeFeedback :
            ReferenceEquals(sender, LanguageBox) ? LanguageFeedback : CloseFeedback;
        var next = ReferenceEquals(sender, ThemeBox)
            ? preferences.Current with { Theme = (ThemeBox.SelectedItem as ComboBoxItem)?.Tag as string ?? preferences.Current.Theme }
            : ReferenceEquals(sender, LanguageBox)
                ? preferences.Current with { Language = (LanguageBox.SelectedItem as ComboBoxItem)?.Tag is LanguagePreference language ? language : preferences.Current.Language }
                : preferences.Current with { MinimizeToTray = MinimizeBox.IsChecked == true };
        if (next == preferences.Current) return;

        try
        {
            preferences.Save(next);
            text.Set(feedback, TextBlock.TextProperty, () => "");
            feedback.Visibility = Visibility.Collapsed;
        }
        catch (PreferencePresentationException)
        {
            text.Set(feedback, TextBlock.TextProperty, () => Loc.Get("Settings_PresentationFailed"));
            feedback.Visibility = Visibility.Visible;
        }
        catch (Exception)
        {
            text.Set(feedback, TextBlock.TextProperty, () => Loc.Get("Settings_SaveFailed"));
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
