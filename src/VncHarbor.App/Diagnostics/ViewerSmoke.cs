using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using VncHarbor.Core;
using VncHarbor.App.Localization;

namespace VncHarbor.App;

// Run from the extracted apphost. The synthetic child never opens a socket or reads a vault.
internal static class ViewerSmoke
{
    private static string Digest(string? value) => value == null ? "absent" :
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    public static void Child(App app, string[] args)
    {
        string? Env(string key) => Environment.GetEnvironmentVariable(key);
        if (Digest(Env("VNC_PASSWORD")) != Env("TEST_PASSWORD_DIGEST") ||
            Digest(Env("VNC_USERNAME")) != Env("TEST_USER_DIGEST") ||
            string.Join(" ", args) != Env("TEST_ARGUMENTS"))
        {
            app.Shutdown(3);
            return;
        }
        var window = new Window { Title = "Synthetic Viewer", Width = 320, Height = 160 };
        app.MainWindow = window;
        window.Show();
    }

    public static void Run(MainWindow window, ShellViewModel shell, SmokeScreenshots screenshots)
    {
        ManagedViewerSmoke.Run();
        ManagedViewerUiSmoke.Run(window, shell, screenshots);
        var folder = Directory.CreateTempSubdirectory("VncHarbor-viewer-");
        var installation = new ViewerInstallation(folder.FullName);
        var vault = new WindowsCredentialStore();
        var repository = new JsonConnectionRepository(folder.FullName, vault);
        var a = new ConnectionProfile(Guid.NewGuid(), "Atlas", "atlas.example", Quality: 9, Compression: 0,
            ViewOnly: true, RememberPassword: true, CredentialId: Guid.NewGuid());
        var b = new ConnectionProfile(Guid.NewGuid(), "Iris", "iris.example", Username: "operator",
            RememberPassword: true, CredentialId: Guid.NewGuid());
        var manual = new ConnectionProfile(Guid.NewGuid(), "Lab", "lab.example", Username: "ignored");
        var seeds = new[] { Guid.NewGuid().ToString("N"), Guid.NewGuid().ToString("N") };
        var exe = Environment.ProcessPath!;
        var children = new List<Process>();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        ConnectionProfile OpenPersisted(Guid id) => new JsonConnectionRepository(folder.FullName, vault).Load().Connections.Single(c => c.Id == id);
        int launches = 0;
        bool missing = false, unsafeOnly = false;
        var profiles = new[] { a, b, manual };
        var services = new ViewerSessions(Launch, folder.FullName);

        async Task<ViewerLaunch> Launch(ConnectionProfile profile, CancellationToken token)
        {
            launches++;
            await gate.Task.WaitAsync(token);
            var index = Array.FindIndex(profiles, p => p.Id == profile.Id);
            var info = new ProcessStartInfo(exe) { UseShellExecute = false };
            info.ArgumentList.Add("--smoke-viewer");
            foreach (var arg in TigerVncArguments.Build(profile)) info.ArgumentList.Add(arg);
            info.Environment["VNC_USERNAME"] = info.Environment["VNC_PASSWORD"] = "inherited";
            var policy = TigerVncArguments.AutomaticSecurityTypes(new Version(1, 16, 2),
                unsafeOnly ? "Plain,TLSPlain" : "Plain,VncAuth,TLSPlain,X509Plain");
            var injected = profile.RememberPassword && !missing && !unsafeOnly;
            info.Environment["TEST_PASSWORD_DIGEST"] = Digest(injected ? seeds[index] : null);
            info.Environment["TEST_USER_DIGEST"] = Digest(injected && index == 1 ? "operator" : null);
            info.Environment["TEST_ARGUMENTS"] = index == 0
                ? "-AutoSelect=0 -QualityLevel=9 -CustomCompressLevel=1 -CompressLevel=0 -ViewOnly=1 atlas.example::5900"
                : index == 1 ? "iris.example::5900" : "lab.example::5900";
            if (injected)
            {
                var expected = info.Environment["TEST_ARGUMENTS"]!;
                var at = expected.LastIndexOf(' ') + 1;
                info.Environment["TEST_ARGUMENTS"] = expected.Insert(at, "-SecurityTypes=VncAuth,X509Plain ");
            }
            var result = ViewerLauncher.StartChild(info, profile, vault, policy);
            children.Add(Process.GetProcessById(result.Process!.Id));
            Require(!info.Environment.ContainsKey("VNC_PASSWORD") && !info.Environment.ContainsKey("VNC_USERNAME"),
                "Child credentials retained by StartInfo");
            return result;
        }

        void Sync()
        {
            window.Dispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
            window.UpdateLayout();
        }
        void Wait(Func<bool> ready, string message)
        {
            var clock = Stopwatch.StartNew();
            do
            {
                Sync();
                if (ready()) return;
                Thread.Sleep(25);
            } while (clock.Elapsed.TotalSeconds < 8);
            throw new InvalidOperationException(message);
        }
        void Shot(FrameworkElement root, string name)
        {
            Sync();
            screenshots.Capture(root,name+".png",ReferenceEquals(root,window.Shell) ? SmokeScreenshots.Kind.Shell : SmokeScreenshots.Kind.Settings);
        }
        void Open(Guid id, bool keyboard = false)
        {
            var list = window.ConnectionList;
            list.SelectedItem = list.Items.Cast<ConnectionTile>().Single(t => t.Profile.Id == id);
            Sync();
            var row = (ListBoxItem)list.ItemContainerGenerator.ContainerFromItem(list.SelectedItem);
            if (keyboard)
            {
                window.Activate();
                Sync();
                row.Focus();
                Sync();
                Require(window.IsActive, "Keyboard Viewer smoke requires active manager.");
                row.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(row)!,
                    Environment.TickCount, Key.Enter) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
            }
            else
                list.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
                    { RoutedEvent = Control.MouseDoubleClickEvent, Source = row });
        }

        try
        {
            var data = repository.Load();
            for (int i = 0; i < 2; ++i)
            {
                using var secret = new SecureString();
                foreach (var c in seeds[i]) secret.AppendChar(c);
                data = data.WithConnection(profiles[i]);
                repository.Save(data, secret);
            }
            repository.Save(data.WithConnection(manual));
            var fake = Path.Combine(folder.FullName, "vncviewer.exe");
            File.Copy(exe, fake);
            installation.Save(fake);
            var real = new ViewerLauncher(installation, vault);
            using var rejected = new ViewerSessions(real.StartAsync);
            var model = new ShellViewModel(repository, rejected, installation: installation);
            window.DataContext = model;
            shell.Preferences.SetTheme(ShellViewModel.LightTheme);
            window.Width = 800;
            window.Height = 570;
            Sync();
            Open(a.Id);
            Wait(() => model.Notice.Contains("not recognized"), "Unverified executable was not rejected");
            Shot(window.Shell, "18-missing-light");
            CheckSettings(window, shell, installation, Sync, Wait, Shot);

            model = new ShellViewModel(repository, services);
            window.DataContext = model;
            window.Adapt(window.Shell.ActualWidth);
            Sync();
            var tileA = model.Items.Single(t => t.Profile.Id == a.Id);
            var tileManual = model.Items.Single(t => t.Profile.Id == manual.Id);
            window.ConnectionList.SelectedItem = tileManual;
            Sync();
            shell.Preferences.SetTheme(ShellViewModel.LightTheme);
            window.Width = 1070; window.Height = 680; Sync();
            // The same popup is reused across connection types and should close on a changed target.
            using (var closed = ConnectionMenuSmoke.Open(window, tileA, rightClick: true))
            {
                closed.Check(preview: false);
                closed.Capture(screenshots, "menu-closed-en-light.png");
                closed.CaptureCompositedIfAvailable(screenshots, "menu-closed-en-light-native.png");
                // The actual menu is still open while the viewer changes to Starting.
                _ = model.OpenAsync(tileA.Profile);
                closed.Sync();
                closed.Check(preview: false);
                closed.Capture(screenshots, "menu-starting-en-light.png");
            }
            Open(a.Id);
            Require(launches == 1 && model.Selected is { Session: ViewerState.Starting } selectedStarting && selectedStarting.State == Loc.Get("Main_Starting"), "Starting double click was not suppressed");
            shell.Preferences.SetTheme(ShellViewModel.DarkTheme);
            Shot(window.Shell, "21-starting-dark");
            shell.Preferences.SetTheme(ShellViewModel.LightTheme);
            using (var starting = ConnectionMenuSmoke.Open(window, tileA))
            {
                starting.Check(preview: false);
                // Deliberately bypass disabled UI to exercise the underlying deletion guard too.
                var delete = starting.Item("DeleteItem");
                delete.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, delete));
            }
            Require(model.Items.Any(t => t.Profile.Id == a.Id) && model.Notice.Contains("Close the TigerVNC Viewer") &&
                services.State(a.Id) == ViewerState.Starting, "Starting connection deletion protection");
            model.BeginBatch();model.ToggleBatch(a.Id);model.ToggleBatch(manual.Id);Sync();
            window.BatchActionsButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,window.BatchActionsButton));Sync();
            Require(window.BatchMenu.IsOpen && !window.BatchDeleteItem.IsEnabled && !model.CanDeleteBatch &&
                !string.IsNullOrWhiteSpace(model.BatchDeleteReason) && Equals(window.BatchDeleteItem.ToolTip,model.BatchDeleteReason),"Starting selected Viewer did not disable whole batch deletion.");
            screenshots.Capture(window.BatchMenu,"batch-actions-starting-disabled-en-light.png",SmokeScreenshots.Kind.Menu);
            window.BatchMenu.IsOpen=false;model.ExitBatch();Sync();
            model.DismissNotice.Execute(null);
            gate.SetResult();
            Wait(() => services.State(a.Id) == ViewerState.Open, "Password-only Viewer did not open");
            var first = children.Single();
            model.BeginBatch();model.ToggleBatch(a.Id);model.ToggleBatch(manual.Id);Sync();
            window.Activate();Sync();
            window.BatchActionsButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,window.BatchActionsButton));Sync();
            Require(window.BatchMenu.IsOpen && !window.BatchDeleteItem.IsEnabled && !model.CanDeleteBatch &&
                !string.IsNullOrWhiteSpace(model.BatchDeleteReason) && Equals(window.BatchDeleteItem.ToolTip,model.BatchDeleteReason),"Open selected Viewer did not disable whole batch deletion.");
            int blockedConfirm=0;var originalConfirm=window.ConfirmOverride;
            window.ConfirmOverride=_=>{blockedConfirm++;return true;};
            try
            {
                window.BatchMenu.IsOpen=false;
                window.BatchDeleteItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent,window.BatchDeleteItem));Sync();
                Require(blockedConfirm==0 && model.Items.Count==profiles.Length && !first.HasExited &&
                    OpenPersisted(a.Id).CredentialId==a.CredentialId && OpenPersisted(manual.Id).Id==manual.Id,
                    "Disabled batch Delete bypassed guard or removed a closed subset.");
            }
            finally {window.ConfirmOverride=originalConfirm;model.ExitBatch();Sync();}
            window.Activate();
            using (var opened = ConnectionMenuSmoke.Open(window, tileA))
            {
                opened.Check(preview: false);
                opened.Capture(screenshots, "menu-open-en-light.png");
                var delayed = opened.Item("CopyAddressItem");
                window.ConnectionList.SelectedItem = tileManual;
                opened.Sync();
                Require(!opened.IsOpen, "Changing selection left a context menu pointed at an old row.");
                string? wrongTarget = null;
                window.CopyAddressOverride = value => wrongTarget = value;
                try { delayed.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, delayed)); }
                finally { window.CopyAddressOverride = null; }
                Require(wrongTarget is null && ReferenceEquals(model.Selected, tileManual),
                    "A delayed leaf click was applied to a replacement selection.");
            }
            using (var unsaved = ConnectionMenuSmoke.Open(window, tileManual))
            {
                unsaved.Check(preview: false);
            }
            shell.Preferences.SetTheme(ShellViewModel.DarkTheme);
            window.Width = 800; window.Height = 570; Sync();
            Loc.Apply(LanguagePreference.SimplifiedChinese);
            model.ChangeView.Execute(ShellViewModel.ListMode); Sync();
            using (var chinese = ConnectionMenuSmoke.Open(window, tileManual, rightClick: true))
            {
                chinese.Check(preview: false);
                chinese.Capture(screenshots, "menu-closed-zh-dark.png");
            }
            ConnectionMenuSmoke.CheckDetachedDpi(model, tileManual);
            Loc.Apply(LanguagePreference.English);
            model.ChangeView.Execute(ShellViewModel.CardMode); Sync();
            // Keyboard Delete must share the active-session guard and never ask confirmation.
            var activeTile = model.Items.Single(t => t.Profile.Id == a.Id);
            window.Activate();
            window.ConnectionList.ScrollIntoView(activeTile);
            Sync();
            var activeRow = (ListBoxItem)window.ConnectionList.ItemContainerGenerator.ContainerFromItem(activeTile);
            var previousConfirm = window.ConfirmOverride;
            int deletionPrompts = 0;
            window.ConfirmOverride = _ => { deletionPrompts++; return false; };
            try
            {
                Require(window.RouteShortcut(Key.Delete, ModifierKeys.None, activeRow),
                    "Active connection Delete was not routed to its single-row guard.");
                Sync();
                Require(model.Items.Any(t => t.Profile.Id == a.Id && t.Profile.CredentialId == a.CredentialId) &&
                    !first.HasExited && model.Notice.Contains("Close the TigerVNC Viewer") &&
                    services.State(a.Id) == ViewerState.Open && deletionPrompts == 0,
                    "Keyboard Delete bypassed active connection protection.");
            }
            finally { window.ConfirmOverride = previousConfirm; }
            model.DismissNotice.Execute(null);
            first.Refresh();
            var hwnd = first.MainWindowHandle;
            Require(hwnd != 0 && first.MainWindowTitle == "Synthetic Viewer", "Wrong Viewer window");
            ShowWindowAsync(hwnd, 6);
            Wait(() => IsIconic(hwnd), "Minimize failed");
            window.Activate();
            using (var activateMenu = ConnectionMenuSmoke.Open(window, model.Items.Single(t => t.Profile.Id == a.Id)))
            {
                activateMenu.Check(preview: false);
                activateMenu.Invoke("OpenItem");
            }
            Wait(() => !IsIconic(hwnd), "Existing Viewer was not restored");
            Require(launches == 1, "Restore created a second Viewer");
            var foreground = GetForegroundWindow() == hwnd;
            Require(foreground || model.Notice.Contains("taskbar"), "Activation denied without feedback");
            Console.WriteLine($"Viewer restored. Foreground granted by Windows: {foreground}.");

            model.ChangeView.Execute(ShellViewModel.ListMode);
            Open(b.Id, keyboard: true);
            Wait(() => services.State(b.Id) == ViewerState.Open, "Username/password Viewer did not open");
            Require(model.Selected?.Profile.Id == b.Id && model.Items.First().Profile.Id == b.Id, "Recent sort lost selection");
            Open(manual.Id);
            Wait(() => services.State(manual.Id) == ViewerState.Open, "Manual mode inherited credentials");
            Require(model.Items.All(t => t.IsOpen && t.Profile.LastConnected != null), "Live state lost across sort");
            var second = children[1];
            second.CloseMainWindow();
            Wait(() => services.State(b.Id) == ViewerState.Closed, "Close did not release session");
            // One-shot manual authentication does not change the saved profile or vault.
            var saved = model.Items.Single(t => t.Profile.Id == b.Id).Profile;
            using (var manualMenu = ConnectionMenuSmoke.Open(window, model.Items.Single(t => t.Profile.Id == b.Id)))
            {
                manualMenu.Check(preview: false);
                manualMenu.Invoke("ManualConnectItem");
            }
            Wait(() => services.State(b.Id) == ViewerState.Open, "One-shot manual Viewer did not open");
            var manualChild = children.Last();
            using (var retained = vault.ReadPassword(saved))
                Require(retained is { Length: > 0 }, "One-shot manual connection cleared the vault");
            var retainedProfile = OpenPersisted(b.Id);
            Require(retainedProfile.RememberPassword && retainedProfile.CredentialId == b.CredentialId,
                "One-shot manual connection changed the saved credential reference");
            manualChild.CloseMainWindow();
            Wait(() => services.State(b.Id) == ViewerState.Closed, "Manual close did not release session");

            // An all-unsafe configured list must not expose credentials to the child.
            unsafeOnly = true;
            Open(b.Id);
            Wait(() => services.State(b.Id) == ViewerState.Open, "Unsafe security preference fallback did not open");
            Require(model.Notice.Contains("Automatic sign-in is unavailable"), "Unsafe security preference warning missing");
            children.Last().CloseMainWindow();
            Wait(() => services.State(b.Id) == ViewerState.Closed, "Fallback close did not release session");
            unsafeOnly = false;
            vault.DeletePassword(b.Id, b.CredentialId!.Value);
            missing = true;
            Open(b.Id);
            Wait(() => services.State(b.Id) == ViewerState.Open, "Reconnect failed after credential removal");
            Require(model.Notice.Contains(Loc.Get("Main_Fallback")), "Manual fallback not reported");
            Shot(window.Shell, "22-fallback-dark");
            shell.Preferences.SetTheme(ShellViewModel.LightTheme);
            model.ChangeView.Execute(ShellViewModel.CardMode);
            Shot(window.Shell, "23-fallback-light");

            // Simulate a Viewer with no visible window at manager exit (e.g.
            // authentication dialog being replaced or a launching process).
            ShowWindowAsync(hwnd, 0);
            Wait(() => !IsWindowVisible(hwnd), "Viewer hide for recovery test failed");
            services.Dispose();
            services = new ViewerSessions(Launch, folder.FullName);
            Require(!first.HasExited, "Manager closed Viewer");
            var file = Path.Combine(folder.FullName, "sessions.json");
            var tickets = File.ReadAllText(file);
            Require(!seeds.Any(tickets.Contains) && !tickets.Contains(".example"), "Sensitive session metadata");
            services.Recover([a, b, manual], _ => false);
            Require(services.State(a.Id) == ViewerState.Closed, "Recovered untrusted image");
            var unknown = Guid.NewGuid();
            var changed = tickets.Replace(a.Id.ToString(), unknown.ToString());
            Require(tickets != changed, "Missing association for first window");
            File.WriteAllText(file, changed);
            services.Recover([a with { Id = unknown }], p => p == exe);
            Require(services.State(unknown) == ViewerState.Closed, "Recovered unrelated window");
            File.WriteAllText(file, tickets);
            services.Recover([a with { Host = "changed.example" }], p => p == exe);
            Require(services.State(a.Id) == ViewerState.Closed, "Recovered window for mismatched endpoint");
            services.Recover([a, b, manual], p => p == exe);
            Require(services.State(a.Id) == ViewerState.Starting, "Launched Viewer without current HWND was not recovered");
            ShowWindowAsync(hwnd, 5);
            Wait(() => profiles.All(p => services.State(p.Id) == ViewerState.Open), "Window association recovery failed");
            ShowWindowAsync(hwnd, 6);
            Wait(() => IsIconic(hwnd), "Recovered minimize failed");
            services.OpenAsync(a).GetAwaiter().GetResult();
            Wait(() => !IsIconic(hwnd), "Recovered Viewer not activated");
            Require(launches == 6, "Unexpected child count");
            CheckFailures(a, repository);
            CheckOfficial(folder.FullName);
            Console.WriteLine("Viewer checks passed: double click, Enter, A/B isolation, manual, fallback, restore, close, reconnect and recovery.");
        }
        finally
        {
            window.DataContext = shell;
            services.Dispose();
            foreach (var child in children)
            {
                if (!child.HasExited && (!child.CloseMainWindow() || !child.WaitForExit(2000)))
                {
                    child.Kill(entireProcessTree: true);
                    if (!child.WaitForExit(5000)) throw new InvalidOperationException("Synthetic Viewer cleanup timed out.");
                }
                child.Dispose();
            }
            foreach (var profile in new[] { a, b }) vault.DeletePassword(profile.Id, profile.CredentialId!.Value);
            folder.Delete(true);
        }
    }

    private static void CheckSettings(MainWindow window, ShellViewModel shell, ViewerInstallation installation,
        Action sync, Action<Func<bool>, string> wait, Action<FrameworkElement, string> shot)
    {
        var original = installation.ManualPath();
        void Modal(Action<SettingsWindow, ViewerSettingsPage> inspect)
        {
            Exception? failure = null;
            bool visited = false;
            window.Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(() =>
            {
                var settings = window.OwnedWindows.OfType<SettingsWindow>().SingleOrDefault();
                try
                {
                    Require(settings is { IsVisible: true } && settings.GeneralTab.IsSelected, "Gear did not open General settings directly");
                    settings!.ViewerTab.IsSelected = true;
                    wait(() => settings.ViewerPage.BrowseButton.IsEnabled && settings.ViewerPage.ModeBox.IsEnabled, "Settings verification timeout");
                    inspect(settings, settings.ViewerPage);
                    visited = true;
                }
                catch (Exception ex) { failure = ex; }
                finally { if (settings?.IsVisible == true) settings.Close(); }
            }));
            window.AppearanceButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, window.AppearanceButton));
            if (failure != null) throw failure;
            Require(visited, "Settings window was not visited");
        }

        string selected = original;
        Modal((settings, page) =>
        {
            Require(page.Feedback.Text.Contains("not recognized") &&
                page.Location.ActualWidth > 200 && page.BrowseButton.Focusable, "Invalid path UI");
            shot(settings.Root, "19-settings-light");
            shell.Preferences.SetTheme(ShellViewModel.DarkTheme);
            sync();
            shot(settings.Root, "20-settings-dark");
            if (Environment.GetEnvironmentVariable("VNCHARBOR_TEST_VIEWER") is { Length: > 0 } path)
            {
                // Supply the native picker's result to the production selection handler.
                var check = page.CheckAsync(path);
                wait(() => check.IsCompleted, "Manual selection timeout");
                Require(check.IsCompletedSuccessfully && installation.ManualPath() == path &&
                    page.EffectiveStatus.Text.Contains("Manual") && page.Feedback.Text.Length == 0,
                    "Manual selection did not apply immediately");
                selected = path;
                shot(settings.Root, "24-selected-dark");
                shell.Preferences.SetTheme(ShellViewModel.LightTheme);
                shot(settings.Root, "25-selected-light");
                shell.Preferences.SetTheme(ShellViewModel.DarkTheme);
                settings.GeneralTab.IsSelected = true;
                settings.ViewerTab.IsSelected = true;
                sync();
                Require(installation.ManualPath() == path && StringComparer.OrdinalIgnoreCase.Equals(page.Location.Text, path),
                    "Switching pages changed the effective Viewer");
            }
        });
        Require(installation.ManualPath() == selected, "Closing settings changed persisted Viewer selection");

        // Select automatic via the actual mode control, regardless of whether
        // discovery currently finds a Viewer.
        Modal((settings, page) =>
        {
            page.ModeBox.SelectedItem = page.ModeBox.Items.Cast<ComboBoxItem>().Single(i => Equals(i.Tag, "Automatic"));
            wait(() => page.ModeBox.IsEnabled, "Automatic detection timeout");
            Require(installation.ManualPath().Length == 0 && page.EffectiveStatus.Text.Contains("Automatic") &&
                settings.IsVisible, "Automatic mode did not apply immediately");
        });
        Require(installation.ManualPath().Length == 0, "Automatic mode did not clear stale preference");
    }

    private static void CheckFailures(ConnectionProfile profile, JsonConnectionRepository repository)
    {
        int attempts = 0;
        using var failures = new ViewerSessions((_, _) =>
        {
            if (++attempts == 1) throw new OperationCanceledException();
            throw new InvalidOperationException("Internal diagnostic");
        });
        var shell = new ShellViewModel(repository, failures);
        var entry = shell.Items.Single(t => t.Profile.Id == profile.Id);
        shell.OpenAsync(entry.Profile).GetAwaiter().GetResult();
        Require(entry.Session == ViewerState.Closed && entry.State == Loc.Get("Main_Closed") && shell.Notice.Contains("canceled"), "Cancel did not release reservation");
        shell.OpenAsync(entry.Profile).GetAwaiter().GetResult();
        Require(attempts == 2 && entry.State == "Closed" && shell.Notice.Contains("Could not start") &&
            !shell.Notice.Contains("Internal diagnostic"), "Launch failure or unsafe notice");
    }

    private static void CheckOfficial(string directory)
    {
        var path = Environment.GetEnvironmentVariable("VNCHARBOR_TEST_VIEWER");
        if (string.IsNullOrEmpty(path))
        {
            Console.WriteLine("Official Viewer not supplied. Binary checks not run.");
            return;
        }
        using var direct = ViewerInstallation.Find(path) ?? throw new InvalidOperationException("Official Viewer metadata not recognized");
        var installation = new ViewerInstallation(directory);
        installation.Save(path);
        Require(installation.ManualPath() == path, "Manual Viewer path did not persist");
        installation.Save("");
        Require(installation.ManualPath() == "", "Auto-detect did not clear manual preference");
        var shim = Path.Combine(directory, "vncviewer.shim");
        File.WriteAllText(shim, $"path = \"{path}\"\nargs = --ignored");
        using var detected = ViewerInstallation.Detect([(Path.ChangeExtension(shim, ".exe"), "PATH")]);
        Require(detected?.Source == "Scoop" && detected.FileName == direct.FileName && direct.SupportsAutomaticPassword, "Shim target or version capability not recognized");
        var profile = new ConnectionProfile(Guid.NewGuid(), "Test", "::1", Quality: 0, Compression: 9, ViewOnly: false);
        var info = new ProcessStartInfo(direct.FileName) { UseShellExecute = false, WorkingDirectory = Environment.SystemDirectory };
        foreach (var arg in TigerVncArguments.Build(profile).SkipLast(1)) info.ArgumentList.Add(arg);
        // v1.16.2 returns immediately from argument parsing. No address, no network.
        info.ArgumentList.Add($"-SecurityTypes={TigerVncArguments.AutomaticSecurityTypes(direct.ParsedVersion, "Plain,VncAuth,TLSPlain,X509Plain")}");
        info.ArgumentList.Add("--version");
        using var child = ViewerLauncher.StartChild(info, profile, new WindowsCredentialStore()).Process!;
        try { Require(child.WaitForExit(10000) && child.ExitCode == 0, "Official Viewer rejected options or did not exit"); }
        finally
        {
            if (!child.HasExited)
            {
                child.Kill(entireProcessTree: true);
                if (!child.WaitForExit(5000)) throw new InvalidOperationException("Official Viewer option-test cleanup timed out.");
            }
        }
        Console.WriteLine("Official TigerVNC x64 recognized. Scoop resolution and security/advanced parameter parsing with --version passed.");
    }

    private static void Require(bool ok, string error)
    {
        if (!ok) throw new InvalidOperationException(error);
    }

    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32.dll")] private static extern bool IsIconic(nint hwnd);
    [DllImport("user32.dll")] private static extern bool ShowWindowAsync(nint hwnd, int command);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
}
