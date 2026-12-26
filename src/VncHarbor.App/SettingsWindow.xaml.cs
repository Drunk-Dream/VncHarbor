using System.ComponentModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
using VncHarbor.Core;

namespace VncHarbor.App;

public partial class SettingsWindow : Window
{
    private readonly ApplicationPreferenceState preferences;
    private readonly ViewerInstallation? installation;
    private bool ready, closePending;

    // Diagnostics replace only the native confirmation response; the real
    // closing policy, drafts and save actions remain in use.
    internal Func<bool>? ConfirmDiscard { get; set; }

    internal SettingsWindow(ApplicationPreferenceState preferences, ViewerInstallation? installation)
    {
        InitializeComponent();
        NativeWindowTheme.Attach(this);
        this.preferences = preferences;
        this.installation = installation;
        MaxHeight = Math.Max(MinHeight, SystemParameters.WorkArea.Height - 24);
        MaxWidth = Math.Max(MinWidth, SystemParameters.WorkArea.Width - 24);
        ThemeBox.SelectedItem = ThemeBox.Items.Cast<ComboBoxItem>().Single(i => Equals(i.Tag, preferences.Current.Theme));
        MinimizeBox.IsChecked = preferences.Current.MinimizeToTray;
        ViewerPage.StateChanged += ViewerChanged;
        Closing += ConfirmClose;
        ready = true;
        UpdateFooter();
    }

    private bool IsGeneral => GeneralTab.IsSelected;
    private ApplicationPreferences GeneralDraft => new(
        (ThemeBox.SelectedItem as ComboBoxItem)?.Tag as string ?? ApplicationPreferences.System,
        MinimizeBox.IsChecked == true);
    internal bool GeneralDirty => GeneralDraft != preferences.Current;
    internal bool HasDraft => GeneralDirty || ViewerPage.HasDraft;

    private void PageChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!ready || !ReferenceEquals(e.Source, Pages)) return;
        if (ViewerTab.IsSelected) ViewerPage.LoadOnce(installation);
        UpdateFooter();
    }

    private void GeneralChanged(object sender, RoutedEventArgs e)
    {
        if (!ready) return;
        GeneralFeedback.Text = "";
        UpdateFooter();
    }

    private void ViewerChanged()
    {
        UpdateFooter();
        if (closePending && !ViewerPage.OperationRunning)
        {
            closePending = false;
            Dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(Close));
        }
    }

    private void UpdateFooter()
    {
        if (!ready) return;
        GeneralTab.Header = GeneralDirty ? "General *" : "General";
        ViewerTab.Header = ViewerPage.HasDraft ? "TigerVNC Viewer *" : "TigerVNC Viewer";
        AutomationProperties.SetItemStatus(GeneralTab, GeneralDirty ? "Unsaved changes" : "");
        AutomationProperties.SetItemStatus(ViewerTab, ViewerPage.HasDraft ? "Unsaved changes" : "");
        SaveButton.Content = IsGeneral ? "Save General" : "Save Viewer";
        SaveButton.IsEnabled = IsGeneral ? GeneralDirty : ViewerPage.CanSave;
        DetectButton.Visibility = IsGeneral ? Visibility.Collapsed : Visibility.Visible;
        DetectButton.IsEnabled = ViewerPage.CanDetect;
        CloseButton.Content = HasDraft ? "Cancel" : "Close";
    }

    private async void Detect(object sender, RoutedEventArgs e)
    {
        if (ViewerPage.CanDetect) await ViewerPage.DetectAsync();
    }

    private void Save(object sender, RoutedEventArgs e)
    {
        if (IsGeneral)
        {
            if (!GeneralDirty) return;
            try
            {
                preferences.Save(GeneralDraft);
                GeneralFeedback.Text = "General settings saved.";
            }
            catch (Exception)
            {
                GeneralFeedback.Text = "Could not save application settings. Check file permissions and retry.";
            }
        }
        else ViewerPage.Save();
        UpdateFooter();
    }

    private void ConfirmClose(object? sender, CancelEventArgs e)
    {
        if (ViewerPage.OperationRunning)
        {
            e.Cancel = true;
            closePending = true;
            ViewerPage.CancelPendingOperation();
            return;
        }
        if (!HasDraft) return;
        bool discard = ConfirmDiscard?.Invoke() ?? MessageBox.Show(this,
            "Discard unsaved settings changes? Saved changes and completed downloads or removals remain in place.",
            "Unsaved settings", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;
        e.Cancel = !discard;
    }
}
