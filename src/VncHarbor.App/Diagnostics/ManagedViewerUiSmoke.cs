using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace VncHarbor.App;

internal static class ManagedViewerUiSmoke
{
    // Controlled HTTP only; successful executable transfers use the official CI fixture.
    private sealed class DownloadGate(HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        public volatile bool Hold, Entered;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            if (Hold && request.RequestUri!.AbsolutePath.Contains(".exe", StringComparison.OrdinalIgnoreCase))
            {
                Entered = true;
                await Task.Delay(Timeout.Infinite, token);
            }
            return await base.SendAsync(request, token);
        }
    }

    public static void Run(MainWindow window, ShellViewModel shell, SmokeScreenshots screenshots)
    {
        var folder = Directory.CreateTempSubdirectory("VncHarbor-managed-ui-");
        var fixture = Environment.GetEnvironmentVariable("VNCHARBOR_TEST_VIEWER");
        var legacy = Environment.GetEnvironmentVariable("VNCHARBOR_TEST_LEGACY_VIEWER");
        bool hasFixture = !string.IsNullOrEmpty(fixture) && File.Exists(fixture);
        bool hasLegacy = hasFixture && !string.IsNullOrEmpty(legacy) && File.Exists(legacy);
        var transport = new ManagedViewerSmoke.SyntheticHttp();
        if (hasFixture) transport.Bytes = File.ReadAllBytes(fixture!);
        var gate = new DownloadGate(transport);
        using var client = new HttpClient(gate);
        var diagnostics = new LocalDiagnostics(folder.FullName);
        var installation = new ViewerInstallation(folder.FullName, client, diagnostics);
        var originalPreferences = shell.Preferences.Current;
        var primaryVersion = new Version(1, 16, 2);
        var initialVersion = hasLegacy ? new Version(1, 13, 1) : primaryVersion;
        string preferencePath = Path.Combine(folder.FullName, "viewer.txt");

        void SetRelease(Version version, byte[] bytes)
        {
            transport.Tag = version.ToString();
            transport.DirectoryHtml = "<script>var files=" + System.Text.Json.JsonSerializer.Serialize(
                new Dictionary<string, object> { [$"vncviewer64-{version}.exe"] = new { sha256 = Convert.ToHexString(SHA256.HashData(bytes)) } }) + ";</script>";
            transport.Bytes = bytes;
        }

        void Sync()
        {
            window.Dispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
            window.UpdateLayout();
        }

        void Wait(Func<bool> ready, string message)
        {
            var elapsed = Stopwatch.StartNew();
            do
            {
                Sync();
                if (ready()) return;
                Thread.Sleep(25);
            } while (elapsed.Elapsed.TotalSeconds < 15);
            throw new InvalidOperationException(message);
        }

        static void Press(Button button)
        {
            Require(button.IsEnabled, "Expected action enabled: " + button.Name);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, button));
        }

        static SettingsWindow Host(ViewerSettingsPage page) => (SettingsWindow)Window.GetWindow(page)!;
        static string Mode(ViewerSettingsPage dialog) =>
            (dialog.ModeBox.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "";

        void Modal(Action<ViewerSettingsPage> inspect)
        {
            var settings = new SettingsWindow(shell.Preferences, installation) { Owner = window };
            var dialog = settings.ViewerPage;
            Exception? failure = null;
            bool visited = false;
            window.Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(() =>
            {
                try
                {
                    settings.ViewerTab.IsSelected = true;
                    Wait(() => dialog.BrowseButton.IsEnabled && dialog.ModeBox.IsEnabled, "Viewer settings did not load");
                    visited = true;
                    inspect(dialog);
                }
                catch (Exception ex) { failure = ex; }
                finally { if (settings.IsVisible) settings.Close(); }
            }));
            settings.ShowDialog();
            if (failure is not null) throw new InvalidOperationException("Managed settings smoke failed", failure);
            Require(visited, "Managed settings editor was not visited");
        }

        void Reopen()
        {
            // New installation object demonstrates on-disk persistence, not merely UI state.
            installation = new ViewerInstallation(folder.FullName, client, diagnostics);
        }

        void CheckRelease(ViewerSettingsPage dialog, Version version, bool installable = true)
        {
            Press(dialog.CheckReleaseButton);
            Wait(() => dialog.CheckReleaseButton.IsEnabled && !dialog.OperationRunning, "Official release check did not finish");
            Require(dialog.ReleaseStatus.Text.Contains(version.ToString()) && dialog.DownloadButton.IsEnabled == installable,
                "Official release/version was not reflected in the available operation");
        }

        void Download(ViewerSettingsPage dialog)
        {
            Press(dialog.DownloadButton);
            try { Wait(() => dialog.CheckReleaseButton.IsEnabled && !dialog.OperationRunning, "Managed Viewer transfer did not finish"); }
            catch (InvalidOperationException ex)
            {
                throw new InvalidOperationException($"Transfer status: {dialog.OperationStatus.Text}; managed: {dialog.ManagedStatus.Text}; held={gate.Hold}; requests={transport.Requests}", ex);
            }
        }

        void Select(ViewerSettingsPage dialog, string path)
        {
            var task = dialog.CheckAsync(path);
            Wait(() => task.IsCompleted, "Viewer selection did not finish");
            task.GetAwaiter().GetResult();
            Sync();
        }

        try
        {
            shell.Preferences.SetTheme(ShellViewModel.LightTheme);
            if (hasFixture) SetRelease(initialVersion, File.ReadAllBytes(hasLegacy ? legacy! : fixture!));
            Modal(dialog =>
            {
                Require(transport.Requests == 0 && installation.Managed.InstalledVersion is null &&
                    Mode(dialog) == "Automatic" && !dialog.DownloadButton.IsEnabled &&
                    !dialog.UseManagedButton.IsEnabled && !dialog.RemoveManagedButton.IsEnabled &&
                    dialog.CheckReleaseButton.Focusable && dialog.CheckReleaseButton.IsTabStop,
                    "Opening settings contacted the network or enabled unavailable actions");
                CheckRelease(dialog, initialVersion);
                screenshots.Capture(Host(dialog).Root, "28-managed-release-light.png", SmokeScreenshots.Kind.Settings);
                if (!hasFixture) return;

                // Explicit selection is committed immediately. Installing a managed copy
                // must not replace this hand-picked executable.
                Select(dialog, fixture!);
                Require(installation.ManualPath() == fixture && Mode(dialog) == "Manual" &&
                    dialog.EffectiveStatus.Text.Contains(primaryVersion.ToString()) &&
                    dialog.Location.Text.EndsWith(Path.GetFileName(fixture!), StringComparison.OrdinalIgnoreCase),
                    "A valid manual choice was not immediately reflected and persisted");

                gate.Hold = true;
                gate.Entered = false;
                Press(dialog.DownloadButton);
                Wait(() => gate.Entered, "Synthetic transfer did not reach download");
                Require(dialog.OperationPanel.IsVisible && dialog.CancelOperationButton.IsEnabled &&
                    dialog.CancelOperationButton.Focusable && !dialog.ModeBox.IsEnabled && !dialog.BrowseButton.IsEnabled,
                    "Download controls did not expose a cancelable operation");
                screenshots.Capture(Host(dialog).Root, "28a-managed-download-progress-light.png", SmokeScreenshots.Kind.Settings);
                Press(dialog.CancelOperationButton);
                Wait(() => dialog.DownloadButton.IsEnabled && !dialog.OperationRunning, "Canceled download did not become retryable");
                gate.Hold = false;
                Require(installation.Managed.InstalledVersion is null && installation.ManualPath() == fixture &&
                    Mode(dialog) == "Manual", "Cancel changed the current installation or selection");

                Download(dialog);
                Require(installation.Managed.InstalledVersion == initialVersion && installation.ManualPath() == fixture &&
                    Mode(dialog) == "Manual" && dialog.UseManagedButton.IsEnabled &&
                    dialog.ManagedPath.Visibility == Visibility.Visible,
                    "Download did not persist the copy independently of active selection");
            });

            if (!hasFixture)
            {
                Console.WriteLine("Managed Viewer UI checks passed: idle and explicit release check; executable fixture unavailable.");
                return;
            }

            Reopen();
            Modal(dialog =>
            {
                Require(installation.Managed.InstalledVersion == initialVersion && Mode(dialog) == "Manual" &&
                    dialog.UseManagedButton.IsEnabled, "Downloaded copy did not survive closing and reopening Settings");
                Press(dialog.UseManagedButton);
                Wait(() => installation.ManualPath() == ViewerInstallation.ManagedSelection && Mode(dialog) == "Managed",
                    "Use managed did not immediately select the verified copy");
                var effectivePath = dialog.Location.Text;
                Require(dialog.ManagedPath.Visibility == Visibility.Collapsed && dialog.Location.Visibility == Visibility.Visible,
                    "Active managed path must appear only once");

                // Invalid executable must not overwrite a valid choice on disk or in the UI.
                var invalid = Path.Combine(folder.FullName, "invalid.exe");
                File.WriteAllText(invalid, "not a PE executable");
                Select(dialog, invalid);
                Require(installation.ManualPath() == ViewerInstallation.ManagedSelection &&
                    Mode(dialog) == "Managed" && dialog.Location.Text == effectivePath &&
                    !string.IsNullOrWhiteSpace(dialog.Feedback.Text),
                    "Invalid manual selection replaced the saved/effective Viewer or omitted guidance");

                // A readable but nonreplaceable preference reproduces a durable-write failure.
                using (File.Open(preferencePath, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    Select(dialog, fixture!);
                    Require(Mode(dialog) == "Managed" && dialog.Location.Text == effectivePath &&
                        installation.ManualPath() == ViewerInstallation.ManagedSelection &&
                        !string.IsNullOrWhiteSpace(dialog.Feedback.Text),
                        "Viewer preference write failure did not roll back the visible selection");
                }
                Select(dialog, fixture!);
                Require(Mode(dialog) == "Manual" && installation.ManualPath() == fixture,
                    "Viewer selection could not recover after the write obstruction was removed");
                Select(dialog, "");
                Require(Mode(dialog) == "Automatic" && installation.ManualPath().Length == 0 &&
                    !string.IsNullOrWhiteSpace(dialog.EffectiveStatus.Text),
                    "Automatic mode was not retained independently of current availability");
                Press(dialog.UseManagedButton);
                Wait(() => installation.ManualPath() == ViewerInstallation.ManagedSelection && Mode(dialog) == "Managed",
                    "Switching back to managed failed");
            });

            if (hasLegacy)
            {
                Reopen();
                SetRelease(primaryVersion, File.ReadAllBytes(fixture!));
                Modal(dialog =>
                {
                    var oldPath = installation.Managed.InstalledPath;
                    CheckRelease(dialog, primaryVersion);
                    Require(dialog.DownloadButton.Content?.ToString() == "Update and use",
                        "An active managed update did not communicate immediate activation");
                    transport.Fail = true;
                    try { Download(dialog); }
                    finally { transport.Fail = false; }
                    Require(installation.Managed.InstalledVersion == initialVersion &&
                        installation.Managed.InstalledPath == oldPath &&
                        installation.ManualPath() == ViewerInstallation.ManagedSelection &&
                        Mode(dialog) == "Managed" && !string.IsNullOrWhiteSpace(dialog.ManagedFeedback.Text),
                        "Failed download changed the active managed copy or omitted its error");

                    // Installed files are immutable; obstruct atomic marker replacement
                    // and confirm the current managed version and UI remain usable.
                    string marker = Path.Combine(folder.FullName, "viewer-managed", "current.txt");
                    using (File.Open(marker, FileMode.Open, FileAccess.Read, FileShare.Read))
                    {
                        Download(dialog);
                        Require(installation.Managed.InstalledVersion == initialVersion &&
                            installation.Managed.InstalledPath == oldPath && Mode(dialog) == "Managed" &&
                            dialog.Location.Text == oldPath && !string.IsNullOrWhiteSpace(dialog.ManagedFeedback.Text),
                            "Failed activation switched to the uncommitted download");
                    }
                    Download(dialog);
                    Require(installation.Managed.InstalledVersion == primaryVersion &&
                        installation.ManualPath() == ViewerInstallation.ManagedSelection &&
                        Mode(dialog) == "Managed" && dialog.EffectiveStatus.Text.Contains(primaryVersion.ToString()) &&
                        installation.Managed.InstalledPath != oldPath && File.Exists(oldPath),
                        "Successful update did not atomically switch versions and retain older copies");
                });
            }

            Reopen();
            shell.Preferences.SetTheme(ShellViewModel.DarkTheme);
            var requests = transport.Requests;
            Modal(dialog =>
            {
                Require(transport.Requests == requests && dialog.RemoveManagedButton.IsEnabled &&
                    Mode(dialog) == "Managed" && dialog.Location.Text == installation.Managed.InstalledPath,
                    "Restored selected managed Viewer did not reflect persisted state");
                screenshots.Capture(Host(dialog).Root, "29-managed-installed-dark.png", SmokeScreenshots.Kind.Settings);
                Host(dialog).SizeToContent = SizeToContent.Manual;
                Host(dialog).Width = Host(dialog).MinWidth;
                Host(dialog).Height = Host(dialog).MinHeight;
                Sync();
                dialog.SettingsScroll.ScrollToHome();
                Sync();
                screenshots.Capture(Host(dialog).Root, "29a-managed-compact-dark.png", SmokeScreenshots.Kind.Settings);
                dialog.SettingsScroll.ScrollToEnd();
                Sync();
                Require(dialog.RemoveManagedButton.TranslatePoint(new Point(), dialog.SettingsScroll).Y >= -1 &&
                    dialog.RemoveManagedButton.TranslatePoint(new Point(0, dialog.RemoveManagedButton.ActualHeight), dialog.SettingsScroll).Y
                        <= dialog.SettingsScroll.ActualHeight + 1,
                    "Compact Viewer settings must allow reaching the managed actions");
                screenshots.Capture(Host(dialog).Root, "29b-managed-compact-scrolled-dark.png", SmokeScreenshots.Kind.Settings);
            });

            var managedPath = installation.Managed.InstalledPath!;
            Modal(dialog =>
            {
                dialog.ConfirmRemove = () => false;
                Press(dialog.RemoveManagedButton);
                Require(File.Exists(managedPath) && installation.ManualPath() == ViewerInstallation.ManagedSelection,
                    "Canceled removal modified the managed selection");

                dialog.ConfirmRemove = () => true;
                using (File.OpenRead(managedPath))
                {
                    Press(dialog.RemoveManagedButton);
                    Wait(() => !dialog.OperationRunning && dialog.RemoveManagedButton.IsEnabled, "Blocked removal did not finish");
                    Require(File.Exists(managedPath) && installation.ManualPath() == ViewerInstallation.ManagedSelection &&
                        Mode(dialog) == "Managed" && !string.IsNullOrWhiteSpace(dialog.ManagedFeedback.Text),
                        "A locked managed executable caused removal or a premature switch to automatic");
                }
            });

            // Preserve useful corruption/repair coverage while using the immediate selection path.
            using (var alter = new FileStream(managedPath, FileMode.Append, FileAccess.Write, FileShare.None))
                alter.WriteByte(42);
            Reopen();
            Modal(dialog =>
            {
                Require(!dialog.UseManagedButton.IsEnabled && Mode(dialog) == "Managed",
                    "Tampered managed copy was selectable or silently changed mode");
                CheckRelease(dialog, primaryVersion, installable: false);
                Require(!string.IsNullOrWhiteSpace(dialog.ManagedFeedback.Text) ||
                    !string.IsNullOrWhiteSpace(dialog.ManagedStatus.Text),
                    "Corrupt copy lacks visible guidance");
            });
            File.Delete(managedPath);
            Reopen();
            Modal(dialog =>
            {
                Require(!dialog.UseManagedButton.IsEnabled && Mode(dialog) == "Managed",
                    "Missing managed copy was selectable or silently changed mode");
                CheckRelease(dialog, primaryVersion);
                Download(dialog);
                Require(installation.Managed.InstalledVersion == primaryVersion &&
                    installation.ManualPath() == ViewerInstallation.ManagedSelection && File.Exists(installation.Managed.InstalledPath),
                    "Missing managed copy could not be repaired");
                dialog.ConfirmRemove = () => true;
                // A failed active-selection write must stop removal before deleting any copy.
                using (File.Open(preferencePath, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    Press(dialog.RemoveManagedButton);
                    Wait(() => !dialog.OperationRunning && dialog.RemoveManagedButton.IsEnabled, "Failed removal did not settle");
                    Require(installation.ManualPath() == ViewerInstallation.ManagedSelection &&
                        installation.Managed.InstalledVersion == primaryVersion && File.Exists(installation.Managed.InstalledPath) &&
                        Mode(dialog) == "Managed" && !string.IsNullOrWhiteSpace(dialog.ManagedFeedback.Text),
                        "Removal deleted a copy before automatic fallback was persisted");
                }
                Press(dialog.RemoveManagedButton);
                Wait(() => !dialog.OperationRunning && installation.ManualPath().Length == 0 &&
                    Mode(dialog) == "Automatic", "Confirmed removal did not fall back to automatic");
                Require(!installation.Managed.HasFiles && !File.Exists(managedPath),
                    "Confirmed removal left the managed executable or marker in place");
            });

            var records = File.ReadAllLines(Path.Combine(diagnostics.LogDirectory, LocalDiagnostics.FileName));
            foreach (var (kind,status) in new[] { ("ManagedReleaseCheck","Succeeded"),("ManagedDownload","Canceled"),
                ("ManagedDownload","Succeeded"),("ManagedActivation","Succeeded"),("ViewerSelection","Failed"),
                ("ViewerSelection","Succeeded"),("ManagedRemoval","Failed"),
                ("ManagedRemoval","Succeeded") })
                Require(records.Any(line => line.Contains(" " + kind + " ") && line.Contains(" status=" + status + " ")),
                    "Missing Settings diagnostic outcome: " + kind + "/" + status);
            if (hasLegacy)
                Require(records.Any(line => line.Contains(" ManagedActivation ") && line.Contains(" status=Failed ")),
                    "Failed managed activation was not recorded.");
            Require(records.All(line => !line.Contains(folder.FullName, StringComparison.OrdinalIgnoreCase) &&
                    !line.Contains(fixture!, StringComparison.OrdinalIgnoreCase)),
                "Managed Viewer diagnostics disclosed a raw path.");
            Console.WriteLine("Managed Viewer UI diagnostics outcomes and privacy passed.");
            Console.WriteLine("Managed Viewer UI checks passed: idle, explicit check, cancellation, independent install, immediate selection, persistence rollback, " +
                (hasLegacy ? "managed update failure/recovery, " : "") + "confirmation, removal preflight, repair and compact layout.");
        }
        finally
        {
            shell.Preferences.Save(originalPreferences);
            folder.Delete(recursive: true);
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
