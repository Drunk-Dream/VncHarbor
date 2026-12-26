using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace VncHarbor.App;

internal static class ManagedViewerUiSmoke
{
    // Controlled HTTP fixture. No network and no real Viewer launch.
    private sealed class DownloadGate(HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        public volatile bool Hold, Entered;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
        {
            if (Hold && request.RequestUri!.AbsolutePath.Contains(".exe",StringComparison.OrdinalIgnoreCase))
            {
                Entered = true;
                await Task.Delay(Timeout.Infinite,token);
            }
            return await base.SendAsync(request,token);
        }
    }

    public static void Run(MainWindow window, ShellViewModel shell, SmokeScreenshots screenshots)
    {
        var folder = Directory.CreateTempSubdirectory("VncHarbor-managed-ui-");
        var fixture = Environment.GetEnvironmentVariable("VNCHARBOR_TEST_VIEWER");
        bool hasFixture = !string.IsNullOrEmpty(fixture) && File.Exists(fixture);
        var transport = new ManagedViewerSmoke.SyntheticHttp();
        if (hasFixture) transport.Bytes = File.ReadAllBytes(fixture!);
        var gate = new DownloadGate(transport);
        using var client = new HttpClient(gate);
        var installation = new ViewerInstallation(folder.FullName,client);
        var originalPreferences = shell.Preferences.Current;

        void Sync()
        {
            window.Dispatcher.Invoke(() => { },DispatcherPriority.ContextIdle);
            window.UpdateLayout();
        }
        void Wait(Func<bool> ready,string message)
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
        static void Press(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,button));
        static SettingsWindow Host(ViewerSettingsPage page) => (SettingsWindow)Window.GetWindow(page)!;
        void Modal(Action<ViewerSettingsPage> inspect)
        {
            var settings = new SettingsWindow(shell.Preferences, installation) { Owner = window, ConfirmDiscard = () => true };
            var dialog = settings.ViewerPage;
            Exception? failure = null;
            bool visited = false;
            window.Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle,new Action(() =>
            {
                try
                {
                    settings.ViewerTab.IsSelected = true;
                    Wait(() => dialog.BrowseButton.IsEnabled && settings.DetectButton.IsEnabled,"Viewer settings did not load");
                    visited = true;
                    inspect(dialog);
                }
                catch (Exception ex) { failure = ex; }
                finally { if (settings.IsVisible) settings.Close(); }
            }));
            settings.ShowDialog();
            if (failure is not null) throw new InvalidOperationException("Managed settings smoke failed",failure);
            Require(visited,"Managed settings editor was not visited");
        }
        void CheckRelease(ViewerSettingsPage dialog)
        {
            Press(dialog.CheckReleaseButton);
            Wait(() => dialog.CheckReleaseButton.IsEnabled,"Official release check did not finish");
            Require(dialog.ReleaseStatus.Text.Contains("1.16.2") && dialog.DownloadButton.IsEnabled,
                "Available verified release did not enable download");
        }
        void Stage(ViewerSettingsPage dialog)
        {
            Press(dialog.DownloadButton);
            Wait(() => dialog.UseManagedButton.IsEnabled,"Managed Viewer download did not stage");
            Require(dialog.ManagedFeedback.Text.Contains("integrity checked") &&
                installation.Managed.InstalledVersion is null && installation.ManualPath().Length == 0,
                "Staging changed the active Viewer");
            Press(dialog.UseManagedButton);
            Require(Host(dialog).SaveButton.IsEnabled && dialog.Feedback.Text.Contains("Save to activate") &&
                installation.Managed.InstalledVersion is null && installation.ManualPath().Length == 0,
                "Use managed changed the active Viewer before Save");
        }

        try
        {
            shell.Preferences.SetTheme(ShellViewModel.LightTheme);
            Modal(dialog =>
            {
                Require(transport.Requests == 0 && installation.Managed.InstalledVersion is null &&
                    !dialog.DownloadButton.IsEnabled && !dialog.UseManagedButton.IsEnabled && !dialog.RemoveManagedButton.IsEnabled &&
                    dialog.CheckReleaseButton.Focusable && dialog.CheckReleaseButton.IsTabStop &&
                    dialog.Feedback.FontWeight == FontWeights.Normal && dialog.BrowseButton.FontWeight == FontWeights.Normal &&
                    Host(dialog).CloseButton.IsCancel && Host(dialog).SaveButton.IsDefault,
                    "Opening settings started a download or enabled unavailable operations");
                CheckRelease(dialog);
                screenshots.Capture(Host(dialog).Root,"28-managed-release-light.png",SmokeScreenshots.Kind.Settings);
                if (!hasFixture) return;

                gate.Hold = true;
                Press(dialog.DownloadButton);
                Wait(() => gate.Entered,"Synthetic transfer did not reach download");
                Require(dialog.OperationPanel.IsVisible && dialog.CancelOperationButton.IsEnabled &&
                    dialog.CancelOperationButton.Focusable && !Host(dialog).SaveButton.IsEnabled && !dialog.BrowseButton.IsEnabled,
                    "Download controls did not expose a cancelable operation");
                Press(dialog.CancelOperationButton);
                Wait(() => dialog.DownloadButton.IsEnabled,"Canceled download did not become retryable");
                gate.Hold = false;
                Require(installation.Managed.InstalledVersion is null && installation.ManualPath().Length == 0 &&
                    dialog.ManagedFeedback.Text.Contains("canceled"),"Cancel changed current installation");

                Stage(dialog);
                var originalMetadata = transport.DirectoryHtml;
                transport.DirectoryHtml = originalMetadata.Replace("43173c3cfd18e9007cb367c7404a3d69dc70c4d9",new string('a',40));
                CheckRelease(dialog);
                Require(!dialog.UseManagedButton.IsEnabled && !Host(dialog).SaveButton.IsEnabled,
                    "same-version changed checksum invalidates the staged selection");
                transport.DirectoryHtml = originalMetadata;
                CheckRelease(dialog);
                Stage(dialog);
                var settings = Host(dialog);
                settings.GeneralTab.IsSelected = true;
                settings.MinimizeBox.IsChecked = !shell.Preferences.Current.MinimizeToTray;
                Press(settings.SaveButton);
                Require(installation.Managed.InstalledVersion is null && installation.ManualPath().Length == 0,
                    "Saving General silently activated the staged Viewer");
                settings.ViewerTab.IsSelected = true;
                Require(settings.SaveButton.IsEnabled && dialog.Feedback.Text.Contains("Save to activate") && installation.Managed.InstalledVersion is null,
                    "Page navigation lost or activated the staged Viewer draft");
                settings.Close(); // explicitly discard the selected, verified but unactivated version
            });
            Require(installation.Managed.InstalledVersion is null && installation.ManualPath().Length == 0,
                "Cancel before activation changed the saved selection");

            if (hasFixture)
            {
                Modal(dialog =>
                {
                    CheckRelease(dialog);
                    Stage(dialog);
                    Press(Host(dialog).SaveButton);
                    Require(Host(dialog).IsVisible && !Host(dialog).SaveButton.IsEnabled, "Viewer save closed the window or retained a draft");
                });
                Require(installation.Managed.InstalledVersion?.ToString() == "1.16.2" &&
                    installation.ManualPath() == ViewerInstallation.ManagedSelection,
                    "Explicit Use and Save did not activate the staged Viewer");

                shell.Preferences.SetTheme(ShellViewModel.DarkTheme);
                var requests = transport.Requests;
                Modal(dialog =>
                {
                    Require(transport.Requests == requests && dialog.UseManagedButton.IsEnabled &&
                        dialog.RemoveManagedButton.IsEnabled && dialog.Feedback.Text.Contains("Managed") &&
                        dialog.Location.Text == installation.Managed.InstalledPath,
                        "Restored managed selection or idle controls");
                    screenshots.Capture(Host(dialog).Root,"29-managed-installed-dark.png",SmokeScreenshots.Kind.Settings);
                    Host(dialog).SizeToContent = SizeToContent.Manual;
                    Host(dialog).Width = Host(dialog).MinWidth;
                    Host(dialog).Height = Host(dialog).MinHeight;
                    Sync();
                    Require(dialog.SettingsScroll.ScrollableHeight > 0 &&
                        Host(dialog).SaveButton.IsVisible && Host(dialog).CloseButton.IsVisible &&
                        Host(dialog).SaveButton.TranslatePoint(new Point(0,Host(dialog).SaveButton.ActualHeight),Host(dialog).Root).Y
                            <= Host(dialog).Root.ActualHeight+1,
                        "Compact Viewer settings must keep Save and Cancel reachable");
                    dialog.SettingsScroll.ScrollToEnd();
                    Sync();
                    Require(dialog.RemoveManagedButton.TranslatePoint(new Point(),dialog.SettingsScroll).Y >= -1 &&
                        dialog.RemoveManagedButton.TranslatePoint(new Point(0,dialog.RemoveManagedButton.ActualHeight),dialog.SettingsScroll).Y
                        <= dialog.SettingsScroll.ActualHeight+1,
                        "Compact Viewer settings must allow scrolling to managed controls");
                });

                var managedPath = installation.Managed.InstalledPath!;
                using (var alter = new FileStream(managedPath,FileMode.Append,FileAccess.Write,FileShare.None))
                    alter.WriteByte(42);
                Modal(dialog =>
                {
                    Require(dialog.ManagedStatus.Text.Contains("Damaged") && !dialog.UseManagedButton.IsEnabled,
                        "tampered managed copy must be shown as damaged");
                    Press(dialog.CheckReleaseButton);
                    Wait(() => dialog.CheckReleaseButton.IsEnabled,"Damaged-release check did not finish");
                    Require(!dialog.DownloadButton.IsEnabled && dialog.ManagedFeedback.Text.Contains("Remove"),
                        "corrupt copy needs explicit remove/re-download guidance");
                });
                File.Delete(managedPath);
                Modal(dialog =>
                {
                    Require(dialog.ManagedStatus.Text.Contains("Missing") && !dialog.UseManagedButton.IsEnabled,
                        "missing managed copy must be shown as missing");
                    CheckRelease(dialog);
                    Require(dialog.DownloadButton.IsEnabled,"missing copy must allow same-version repair");
                });
            }

            Console.WriteLine("Managed Viewer UI checks passed: idle, explicit release check" +
                (hasFixture ? ", cancel/retry, staged confirmation, selection and compact layout." : ". Executable fixture unavailable."));
        }
        finally
        {
            shell.Preferences.Save(originalPreferences);
            folder.Delete(recursive:true);
        }
    }

    private static void Require(bool condition,string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
