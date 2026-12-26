using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace VncHarbor.App;

public partial class ViewerSettingsPage : UserControl
{
    private ViewerInstallation installation = null!;
    private bool initialized;
    private string? savedChoice;
    public event Action? StateChanged;
    internal bool HasDraft => selectionValid && (savedChoice != manual || pendingActivation != null);
    internal bool CanSave => !busy && HasDraft;
    internal bool CanDetect => initialized && installation != null && !busy;
    internal bool OperationRunning => operation != null;
    private string manual = "";
    private bool selectionValid, busy, hasManagedFiles, managedUsable, managedMissing;
    private Version? installedVersion;
    private ManagedViewerRelease? release;
    private (ManagedViewerRelease Release, string Path)? staged;
    private ManagedViewerRelease? pendingActivation;
    private CancellationTokenSource? operation;

    public ViewerSettingsPage()
    {
        InitializeComponent();
    }

    internal async void LoadOnce(ViewerInstallation? source)
    {
        if (initialized) return;
        initialized = true;
        if (source == null)
        {
            IsEnabled = false;
            Feedback.Text = "Viewer installation settings are unavailable in this preview.";
            StateChanged?.Invoke();
            return;
        }
        installation = source;
        RefreshManaged();
        try
        {
            savedChoice = installation.ManualPath();
            manual = savedChoice;
            await CheckAsync(manual);
        }
        catch (Exception) { Feedback.Text = "Cannot read Viewer settings. Choose a Viewer or try auto-detection."; }
        finally { UpdateActions(); }
    }

    internal async Task DetectAsync() => await CheckAsync("", explicitAutomatic: true);

    private async void Browse(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFileDialog { Title = "Choose TigerVNC Viewer", Filter = "Viewer executable (*.exe)|*.exe" };
        if (picker.ShowDialog(Window.GetWindow(this)) == true) await CheckAsync(picker.FileName);
        else Feedback.Text = "Selection canceled. The previous choice is unchanged.";
    }

