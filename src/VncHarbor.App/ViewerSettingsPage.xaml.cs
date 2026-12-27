using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using VncHarbor.App.Localization;

namespace VncHarbor.App;

public partial class ViewerSettingsPage : UserControl
{
    private readonly SettingsText text;
    private ViewerInstallation installation = null!;
    private bool initialized, busy, syncingMode;
    private string choice = "";
    private bool hasManagedFiles, managedUsable, managedMissing;
    private Version? installedVersion;
    private ManagedViewerRelease? release;
    private CancellationTokenSource? operation;
    public event Action? StateChanged;
    internal bool OperationRunning => operation != null;
    internal Func<bool>? ConfirmRemove { get; set; }

    public ViewerSettingsPage()
    {
        InitializeComponent();
        text = new SettingsText(this);
    }

    private void Display(TextBlock target, Func<string> value) => text.Set(target, TextBlock.TextProperty, value);
    private void ButtonLabel(Button target, Func<string> value) => text.Set(target, ContentControl.ContentProperty, value);

    internal async void LoadOnce(ViewerInstallation? source)
    {
        if (initialized) return;
        initialized = true;
        if (source == null)
        {
            IsEnabled = false;
            Display(EffectiveStatus, () => Loc.Get("Settings_Unavailable"));
            return;
        }
        installation = source;
        busy = true;
        UpdateActions();
        try
        {
            choice = installation.ManualPath();
            await RefreshEffectiveAsync();
            RefreshManaged();
        }
        catch (Exception)
        {
            Display(EffectiveStatus, () => Loc.Get("Settings_SelectionUnavailable"));
            SetError(Feedback, "Settings_ReadViewerFailed");
        }
        finally { busy = false; SyncMode(); UpdateActions(); }
    }

    private static string Mode(string selection) => selection == ViewerInstallation.ManagedSelection
        ? "Managed" : selection.Length == 0 ? "Automatic" : "Manual";

    private void SyncMode()
    {
        syncingMode = true;
        try { ModeBox.SelectedItem = ModeBox.Items.Cast<ComboBoxItem>().Single(i => Equals(i.Tag, Mode(choice))); }
        finally { syncingMode = false; }
    }

