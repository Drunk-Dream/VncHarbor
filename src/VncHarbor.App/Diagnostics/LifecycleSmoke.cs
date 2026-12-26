using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using VncHarbor.Core;

namespace VncHarbor.App;

/// <summary>Tests the real manager window, persisted setting, tray callbacks and extracted app startup.</summary>
internal static class LifecycleSmoke
{
    public static void Run(MainWindow window, ShellViewModel model, SmokeScreenshots screenshots)
    {
        using var folder = new TemporaryDirectory();
        var settings = new ApplicationSettings(folder.Path);
        Require(!settings.ReadMinimizeToTray(), "Default close setting must exit.");
        using var manager = new ManagerLifecycle(window, settings, model.ShowNotice);
        window.Lifecycle = manager;
        void Sync() => window.Dispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
        void Dialog(Action<ApplicationDialog> inspect)
        {
            Exception? failure = null;
            bool visited = false;
            window.Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(() =>
            {
                var dialog = window.OwnedWindows.OfType<ApplicationDialog>().SingleOrDefault();
                try
                {
                    Require(dialog is { IsVisible: true }, "Application settings dialog not open.");
                    visited = true;
                    dialog!.UpdateLayout();
                    inspect(dialog);
                }
                catch (Exception ex) { failure = ex; }
                finally { if (dialog?.IsVisible == true) dialog.Close(); }
            }));
            var menuItem = window.AppearanceButton.ContextMenu!.Items.OfType<MenuItem>()
                .Single(i => Equals(i.Header, "Application…"));
            menuItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, menuItem));
            if (failure != null) throw failure;
            Require(visited, "Application settings command was not modal.");
        }
        try
        {
            model.SelectTheme.Execute(ShellViewModel.LightTheme);
            Dialog(d =>
            {
                Require(d.MinimizeBox.IsChecked == false && d.MinimizeBox.Focusable &&
                    d.SaveButton.IsDefault && d.CancelButton.IsCancel, "Missing close setting default or keyboard target.");
                screenshots.Capture(d.Root, "30-application-light.png", SmokeScreenshots.Kind.Settings);
                d.MinimizeBox.IsChecked = true;
                d.CancelButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, d.CancelButton));
            });
            Require(!manager.MinimizeToTray && !settings.ReadMinimizeToTray(), "Cancel changed preference.");
            model.SelectTheme.Execute(ShellViewModel.DarkTheme);
            Dialog(d =>
            {
                d.MinimizeBox.IsChecked = true;
                d.UpdateLayout();
                screenshots.Capture(d.Root, "31-application-dark.png", SmokeScreenshots.Kind.Settings);
                d.SaveButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, d.SaveButton));
            });
            Require(manager.MinimizeToTray && new ApplicationSettings(folder.Path).ReadMinimizeToTray(), "Save did not persist preference.");
            window.Close();
            Sync();
            Require(!window.IsVisible && manager.TrayVisible && manager.TrayMenu != null, "Close did not hide manager to native tray.");
            var menu = manager.TrayMenu!;
            menu.Items[0].PerformClick();
            Sync();
            Require(window.IsVisible && !manager.TrayVisible, "Open tray command did not restore manager.");
            window.WindowState = WindowState.Minimized;
            Require(manager.Restore() && window.WindowState != WindowState.Minimized, "Minimized manager did not restore.");
            window.Close();
            Sync();
            Require(!window.IsVisible && manager.TrayVisible && ReferenceEquals(menu, manager.TrayMenu), "Repeated hide created another tray.");
            Require(manager.Restore() && !manager.TrayVisible, "Hidden manager did not restore.");

            // Exit menu closes a real WPF window even with hide mode selected.
            var other = new Window { Title = "Synthetic lifecycle", Width = 320, Height = 160 };
            using var secondary = new ManagerLifecycle(other, settings, _ => { });
            bool closed = false;
            other.Closed += (_, _) => closed = true;
            other.Show();
            other.Close();
            Sync();
            Require(secondary.TrayVisible && !closed, "Tray mode unexpectedly closed test window.");
            secondary.TrayMenu!.Items[2].PerformClick();
            Sync();
            Require(closed, "Exit tray command did not really close the window.");
            Require(!secondary.TrayVisible, "Exit retained tray resources.");

            // A failed save must leave the live preference intact.
            var preference = System.IO.Path.Combine(folder.Path, "application.json");
            File.Delete(preference);
            Directory.CreateDirectory(preference);
            Dialog(d =>
            {
                d.MinimizeBox.IsChecked = false;
                d.SaveButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, d.SaveButton));
                Require(d.IsVisible && d.Feedback.Text.Contains("Could not save"), "Failed save silently closed dialog.");
            });
            Require(manager.MinimizeToTray, "Failed save changed live close behavior.");
            Directory.Delete(preference);
            settings.SaveMinimizeToTray(false);
            Require(!new ApplicationSettings(folder.Path).ReadMinimizeToTray(), "Explicit exit preference was not persisted.");
        }
        finally
        {
            if (!window.IsVisible) manager.Restore();
            window.Lifecycle = null;
        }
        CheckProcesses(folder.Path);
        Console.WriteLine("Lifecycle smoke: settings save/cancel/failure, real window close/hide/restore, native tray menu callbacks, duplicate launch and release passed.");
    }

    private static void CheckProcesses(string directory)
    {
        var settings = new ApplicationSettings(directory);
        using (var first = Start(directory))
        {
            try
            {
                Wait(() => MainHandle(first) != 0, "Default manager startup");
                Require(first.CloseMainWindow() && first.WaitForExit(10000) && first.ExitCode == 0,
                    "Default close did not exit extracted app.");
            }
            finally { Stop(first); }
        }
        settings.SaveMinimizeToTray(true);
        using var primary = Start(directory);
        try
        {
            Wait(() => MainHandle(primary) != 0, "Tray manager startup");
            nint hwnd = MainHandle(primary);
            Require(primary.CloseMainWindow(), "Could not request main close.");
            Wait(() => !primary.HasExited && !IsWindowVisible(hwnd), "Main window did not hide in tray mode.");
            using var duplicate = Start(directory);
            try
            {
                Require(duplicate.WaitForExit(10000) && duplicate.ExitCode == 0, "Secondary manager did not exit.");
                Wait(() => !primary.HasExited && IsWindowVisible(hwnd), "Secondary launch did not restore hidden manager.");
            }
            finally { Stop(duplicate); }
            Require(primary.CloseMainWindow(), "Could not request restored manager close.");
            Wait(() => !primary.HasExited && !IsWindowVisible(hwnd), "Restored manager did not hide again.");
            // Signal only the isolated test manager. It invokes the same native
            // tray menu item as a user's Exit click, then exits normally.
            using (var signal = EventWaitHandle.OpenExisting(ExitSignal(directory))) signal.Set();
            Require(primary.WaitForExit(10000) && primary.ExitCode == 0,
                "Native tray Exit did not terminate the extracted manager cleanly.");
        }
        finally { Stop(primary); }
        using var lease = SingleInstance.TryAcquire(directory);
        Require(lease != null, "Manager process did not release catalogue lock.");
    }

    private static string ExitSignal(string directory) =>
        @"Local\VncHarbor.LifecycleSmoke." + System.IO.Path.GetFileName(directory) + ".Exit";

    // Exists only in the isolated --smoke-lifecycle process. Production
    // startup never listens to this signal. The unique temporary directory
    // is created by the parent smoke routine.
    internal sealed class ChildControl : IDisposable
    {
        private readonly EventWaitHandle signal;
        private readonly RegisteredWaitHandle listener;

        public ChildControl(string directory, Dispatcher dispatcher, ManagerLifecycle manager)
        {
            signal = new EventWaitHandle(false, EventResetMode.AutoReset, ExitSignal(directory));
            listener = ThreadPool.RegisterWaitForSingleObject(signal, (_, _) =>
            {
                try
                {
                    dispatcher.BeginInvoke(new Action(() =>
                    {
                        if (manager.TrayVisible)
                            manager.TrayMenu?.Items[2].PerformClick();
                    }));
                }
                catch (InvalidOperationException) { }
            }, null, Timeout.Infinite, executeOnlyOnce: true);
        }

        public void Dispose()
        {
            listener.Unregister(null);
            signal.Dispose();
        }
    }

    private static Process Start(string directory)
    {
        var info = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false };
        info.ArgumentList.Add("--smoke-lifecycle");
        info.ArgumentList.Add(directory);
        return Process.Start(info) ?? throw new InvalidOperationException("Manager test process unavailable.");
    }

    private static nint MainHandle(Process process)
    {
        if (process.HasExited) return 0;
        process.Refresh();
        return process.MainWindowHandle;
    }

    private static void Wait(Func<bool> condition, string error)
    {
        var timer = Stopwatch.StartNew();
        do
        {
            if (condition()) return;
            Thread.Sleep(30);
        } while (timer.Elapsed.TotalSeconds < 8);
        throw new InvalidOperationException(error);
    }

    private static void Stop(Process process)
    {
        if (process.HasExited) return;
        process.Kill();
        process.WaitForExit();
    }

    private static void Require(bool condition, string error)
    {
        if (!condition) throw new InvalidOperationException(error);
    }

    private sealed class TemporaryDirectory : IDisposable
    {
        public string Path { get; } = Directory.CreateTempSubdirectory("VncHarbor-lifecycle-").FullName;
        public void Dispose() => Directory.Delete(Path, true);
    }
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint hwnd);
}