    internal async Task CheckAsync(string path, bool explicitAutomatic = false)
    {
        if (busy) return;
        busy = true;
        selectionValid = false;
        pendingActivation = null;
        UpdateActions();
        Location.Text = path == ViewerInstallation.ManagedSelection ? "" : path;
        Feedback.Text = "Checking Viewer…";
        try
        {
            if (path != ViewerInstallation.ManagedSelection && path.Length != 0 && installation.Managed.OwnsPath(path))
            {
                Feedback.Text = "This is an app-managed Viewer. Choose Use managed instead of Browse.";
                return;
            }
            using var image = await Task.Run(() => installation.Resolve(path));
            if (image == null)
            {
                if (explicitAutomatic && path.Length == 0)
                {
                    manual = "";
                    Feedback.Text = savedChoice == ""
                        ? "No TigerVNC Viewer found. Automatic detection is already selected for future launches."
                        : "No TigerVNC Viewer found. Save to auto-detect on future launches.";
                    selectionValid = true;
                }
                else Feedback.Text = path.Length == 0
                    ? "No TigerVNC Viewer found. Browse to the Viewer executable or check the official release below."
                    : path == ViewerInstallation.ManagedSelection
                        ? "The managed Viewer is missing or failed integrity verification. Remove and download again, or choose another Viewer."
                        : "This file is not recognized as TigerVNC Viewer. Browse to the correct executable or use auto-detect.";
                return;
            }
            manual = path;
            Location.Text = image.FileName;
            var mode = path.Length == 0 ? $"Detected · {image.Source}"
                : path == ViewerInstallation.ManagedSelection ? "Selected · Managed" : "Selected";
            var version = string.IsNullOrWhiteSpace(image.Version) ? "Version unavailable" : $"Version {image.Version}";
            var authentication = image.SupportsAutomaticPassword
                ? "Saved-password integration available."
                : "Use manual authentication with this version.";
            Feedback.Text = $"{mode} · TigerVNC · {version}\n" +
                (path.Length == 0 ? "Auto-detect on launch. " : "") + authentication;
            selectionValid = true;
        }
        catch (Exception)
        {
            if (explicitAutomatic && path.Length == 0)
            {
                manual = "";
                Feedback.Text = savedChoice == ""
                    ? "Could not check for a Viewer. Automatic detection remains selected for future launches."
                    : "Could not check for a Viewer. Save to auto-detect on future launches.";
                selectionValid = true;
            }
            else Feedback.Text = "Could not check the Viewer. Check file permissions and try again.";
        }
        finally
        {
            busy = false;
            UpdateActions();
            if (IsVisible && !IsKeyboardFocusWithin) BrowseButton.Focus();
        }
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
                ? managedUsable ? $"Installed · Version {installedVersion} · Managed by VncHarbor"
                    : managedMissing ? $"Missing · Version {installedVersion} · Download again"
                        : $"Damaged · Version {installedVersion} · Remove and download again"
                : hasManagedFiles ? "Local managed files are present. No active version." : "No managed Viewer installed.";
            ManagedPath.Text = path ?? "";
            ManagedPath.Visibility = string.IsNullOrEmpty(path) ? Visibility.Collapsed : Visibility.Visible;
        }
        catch (Exception)
        {
            ManagedStatus.Text = "Could not inspect the local managed Viewer.";
            ManagedPath.Visibility = Visibility.Collapsed;
            installedVersion = null;
            hasManagedFiles = false;
            managedUsable = managedMissing = false;
        }
        UpdateActions();
    }

    private bool CanDownload => release is { CanInstall:true } available &&
        (installedVersion is null || available.Version > installedVersion || managedMissing && available.Version == installedVersion) &&
        (staged is null || staged.Value.Release != available);

    private void UpdateActions()
    {
        BrowseButton.IsEnabled = CheckReleaseButton.IsEnabled = !busy;
        UseManagedButton.IsEnabled = !busy && (managedUsable || staged is not null);
        RemoveManagedButton.IsEnabled = !busy && (hasManagedFiles || staged is not null);
        DownloadButton.IsEnabled = !busy && CanDownload;
        DownloadButton.Content = installedVersion is null ? "Download" : "Update";
        if (staged is not null && release == staged.Value.Release)
            DownloadButton.Content = "Downloaded";
        CancelOperationButton.IsEnabled = operation is not null && !operation.IsCancellationRequested;
        StateChanged?.Invoke();
    }

    private async void CheckRelease(object sender, RoutedEventArgs e)
    {
        await RunManagedOperation(false, async token =>
        {
            release = null;
            ReleaseStatus.ToolTip = null;
            ManagedFeedback.Text = "";
            ReleaseStatus.Text = "Checking the official release…";
            var latest = await installation.Managed.CheckAsync(token);
            token.ThrowIfCancellationRequested();
            if (staged is { } prior && prior.Release != latest)
            {
                staged = null;
                if (pendingActivation != null)
                {
                    pendingActivation = null;
                    selectionValid = false;
                    Feedback.Text = "The official release information changed. Download and verify it again, or select another Viewer.";
                }
            }
            release = latest;
            ReleaseStatus.Text = $"Official TigerVNC · Version {latest.Version}\n{latest.DownloadUrl.Host}";
            ReleaseStatus.ToolTip = latest.DownloadUrl.AbsoluteUri + (latest.CanInstall ? $"\nChecksum: {latest.VerificationSource} ({latest.Algorithm})" : "");
            if (!latest.CanInstall)
                ManagedFeedback.Text = "No trusted integrity check is available for this release. Download disabled.";
            else if (installedVersion is not null && latest.Version < installedVersion)
                ManagedFeedback.Text = "No newer supported release is available.";
            else if (installedVersion is not null && latest.Version == installedVersion && !managedUsable && !managedMissing)
                ManagedFeedback.Text = "The managed copy failed integrity verification. Remove it, then download this version again.";
            else if (installedVersion is not null && latest.Version == installedVersion && managedUsable)
                ManagedFeedback.Text = "No newer supported release is available.";
            else
                ManagedFeedback.Text = $"Checksum: {latest.VerificationSource} ({latest.Algorithm}). Choose Download, Use managed and Save.";
        }, "Could not check the official release. Retry or browse to a local Viewer.");
    }

    private async void Download(object sender, RoutedEventArgs e)
    {
        if (!CanDownload || release is not { } available) return;
        await RunManagedOperation(true, async token =>
        {
            ManagedFeedback.Text = "";
            var progress = new Progress<double>(value =>
            {
                if (operation?.Token != token || !double.IsFinite(value)) return;
                DownloadProgress.Value = Math.Clamp(value,0,1);
                OperationStatus.Text = value >= 1 ? "Checking the downloaded file…" : $"Downloading… {value:P0}";
            });
            var path = await installation.Managed.InstallAsync(available,progress,token);
            token.ThrowIfCancellationRequested();
            staged = (available,path);
            ManagedFeedback.Text = $"Version {available.Version} downloaded and integrity checked. Choose Use managed and Save to activate.";
        }, "Could not download and verify the Viewer. Retry or use a local Viewer. The previous installation remains unchanged.");
    }

    private async void UseManaged(object sender, RoutedEventArgs e)
    {
        if (busy) return;
        if (staged is { } ready)
        {
            manual = ViewerInstallation.ManagedSelection;
            pendingActivation = ready.Release;
            Location.Text = ready.Path;
            Feedback.Text = $"Selected · Managed · Version {ready.Release.Version}\nSave to activate this downloaded Viewer.";
            selectionValid = true;
            UpdateActions();
            FocusSave();
        }
        else await CheckAsync(ViewerInstallation.ManagedSelection);
    }

    private void RemoveManaged(object sender, RoutedEventArgs e)
    {
        if (busy || !hasManagedFiles && staged is null) return;
        var confirmed = MessageBox.Show(Window.GetWindow(this),
            "Remove the Viewer copies managed by VncHarbor? Existing PATH, Scoop and manually installed software will remain. If the managed Viewer is selected, return to automatic detection.",
            "Remove managed Viewer",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No);
        if (confirmed != MessageBoxResult.Yes) return;
        try
        {
            installation.Managed.Remove();
            staged = null;
            pendingActivation = null;
            bool selected = manual == ViewerInstallation.ManagedSelection;
            // Removal is independently confirmed. Do not leave a saved selection
            // pointing at a copy that the user has just removed.
            try
            {
                if (installation.ManualPath() == ViewerInstallation.ManagedSelection) installation.Save("");
                savedChoice = installation.ManualPath();
            }
            catch (Exception)
            {
                ManagedFeedback.Text = "Managed files removed, but selection could not be reset. Choose Auto-detect and Save.";
                selected = true;
            }
            if (selected) _ = CheckAsync("",explicitAutomatic:true);
            if (!ManagedFeedback.Text.Contains("could not be reset"))
                ManagedFeedback.Text = "Managed Viewer removed.";
        }
        catch (InvalidOperationException ex) { ManagedFeedback.Text = ex.Message; }
        catch (Exception) { ManagedFeedback.Text = "Could not remove the managed Viewer. Check file permissions and retry."; }
        finally { RefreshManaged(); }
    }

    private async Task RunManagedOperation(bool downloading, Func<CancellationToken,Task> action, string error)
    {
        if (busy) return;
        using var source = new CancellationTokenSource();
        operation = source;
        busy = true;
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
            if (!downloading) ReleaseStatus.Text = "Release check canceled.";
            ManagedFeedback.Text = downloading ? "Download canceled. Existing selection unchanged." : "Release check canceled.";
        }
        catch (Exception)
        {
            if (!downloading) ReleaseStatus.Text = "Release information unavailable.";
            ManagedFeedback.Text = error;
        }
        finally
        {
            operation = null;
            busy = false;
            OperationPanel.Visibility = Visibility.Collapsed;
            RefreshManaged();
            if (IsVisible)
            {
                if (downloading && staged is not null) UseManagedButton.Focus();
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

    private void FocusSave() => (Window.GetWindow(this) as SettingsWindow)?.SaveButton.Focus();

    internal void Save()
    {
        if (!CanSave) return;
        bool unchanged;
        try { unchanged = installation.ManualPath() == manual; }
        catch (Exception)
        {
            Feedback.Text = "Could not read Viewer settings. Check permissions and retry.";
            return;
        }

        bool activated = false;
        if (pendingActivation is { } ready)
        {
            try { installation.Managed.Activate(ready); }
            catch (Exception)
            {
                Feedback.Text = "Could not activate the downloaded Viewer. Check managed files and retry.";
                FocusSave();
                return;
            }
            activated = true;
            pendingActivation = null;
            staged = null;
            RefreshManaged();
        }
        try { if (!unchanged) installation.Save(manual); }
        catch (Exception)
        {
            Feedback.Text = activated
                ? "Managed version is installed, but the Viewer selection could not be saved. Retry Save."
                : "Could not save Viewer settings. Check permissions and try again.";
            FocusSave();
            return;
        }
        savedChoice = manual;
        Feedback.Text += "\nViewer settings saved. Open a connection to use it.";
        UpdateActions();
    }
}
