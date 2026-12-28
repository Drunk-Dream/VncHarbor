using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using VncHarbor.Core;
using VncHarbor.App.Localization;
using System.Globalization;
using System.Windows.Automation;

namespace VncHarbor.App;

/// <summary>Tests the real manager window, persisted setting, tray callbacks and extracted app startup.</summary>
internal static class LifecycleSmoke
{
    public static void Run(MainWindow window, ShellViewModel model, SmokeScreenshots screenshots)
    {
        Require(Loc.Resolve(LanguagePreference.System, CultureInfo.GetCultureInfo("zh-CN")).Name == "zh-CN" &&
            Loc.Resolve(LanguagePreference.System, CultureInfo.GetCultureInfo("zh-Hans")).Name == "zh-CN" &&
            Loc.Resolve(LanguagePreference.System, CultureInfo.GetCultureInfo("zh-TW")).Name == "en-US" &&
            Loc.Resolve(LanguagePreference.System, CultureInfo.GetCultureInfo("fr-FR")).Name == "en-US" &&
            Loc.Resolve(LanguagePreference.English, CultureInfo.GetCultureInfo("zh-CN")).Name == "en-US",
            "System UI language resolution or unsupported-language fallback is incorrect.");
        using var folder = new TemporaryDirectory();
        var settings = new ApplicationSettings(folder.Path);
        var preference = System.IO.Path.Combine(folder.Path, "application.json");
        // Invalid settings must not take effect or be rewritten until saved.
        const string malformed = "{\"minimizeToTray\":true}";
        File.WriteAllText(preference, malformed);
        var diagnostics = new LocalDiagnostics(folder.Path);
        var state = new ApplicationPreferenceState(settings, diagnostics);
        Require(state.Current == new ApplicationPreferences() && state.HasLoadWarning &&
            File.ReadAllText(preference) == malformed, "Invalid settings should retain file and use safe defaults.");
        var repository = new JsonConnectionRepository(folder.Path);
        repository.Load();
        repository.Save(Catalogue.Empty with
        {
            Connections = [
                new(Guid.NewGuid(), "Alpha", "alpha.example", LastConnected: DateTimeOffset.UnixEpoch),
                new(Guid.NewGuid(), "Zulu", "zulu.example", LastConnected: DateTimeOffset.UnixEpoch.AddDays(1))
            ]
        });
        var previousModel = window.DataContext;
        var sortModel = new ShellViewModel(repository, installation: new ViewerInstallation(folder.Path), preferences: state);
        window.DataContext = sortModel;
        using var manager = new ManagerLifecycle(window, state, model.ShowNotice);
        void Sync() => window.Dispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
        static void Press(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, button));
        void Dialog(Action<SettingsWindow> inspect)
        {
            Exception? failure = null;
            bool visited = false;
            window.Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(() =>
            {
                var dialog = window.OwnedWindows.OfType<SettingsWindow>().SingleOrDefault();
                try
                {
                    Require(dialog is { IsVisible: true } && dialog.GeneralTab.IsSelected,
                        "Gear did not directly open General settings.");
                    visited = true;
                    dialog!.UpdateLayout();
                    inspect(dialog);
                }
                catch (Exception ex) { failure = ex; }
                finally { if (dialog?.IsVisible == true) dialog.Close(); }
            }));
            Press(window.AppearanceButton);
            if (failure != null) throw failure;
            Require(visited, "Settings command was not modal.");
        }
        void SelectLanguage(SettingsWindow dialog, LanguagePreference choice) =>
            dialog.LanguageBox.SelectedItem = dialog.LanguageBox.Items.Cast<ComboBoxItem>().Single(i => Equals(i.Tag, choice) || Equals(i.Tag, choice.ToString()));
        void SelectTheme(SettingsWindow dialog, string theme) =>
            dialog.ThemeBox.SelectedItem = dialog.ThemeBox.Items.Cast<ComboBoxItem>().Single(i => Equals(i.Tag, theme));
        try
        {
            state.ApplyTheme();
            Dialog(d =>
            {
                Require(d.MinimizeBox.IsChecked == false && d.MinimizeBox.Focusable && d.ThemeBox.Focusable &&
                    d.ThemeBox.FontWeight == FontWeights.Normal && d.MinimizeBox.FontWeight == FontWeights.Normal &&
                    Equals((d.ThemeBox.SelectedItem as ComboBoxItem)?.Tag, ApplicationPreferences.System),
                    "Missing default General settings or keyboard targets.");
                SelectTheme(d, ApplicationPreferences.Light);
                Sync();
                Require(d.IsVisible && settings.Read() == new ApplicationPreferences(ApplicationPreferences.Light,false) &&
                    state.Current == settings.Read() &&
                    Equals(Application.Current.Resources["ThemeName"], ApplicationPreferences.Light) &&
                    d.ThemeFeedback.Visibility == Visibility.Collapsed,
                    "Selecting theme did not durably apply it in the existing window.");
                screenshots.Capture(d.Root, "30-application-light.png", SmokeScreenshots.Kind.Settings);
                d.MinimizeBox.IsChecked = true;
                Require(manager.MinimizeToTray && settings.Read().MinimizeToTray &&
                    d.TrayHelp.Visibility == Visibility.Visible,
                    "Close behavior was not persisted and applied immediately.");
                SelectTheme(d, ApplicationPreferences.Dark);
                Require(state.Current == new ApplicationPreferences(ApplicationPreferences.Dark,true) &&
                    settings.Read() == state.Current &&
                    Equals(Application.Current.Resources["ThemeName"], ApplicationPreferences.Dark),
                    "Changing theme lost the effective close behavior.");
                d.ViewerTab.IsSelected = true;
                d.GeneralTab.IsSelected = true;
                Sync();
                Require(d.MinimizeBox.IsChecked == true &&
                    Equals((d.ThemeBox.SelectedItem as ComboBoxItem)?.Tag, ApplicationPreferences.Dark) &&
                    Equals(d.GeneralTab.Header,"General") && Equals(d.ViewerTab.Header,"TigerVNC Viewer"),
                    "Page navigation lost applied General preferences or introduced draft indicators.");
                screenshots.Capture(d.Root, "31-application-dark.png", SmokeScreenshots.Kind.Settings);
                d.Close();
                Require(!d.IsVisible, "Normal close did not dismiss Settings.");
            });
            Require(manager.MinimizeToTray && settings.Read() == new ApplicationPreferences(ApplicationPreferences.Dark,true),
                "Closing Settings did not retain already applied preferences.");
            Dialog(d =>
            {
                Require(d.MinimizeBox.IsChecked == true &&
                    Equals((d.ThemeBox.SelectedItem as ComboBoxItem)?.Tag, ApplicationPreferences.Dark),
                    "Reopening Settings did not show applied preferences.");
            });
            window.Close();
            Sync();
            Require(!window.IsVisible && manager.TrayVisible && manager.TrayMenu != null, "Close did not hide manager to native tray.");
            Require(manager.TrayIcon is { } trayIcon && IconSmoke.HasBrandColors(trayIcon), "Native tray does not use the approved app icon.");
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
            // Keep the existing native tray menu while changing language through the real settings selector.
            Dialog(d =>
            {
                SelectLanguage(d, LanguagePreference.SimplifiedChinese);
                Sync();
                Require(settings.Read().Language == LanguagePreference.SimplifiedChinese &&
                    state.Current.Language == LanguagePreference.SimplifiedChinese &&
                    Loc.CurrentCulture.Name == "zh-CN" &&
                    d.IsVisible && d.LanguageFeedback.Visibility == Visibility.Collapsed &&
                    !Equals(d.GeneralTab.Header, "General") &&
                    Loc.Get("App_ProductName") == "VncHarbor" &&
                    menu.Items[0].Text == Loc.Get("Main_TrayOpen") &&
                    menu.Items[2].Text == Loc.Get("Main_TrayExit"),
                    "Language did not durably update open Settings and existing native tray menu; neutral resource fallback missing.");
                Require(window.Language.GetEquivalentCulture().Name == "zh-CN" &&
                    AutomationProperties.GetName(window.NewButton) == Loc.Get("Main_NewConnection"),
                    "Live language did not update main window/accessibility.");
                File.Delete(preference);
                Directory.CreateDirectory(preference);
                try
                {
                    SelectLanguage(d, LanguagePreference.English);
                    Sync();
                    Require(state.Current.Language == LanguagePreference.SimplifiedChinese &&
                        Loc.CurrentCulture.Name == "zh-CN" &&
                        ((d.LanguageBox.SelectedItem as ComboBoxItem)?.Tag?.ToString() == LanguagePreference.SimplifiedChinese.ToString()) &&
                        d.LanguageFeedback.IsVisible && Directory.Exists(preference) && menu.Items[0].Text == Loc.Get("Main_TrayOpen"),
                        "Failed language persistence changed the live language or selection.");
                }
                finally { Directory.Delete(preference); }
                SelectLanguage(d, LanguagePreference.English);
                Sync();
                Require(settings.Read().Language == LanguagePreference.English &&
                    Loc.CurrentCulture.Name == "en-US" && Equals(d.GeneralTab.Header,"General") &&
                    d.LanguageFeedback.Visibility == Visibility.Collapsed &&
                    menu.Items[0].Text == "Open VncHarbor",
                    "Durable retry did not restore English across existing UI.");
                SelectLanguage(d, LanguagePreference.System);
                Sync();
                Require(settings.Read().Language == LanguagePreference.System, "System language preference was not saved.");
                // Remaining baseline lifecycle assertions use English independent of the runner UI language.
                Loc.Apply(LanguagePreference.English); Sync();
            });

            // Exit menu closes a real WPF window even with hide mode selected.
            var other = new Window { Title = "Synthetic lifecycle", Width = 320, Height = 160 };
            using var secondary = new ManagerLifecycle(other, state, _ => { });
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

            // A failed immediate write must roll back both the controls and the live preference.
            File.Delete(preference);
            Directory.CreateDirectory(preference);
            Dialog(d =>
            {
                d.MinimizeBox.IsChecked = false;
                Require(d.IsVisible && d.MinimizeBox.IsChecked == true &&
                    d.CloseFeedback.IsVisible && d.CloseFeedback.Text.Contains("Could not apply") &&
                    d.TrayHelp.IsVisible && manager.MinimizeToTray,
                    "Failed close preference did not restore the prior control value and feedback.");
                SelectTheme(d, ApplicationPreferences.Light);
                Require(d.ThemeFeedback.IsVisible && d.ThemeFeedback.Text.Contains("Could not apply") &&
                    Equals((d.ThemeBox.SelectedItem as ComboBoxItem)?.Tag, ApplicationPreferences.Dark),
                    "Failed theme selection did not restore the prior control value and feedback.");
                Require(state.Current == new ApplicationPreferences(ApplicationPreferences.Dark,true) &&
                    Equals(Application.Current.Resources["ThemeName"],ApplicationPreferences.Dark),
                    "Failed write changed live preferences.");
                // Failure stays contextual across page switches, and an actual
                // successful retry clears only the affected feedback.
                d.ViewerTab.IsSelected = true;
                d.GeneralTab.IsSelected = true;
                Sync();
                Require(d.CloseFeedback.IsVisible && d.ThemeFeedback.IsVisible, "Navigation hid actionable write errors.");
                Directory.Delete(preference);
                d.MinimizeBox.IsChecked = false;
                Require(!manager.MinimizeToTray && settings.Read() == state.Current &&
                    d.CloseFeedback.Visibility == Visibility.Collapsed && d.ThemeFeedback.IsVisible,
                    "Successful retry failed to update close behavior or cleared unrelated failure.");
                SelectTheme(d, ApplicationPreferences.Light);
                Require(d.ThemeFeedback.Visibility == Visibility.Collapsed && state.Current.Theme == ApplicationPreferences.Light,
                    "Successful theme retry failed to clear its contextual error.");
                SelectTheme(d, ApplicationPreferences.Dark);
                Require(settings.Read() == new ApplicationPreferences(ApplicationPreferences.Dark,false),
                    "Explicit exit preference was not persisted after retry.");
            });
            Require(!manager.MinimizeToTray && state.Current.Theme == ApplicationPreferences.Dark &&
                settings.Read() == state.Current && Equals(Application.Current.Resources["ThemeName"],ApplicationPreferences.Dark),
                "Retried preferences were not applied and persisted.");
            CheckSortPreferences(window, sortModel, settings, preference);
        }
        finally
        {
            if (!window.IsVisible) manager.Restore();
            window.DataContext = previousModel;
            model.Preferences.ApplyTheme();
            Loc.Apply(LanguagePreference.English);
        }
        var records = File.ReadAllLines(Path.Combine(diagnostics.LogDirectory, LocalDiagnostics.FileName));
        Require(records.Any(line => line.Contains(" SettingsRead ") && line.Contains(" status=Failed ")) &&
            records.Any(line => line.Contains(" SettingsWrite ") && line.Contains(" status=Failed ")) &&
            records.Any(line => line.Contains(" SettingsWrite ") && line.Contains(" status=Succeeded ")) &&
            records.All(line => !line.Contains(folder.Path, StringComparison.OrdinalIgnoreCase)),
            "Preference persistence failure/recovery diagnostics missing or disclosed data path.");
        CheckProcesses(folder.Path);
        Console.WriteLine("Lifecycle smoke: unified gear settings, language/theme/close/sort immediate application/rollback/restart, real window close/hide/restore, native tray menu callbacks, duplicate launch and release passed.");
    }

    private static void CheckSortPreferences(MainWindow window, ShellViewModel model, ApplicationSettings settings, string preference)
    {
        var menu = window.SortButton.ContextMenu!.Items.OfType<MenuItem>().ToArray();
        void Sync() => window.Dispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
        void Choose(string tag)
        {
            var item = menu.Single(i => Equals(i.Tag, tag));
            // Simulate the checkable item toggle as well as the real click route.
            item.IsChecked = !item.IsChecked;
            item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, item));
            Sync();
        }
        void Check(string tag, string expected, bool checkMenu = true)
        {
            Require(model.Sort == tag && string.Join(",", model.Items.Select(t => t.Name)) == expected &&
                string.Join(",", window.ConnectionList.Items.Cast<ConnectionTile>().Select(t => t.Name)) == expected,
                "Selected sort choice did not match the displayed catalogue order.");
            if (checkMenu)
                Require(menu.All(i => i.IsChecked == Equals(i.Tag, tag)), "Sort menu did not reflect the effective preference.");
        }

        Check(ShellViewModel.RecentSort, "Zulu,Alpha", checkMenu: false);
        Choose(ShellViewModel.NameSort);
        Check(ShellViewModel.NameSort, "Alpha,Zulu");
        Require(settings.Read() == model.Preferences.Current && settings.Read().SortOrder == ShellViewModel.NameSort,
            "Name sort did not persist with the other application preferences.");
        window.ListButton.Command.Execute(window.ListButton.CommandParameter); Sync();
        Check(ShellViewModel.NameSort, "Alpha,Zulu");
        window.CardsButton.Command.Execute(window.CardsButton.CommandParameter); Sync();

        // Force an atomic replacement failure without destroying the valid file.
        var saved = preference + ".saved";
        File.Move(preference, saved);
        Directory.CreateDirectory(preference);
        try
        {
            Choose(ShellViewModel.RecentSort);
            Check(ShellViewModel.NameSort, "Alpha,Zulu");
            Require(model.Notice.Contains(Loc.Get("Main_SortSaveFailed")), "Failed sort write did not report an actionable error.");
        }
        finally
        {
            Directory.Delete(preference);
            File.Move(saved, preference);
        }
        Choose(ShellViewModel.RecentSort);
        Check(ShellViewModel.RecentSort, "Zulu,Alpha");
        Require(settings.Read() == model.Preferences.Current && settings.Read().SortOrder == ShellViewModel.RecentSort &&
            !model.Notice.Contains(Loc.Get("Main_SortSaveFailed")), "Successful retry did not persist Recent or clear its error.");
        // The extracted manager process below must restart using the menu-saved Name value.
        Choose(ShellViewModel.NameSort);
        Require(settings.Read().SortOrder == ShellViewModel.NameSort, "Name preference was not retained for restart.");
    }

    private static void CheckProcesses(string directory)
    {
        var settings = new ApplicationSettings(directory);
        settings.Save(settings.Read() with { Language = LanguagePreference.SimplifiedChinese });
        using (var first = Start(directory))
        {
            try
            {
                Wait(() => MainHandle(first) != 0, "Default manager startup");
                Require(File.ReadAllText(System.IO.Path.Combine(directory,"smoke-theme.txt")) == "Dark/Dark", "Extracted restart did not apply saved dark theme.");
                Require(File.ReadAllText(System.IO.Path.Combine(directory,"smoke-language.txt")) == "SimplifiedChinese/zh-CN", "Extracted restart did not apply saved language.");
                Require(File.ReadAllText(System.IO.Path.Combine(directory,"smoke-sort.txt")) == "Name/Alpha,Zulu",
                    "Extracted restart did not apply the menu-saved Name sort.");
                Require(first.CloseMainWindow() && first.WaitForExit(10000) && first.ExitCode == 0,
                    "Default close did not exit extracted app.");
            }
            finally { Stop(first); }
        }
        settings.Save(new ApplicationPreferences(ApplicationPreferences.System,true));
        using var primary = Start(directory);
        try
        {
            Wait(() => MainHandle(primary) != 0, "Tray manager startup");
            var systemAppearance = ThemePalette.SystemPrefersDark() ? ApplicationPreferences.Dark : ApplicationPreferences.Light;
            Require(File.ReadAllText(System.IO.Path.Combine(directory,"smoke-theme.txt")) == "System/" + systemAppearance,
                "Extracted restart did not apply saved System theme using Windows appearance.");
            Require(File.ReadAllText(System.IO.Path.Combine(directory,"smoke-sort.txt")) == "Recent/Zulu,Alpha",
                "Extracted restart did not apply saved Recent sort.");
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

        public ChildControl(string directory, Dispatcher dispatcher, ManagerLifecycle manager, ShellViewModel model)
        {
            // Record applied resources and catalogue order only for the isolated packaged smoke.
            var preferences = model.Preferences;
            File.WriteAllText(System.IO.Path.Combine(directory,"smoke-theme.txt"),
                preferences.Current.Theme + "/" + Application.Current.Resources["ThemeName"]);
            File.WriteAllText(System.IO.Path.Combine(directory,"smoke-language.txt"), preferences.Current.Language + "/" + Loc.CurrentCulture.Name);
            File.WriteAllText(System.IO.Path.Combine(directory,"smoke-sort.txt"), model.Sort + "/" + string.Join(",", model.Items.Select(t => t.Name)));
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
        // Only processes started by this test are handed to Stop. Include
        // their children and bound teardown so a regression cannot hang CI.
        try { process.Kill(entireProcessTree: true); }
        catch (InvalidOperationException) when (process.HasExited) { }
        Require(process.WaitForExit(10000), "Isolated lifecycle process did not terminate.");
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