    private async void ModeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!initialized || installation == null || syncingMode || busy) return;
        var requested = (ModeBox.SelectedItem as ComboBoxItem)?.Tag as string;
        if (requested == Mode(choice)) return;
        if (requested == "Manual") await BrowseAsync();
        else if (requested == "Managed") await CheckAsync(ViewerInstallation.ManagedSelection);
        else if (requested == "Automatic") await CheckAsync("");
        SyncMode();
    }

    private async void Browse(object sender, RoutedEventArgs e) => await BrowseAsync();

    private async Task BrowseAsync()
    {
        if (busy) return;
        var picker = new OpenFileDialog { Title = Loc.Get("Settings_ChooseViewer"), Filter = Loc.Get("Settings_ExeFilter") };
        if (picker.ShowDialog(Window.GetWindow(this)) == true) await CheckAsync(picker.FileName);
        SyncMode();
    }

    // Local selection is persisted only after verification. Automatic does not
    // require an executable to be present; discovery happens on each future open.
    internal async Task CheckAsync(string path)
    {
        if (busy || installation == null) return;
        busy = true;
        SetError(Feedback, "");
        UpdateActions();
        try
        {
            if (path != ViewerInstallation.ManagedSelection && path.Length != 0 && installation.Managed.OwnsPath(path))
            {
                SetError(Feedback, "Settings_ManagedPathRejected");
                return;
            }
            if (path.Length == 0)
            {
                installation.Save("");
                choice = "";
                await RefreshEffectiveAsync();
                return;
            }
            using var image = await Task.Run(() => installation.Resolve(path));
            if (image == null)
            {
                SetError(Feedback, path == ViewerInstallation.ManagedSelection
                    ? "Settings_ManagedDownloadRepair"
                    : "Settings_InvalidExecutable");
                return;
            }
            if (choice != path) installation.Save(path);
            choice = path;
            ShowEffective(image);
        }
        catch (Exception)
        {
            SetError(Feedback, "Settings_ApplyViewerFailed");
        }
        finally { busy = false; SyncMode(); RefreshManaged(); }
    }

    private async Task RefreshEffectiveAsync()
    {
        try
        {
            using var image = await Task.Run(() => installation.Resolve(choice));
            ShowEffective(image);
        }
        catch (Exception)
        {
            ShowEffective(null);
            SetError(Feedback, "Settings_InspectViewerFailed");
        }
    }

    private void ShowEffective(ViewerImage? image)
    {
        var mode = Mode(choice);
        string? source = image?.Source, version = image?.Version;
        bool supportsPassword = image?.SupportsAutomaticPassword == true;
        Display(EffectiveStatus, () =>
        {
            var modeLabel = Loc.Get("Settings_Mode" + mode);
            if (version == null)
                return mode == "Automatic" ? Loc.Get("Settings_NoViewer") :
                    Loc.Format("Settings_ViewerUnavailable", modeLabel);
            string detected = source switch
            {
                "Program Files" => Loc.Get("Settings_SourceProgramFiles"),
                "Installed" => Loc.Get("Settings_SourceInstalled"),
                "Scoop" => Loc.Get("Settings_SourceScoop"),
                "PATH" => Loc.Get("Settings_SourcePath"),
                "Manual" => Loc.Get("Settings_ModeManual"),
                "Managed" => Loc.Get("Settings_ModeManaged"),
                _ => Loc.Get("Settings_UnknownSource")
            };
            string displayVersion = version == "Unknown" ? Loc.Get("Settings_UnknownVersion") : version;
            return mode == "Automatic" ? Loc.Format("Settings_AutomaticVersion", modeLabel, detected, displayVersion) :
                Loc.Format("Settings_ModeVersion", modeLabel, displayVersion);
        });
        Location.Text = image?.FileName ?? (mode == "Manual" ? choice : "");
        Location.Visibility = string.IsNullOrEmpty(Location.Text) ? Visibility.Collapsed : Visibility.Visible;
        text.Set(EffectiveStatus, FrameworkElement.ToolTipProperty, () => version is null
            ? mode == "Automatic" ? Loc.Get("Settings_AutoDetectAgain") : Loc.Get("Settings_ChooseValidViewer")
            : supportsPassword ? Loc.Get("Settings_SavedPasswordAvailable") : Loc.Get("Settings_ManualAuthentication"));
        if (image == null && mode != "Automatic")
            SetError(Feedback, mode == "Manual" ? "Settings_SelectedInvalid"
                : "Settings_RepairManaged");
    }

    private void SetError(TextBlock target, string message)
    {
        Display(target, () => message.Length == 0 ? "" : Loc.Get(message));
        target.Visibility = message.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void RefreshManaged()
    {
        try
        {
            installedVersion = installation.Managed.InstalledVersion;
            var path = installation.Managed.InstalledPath;
            hasManagedFiles = installation.Managed.HasFiles;
            using var verified = installation.Managed.Resolve();
            managedUsable = verified != null;
            managedMissing = installedVersion is not null && path is null;
            Display(ManagedStatus, () => installedVersion is not null
                ? managedUsable ? choice == ViewerInstallation.ManagedSelection ? Loc.Format("Settings_ManagedVersionSelected", installedVersion) : Loc.Format("Settings_ManagedVersionReady", installedVersion)
                    : managedMissing ? Loc.Format("Settings_ManagedVersionMissing", installedVersion)
                        : Loc.Format("Settings_ManagedVersionDamaged", installedVersion)
                : hasManagedFiles ? Loc.Get("Settings_ManagedNoVerified") : Loc.Get("Settings_NotInstalled"));
            ManagedPath.Text = path ?? "";
            bool duplicate = choice == ViewerInstallation.ManagedSelection && Location.Visibility == Visibility.Visible &&
                string.Equals(Location.Text, path, StringComparison.OrdinalIgnoreCase);
            ManagedPath.Visibility = string.IsNullOrEmpty(path) || duplicate ? Visibility.Collapsed : Visibility.Visible;
        }
        catch (Exception)
        {
            Display(ManagedStatus, () => Loc.Get("Settings_ManagedUnavailable"));
            ManagedPath.Visibility = Visibility.Collapsed;
            installedVersion = null;
            hasManagedFiles = false;
            managedUsable = managedMissing = false;
        }
        UpdateActions();
    }

    private bool CanDownload => release is { CanInstall:true } available &&
        (installedVersion is null || available.Version > installedVersion || managedMissing && available.Version == installedVersion);

    private void UpdateActions()
    {
        ModeBox.IsEnabled = BrowseButton.IsEnabled = CheckReleaseButton.IsEnabled = !busy && installation != null;
        UseManagedButton.IsEnabled = !busy && managedUsable && choice != ViewerInstallation.ManagedSelection;
        RemoveManagedButton.IsEnabled = !busy && hasManagedFiles;
        DownloadButton.IsEnabled = !busy && CanDownload;
        ButtonLabel(DownloadButton, () => installedVersion is null ? Loc.Get("Settings_Download")
            : choice == ViewerInstallation.ManagedSelection ? Loc.Get("Settings_UpdateUse") : managedMissing ? Loc.Get("Settings_Repair") : Loc.Get("Settings_Update"));
        CancelOperationButton.IsEnabled = operation is not null && !operation.IsCancellationRequested;
        StateChanged?.Invoke();
    }

    private async void CheckRelease(object sender, RoutedEventArgs e)
    {
        await RunManagedOperation(false, async token =>
        {
            release = null;
            var latest = await Task.Run(() => installation.Managed.CheckAsync(token), token);
            token.ThrowIfCancellationRequested();
            release = latest;
            Display(ReleaseStatus, () => installedVersion is not null && latest.Version <= installedVersion && managedUsable
                ? Loc.Format("Settings_UpToDate", latest.Version)
                : Loc.Format("Settings_Version", latest.Version));
            if (!latest.CanInstall)
                SetError(ManagedFeedback, "Settings_VerifyReleaseFailed");
            else if (installedVersion is not null && latest.Version == installedVersion && !managedUsable && !managedMissing)
                SetError(ManagedFeedback, "Settings_RemoveDamaged");
        }, "Settings_CheckReleaseFailed");
    }

    private async void Download(object sender, RoutedEventArgs e)
    {
        if (!CanDownload || release is not { } available) return;
        bool updatingActive = choice == ViewerInstallation.ManagedSelection;
        await RunManagedOperation(true, async token =>
        {
            var progress = new Progress<double>(value =>
            {
                if (operation?.Token != token || !double.IsFinite(value)) return;
                DownloadProgress.Value = Math.Clamp(value,0,1);
                Display(OperationStatus, () => value >= 1 ? Loc.Get("Settings_VerifyingDownload") :
                    Loc.Format("Settings_Downloading", value));
            });
            // The transfer, file writes and integrity checks can be lengthy;
            // keep them off the dispatcher while Progress reports to the UI.
            await Task.Run(async () =>
            {
                await installation.Managed.InstallAsync(available, progress, token);
                token.ThrowIfCancellationRequested();
                // Persist the verified installed version independently of selection.
                // When managed is active, this explicit Update and use is the switch.
                installation.Managed.Activate(available);
            }, token);
            if (updatingActive)
            {
                SetError(Feedback, "");
                await RefreshEffectiveAsync();
            }
        }, "Settings_InstallFailed");
    }

    private async void UseManaged(object sender, RoutedEventArgs e)
    {
        await CheckAsync(ViewerInstallation.ManagedSelection);
    }

    private async void RemoveManaged(object sender, RoutedEventArgs e)
    {
        if (busy || !hasManagedFiles) return;
        var confirmed = ConfirmRemove?.Invoke() ?? MessageBox.Show(Window.GetWindow(this),
             Loc.Get("Settings_RemoveConfirm"),
            Loc.Get("Settings_RemoveManaged"), MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;
        if (!confirmed) return;
        busy = true;
        SetError(ManagedFeedback, "");
        UpdateActions();
        try
        {
            // The manager checks every executable for in-use locks first.
            // A failed selection write prevents any deletion, and a successful
            // fallback cannot leave new connections pointing at removed files.
            installation.Managed.Remove(() =>
            {
                if (choice != ViewerInstallation.ManagedSelection) return;
                installation.Save("");
                choice = "";
                SetError(Feedback, "");
            });
        }
        catch (ManagedViewerInUseException)
        {
            SetError(ManagedFeedback, "Settings_CloseManagedFirst");
        }
        catch (InvalidOperationException)
        {
            SetError(ManagedFeedback, "Settings_RemoveFailed");
        }
        catch (Exception)
        {
            SetError(ManagedFeedback, "Settings_RemovePermissions");
        }
        finally
        {
            await RefreshEffectiveAsync();
            busy = false;
            SyncMode();
            RefreshManaged();
        }
    }

    private async Task RunManagedOperation(bool downloading, Func<CancellationToken,Task> action, string error)
    {
        if (busy) return;
        using var source = new CancellationTokenSource();
        operation = source;
        busy = true;
        SetError(ManagedFeedback, "");
        OperationPanel.Visibility = Visibility.Visible;
        DownloadProgress.Visibility = downloading ? Visibility.Visible : Visibility.Collapsed;
        DownloadProgress.Value = 0;
        Display(OperationStatus, () => downloading ? Loc.Get("Settings_PreparingDownload") : Loc.Get("Settings_CheckingRelease"));
        ButtonLabel(CancelOperationButton, () => downloading ? Loc.Get("Settings_CancelDownload") : Loc.Get("Settings_CancelCheck"));
        UpdateActions();
        CancelOperationButton.Focus();
        try { await action(source.Token); }
        catch (OperationCanceledException) when (source.IsCancellationRequested)
        {
            if (!downloading) Display(ReleaseStatus, () => Loc.Get("Settings_NotChecked"));
        }
        catch (Exception)
        {
            if (!downloading) Display(ReleaseStatus, () => Loc.Get("Settings_ReleaseUnavailable"));
            SetError(ManagedFeedback, error);
        }
        finally
        {
            operation = null;
            busy = false;
            OperationPanel.Visibility = Visibility.Collapsed;
            RefreshManaged();
            if (IsVisible)
            {
                if (downloading && UseManagedButton.IsEnabled) UseManagedButton.Focus();
                else if (DownloadButton.IsEnabled) DownloadButton.Focus();
                else CheckReleaseButton.Focus();
            }
        }
    }

    private void CancelOperation(object sender, RoutedEventArgs e)
    {
        if (operation is null) return;
        operation.Cancel();
        Display(OperationStatus, () => Loc.Get("Settings_Canceling"));
        UpdateActions();
    }

    internal void CancelPendingOperation() => CancelOperation(this, new RoutedEventArgs());
}
