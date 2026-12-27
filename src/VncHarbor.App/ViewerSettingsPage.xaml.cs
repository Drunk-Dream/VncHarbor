using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace VncHarbor.App;

public partial class ViewerSettingsPage : UserControl
{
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

    public ViewerSettingsPage() => InitializeComponent();

    internal async void LoadOnce(ViewerInstallation? source)
    {
        if (initialized) return;
        initialized = true;
        if (source == null)
        {
            IsEnabled = false;
            EffectiveStatus.Text = "Viewer settings unavailable";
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
            EffectiveStatus.Text = "Viewer selection unavailable";
            SetError(Feedback, "Could not read Viewer settings. Check file permissions or choose a Viewer.");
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
        var picker = new OpenFileDialog { Title = "Choose TigerVNC Viewer", Filter = "Viewer executable (*.exe)|*.exe" };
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
                SetError(Feedback, "Choose Use managed for an app-managed Viewer.");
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
                    ? "Managed Viewer unavailable. Download or repair it below."
                    : "This file is not recognized as TigerVNC Viewer. Browse to a trusted Viewer executable.");
                return;
            }
            if (choice != path) installation.Save(path);
            choice = path;
            ShowEffective(image);
        }
        catch (Exception)
        {
            SetError(Feedback, "Could not apply Viewer selection. Check file permissions and retry.");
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
            SetError(Feedback, "Could not inspect the selected Viewer. Check file permissions or choose another Viewer.");
        }
    }

    private void ShowEffective(ViewerImage? image)
    {
        var mode = Mode(choice);
        EffectiveStatus.Text = image != null ? $"{mode}" + (mode == "Automatic" ? $" · {image.Source}" : "") + $" · Version {image.Version}"
            : mode == "Automatic" ? "Automatic · No Viewer found" : $"{mode} · Viewer unavailable";
        Location.Text = image?.FileName ?? (mode == "Manual" ? choice : "");
        Location.Visibility = string.IsNullOrEmpty(Location.Text) ? Visibility.Collapsed : Visibility.Visible;
        EffectiveStatus.ToolTip = image is null
            ? mode == "Automatic" ? "Automatic detection will run again when opening a connection." : "Select a valid Viewer to open new connections."
            : image.SupportsAutomaticPassword ? "Saved-password integration available." : "This version uses manual authentication.";
        if (image == null && mode != "Automatic")
            SetError(Feedback, mode == "Manual" ? "The selected file is not recognized as TigerVNC Viewer. Browse to another executable."
                : "Managed Viewer unavailable. Repair it or choose another source.");
    }

    private static void SetError(TextBlock target, string message)
    {
        target.Text = message;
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
            ManagedStatus.Text = installedVersion is not null
                ? managedUsable ? $"Version {installedVersion}" + (choice == ViewerInstallation.ManagedSelection ? " · Selected" : " · Ready")
                    : managedMissing ? $"Missing · Version {installedVersion}"
                        : $"Damaged · Version {installedVersion}"
                : hasManagedFiles ? "No verified installed version" : "Not installed";
            ManagedPath.Text = path ?? "";
            bool duplicate = choice == ViewerInstallation.ManagedSelection && Location.Visibility == Visibility.Visible &&
                string.Equals(Location.Text, path, StringComparison.OrdinalIgnoreCase);
            ManagedPath.Visibility = string.IsNullOrEmpty(path) || duplicate ? Visibility.Collapsed : Visibility.Visible;
        }
        catch (Exception)
        {
            ManagedStatus.Text = "Managed installation unavailable";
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
        DownloadButton.Content = installedVersion is null ? "Download"
            : choice == ViewerInstallation.ManagedSelection ? "Update and use" : managedMissing ? "Repair" : "Update";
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
            ReleaseStatus.Text = $"Version {latest.Version}" +
                (installedVersion is not null && latest.Version <= installedVersion && managedUsable ? " · Up to date" : "");
            if (!latest.CanInstall)
                SetError(ManagedFeedback, "Could not verify this release. Download is unavailable.");
            else if (installedVersion is not null && latest.Version == installedVersion && !managedUsable && !managedMissing)
                SetError(ManagedFeedback, "Remove the damaged managed copy, then download it again.");
        }, "Could not check the official release. Retry or browse to a local Viewer.");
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
                OperationStatus.Text = value >= 1 ? "Verifying download…" : $"Downloading… {value:P0}";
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
        }, "Could not install the verified Viewer. Retry; the previous selection is unchanged.");
    }

    private async void UseManaged(object sender, RoutedEventArgs e)
    {
        await CheckAsync(ViewerInstallation.ManagedSelection);
    }

    private async void RemoveManaged(object sender, RoutedEventArgs e)
    {
        if (busy || !hasManagedFiles) return;
        var confirmed = ConfirmRemove?.Invoke() ?? MessageBox.Show(Window.GetWindow(this),
            "Remove managed Viewer copies? Existing Scoop, PATH and manual installations remain. If Managed is selected, new connections will use automatic detection.",
            "Remove managed Viewer", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;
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
        catch (InvalidOperationException ex)
        {
            SetError(ManagedFeedback, ex.Message.Contains("Close all managed", StringComparison.Ordinal)
                ? "Close all managed Viewer windows before removing." : "Could not remove the managed Viewer. Check the installation and retry.");
        }
        catch (Exception)
        {
            SetError(ManagedFeedback, "Could not remove the managed Viewer. Check file permissions or close managed Viewer windows, then retry.");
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
        OperationStatus.Text = downloading ? "Preparing download…" : "Checking release…";
        CancelOperationButton.Content = downloading ? "Cancel download" : "Cancel check";
        UpdateActions();
        CancelOperationButton.Focus();
        try { await action(source.Token); }
        catch (OperationCanceledException) when (source.IsCancellationRequested)
        {
            if (!downloading) ReleaseStatus.Text = "Not checked";
        }
        catch (Exception)
        {
            if (!downloading) ReleaseStatus.Text = "Release unavailable";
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
        OperationStatus.Text = "Canceling…";
        UpdateActions();
    }

    internal void CancelPendingOperation() => CancelOperation(this, new RoutedEventArgs());
}
