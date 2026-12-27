using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using VncHarbor.Core;

namespace VncHarbor.App;

/// <summary>Opt-in real TigerVNC integration against the independent CI loopback peer.</summary>
internal static class RealViewerSmoke
{
    public static void Run(MainWindow window, ShellViewModel shell, SmokeScreenshots screenshots)
    {
        string? configured = Environment.GetEnvironmentVariable("VNCHARBOR_TEST_RFB_PORTS");
        if (string.IsNullOrEmpty(configured))
        {
            Console.WriteLine("Real Viewer smoke: loopback fixture not configured.");
            return;
        }
        var ports = configured.Split(',').Select(int.Parse).ToArray();
        Require(ports.Length == 2 && ports.Distinct().Count() == 2 &&
            ports.All(p => p is > 1024 and <= 65535), "Invalid isolated fixture ports.");
        var viewer = Environment.GetEnvironmentVariable("VNCHARBOR_TEST_VIEWER");
        if (string.IsNullOrEmpty(viewer)) throw new InvalidOperationException("Official Viewer fixture required.");

        Console.WriteLine("Real Viewer smoke: starting isolated loopback acceptance.");
        var folder = Directory.CreateTempSubdirectory("VncHarbor-rfb-");
        var diagnostics = new LocalDiagnostics(folder.FullName);
        var vault = new WindowsCredentialStore(diagnostics);
        using var managedTransport = new ManagedViewerSmoke.SyntheticHttp { Bytes = File.ReadAllBytes(viewer) };
        using var managedClient = new HttpClient(managedTransport);
        var installation = new ViewerInstallation(folder.FullName, managedClient, diagnostics);
        var store = new PreviewStore(folder.FullName, diagnostics);
        var launcher = new ViewerLauncher(installation, vault, diagnostics);
        ViewerLauncher? legacyLauncher = null;
        var repo = new JsonConnectionRepository(folder.FullName, vault);
        var processes = new List<(Guid Id, Process Process)>();
        var profiles = new List<ConnectionProfile>();
        ViewerSessions? sessions = null;
        ShellViewModel model = shell;
        bool capture = WindowsPreviewCapture.Supported;
        bool finished = false;
        async Task<ViewerLaunch> Launch(ConnectionProfile profile, CancellationToken token)
        {
            var selectedLauncher = profile.Name == "Loopback B" && legacyLauncher != null ? legacyLauncher : launcher;
            var launch = await selectedLauncher.StartAsync(profile, token);
            if (launch.Process is { } child)
                processes.Add((profile.Id, Process.GetProcessById(child.Id)));
            return launch;
        }
        void Sync()
        {
            window.Dispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
            window.UpdateLayout();
        }
        void Wait(Func<bool> ready, string error, int seconds = 12)
        {
            var time = Stopwatch.StartNew();
            do
            {
                Sync();
                if (ready()) return;
                Thread.Sleep(30);
            } while (time.Elapsed.TotalSeconds < seconds);
            foreach (var (id, child) in processes)
                Console.WriteLine($"Fixture Viewer diagnostic: state={sessions?.State(id)}, exited={child.HasExited}");
            var logPath = Path.Combine(folder.FullName, "logs", LocalDiagnostics.FileName);
            if (File.Exists(logPath)) Console.WriteLine(File.ReadAllText(logPath));
            throw new InvalidOperationException(error + " " + model.Notice);
        }
        void Restart()
        {
            sessions?.Dispose();
            sessions = new ViewerSessions(Launch, folder.FullName, store, diagnostics);
            model = new ShellViewModel(new JsonConnectionRepository(folder.FullName, vault), sessions,
                store, installation, diagnostics: diagnostics);
            sessions.Recover(model.Items.Select(x => x.Profile).ToArray());
            window.DataContext = model;
            Sync();
        }
        ConnectionTile Tile(Guid id) => model.Items.Single(x => x.Profile.Id == id);
        Process Child(Guid id) => processes.Last(x => x.Id == id).Process;
        nint DesktopHandle(Guid id)
        {
            var item = processes.LastOrDefault(x => x.Id == id).Process;
            if (item == null || item.HasExited) return 0;
            return new ViewerWindow(item, item.MainModule!.FileName).DesktopHandle();
        }
        bool Desktop(Guid id) => DesktopHandle(id) != 0;
        void Select(Guid id)
        {
            window.ConnectionList.SelectedItem = Tile(id);
            window.ConnectionList.ScrollIntoView(Tile(id));
            Sync();
        }
        void Open(Guid id)
        {
            Select(id);
            var list = window.ConnectionList;
            var row = list.ItemContainerGenerator.ContainerFromItem(list.SelectedItem) as ListBoxItem
                ?? throw new InvalidOperationException("Real fixture row is not realized.");
            list.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
                { RoutedEvent = Control.MouseDoubleClickEvent, Source = row });
        }
        void OpenManual(Guid id)
        {
            Select(id);
            var item = window.ConnectionList.ContextMenu!.Items.OfType<MenuItem>()
                .Single(i => Equals(i.Header, "Connect manually"));
            item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, item));
        }
        ConnectionProfile EditPassword(Guid id, string secret)
        {
            Select(id);
            var prior = Tile(id).Profile;
            Exception? error = null;
            bool visited = false;
            window.Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(() =>
            {
                var dialog = window.OwnedWindows.OfType<ConnectionDialog>().SingleOrDefault();
                try
                {
                    Require(dialog is { IsVisible: true } && dialog.Remember.IsChecked == true,
                        "Saved-credential editor did not open.");
                    visited = true;
                    dialog!.SecretBox.Password = secret;
                    dialog.SaveButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, dialog.SaveButton));
                    Require(!dialog.IsVisible, "Fixture credential replacement failed.");
                }
                catch (Exception ex) { error = ex; }
                finally { if (dialog?.IsVisible == true) dialog.Close(); }
            }));
            var item = window.ConnectionList.ContextMenu!.Items.OfType<MenuItem>()
                .Single(i => Equals(i.Header, "Edit or move…"));
            item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, item));
            if (error != null) throw new InvalidOperationException("Fixture credential editor failed.", error);
            Require(visited, "Credential edit action did not open modal editor.");
            var updated = Tile(id).Profile;
            profiles.Add(updated);
            Require(updated.CredentialId.HasValue && updated.CredentialId != prior.CredentialId &&
                updated.SameAccount(prior), "Password edit did not replace the credential for the same account.");
            return updated;
        }
        string[] LogLines()
        {
            try
            {
                using var stream = new FileStream(Path.Combine(folder.FullName, "logs", LocalDiagnostics.FileName),
                    FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var reader = new StreamReader(stream);
                string text = reader.ReadToEnd();
                // A concurrent append may end in a partial line. Consider
                // only complete records when correlating the new session.
                return text[..(text.LastIndexOf('\n') + 1)].Split('\n', StringSplitOptions.RemoveEmptyEntries);
            }
            catch (IOException) { return []; } // retry a transient access failure
        }
        int ViewerOpenedCount() => LogLines().Count(line => line.Contains(" ViewerOpened ", StringComparison.Ordinal));
        nint FindDialog(Guid id)
        {
            var child = Child(id);
            if (child.HasExited || Desktop(id)) return 0;
            // Locate only a real visible, enabled top-level window belonging to
            // this exact child. Do not use MainWindowHandle (FLTK timer HWNDs
            // can appear there) or assume a localized error/password title.
            var candidates = new List<nint>();
            _ = EnumWindows((handle, _) =>
            {
                GetWindowThreadProcessId(handle, out uint pid);
                if (pid == (uint)child.Id && IsWindowVisible(handle) && IsWindowEnabled(handle) &&
                    GetWindowRect(handle, out var rect) && rect.Right - rect.Left > 24 && rect.Bottom - rect.Top > 24)
                    candidates.Add(handle);
                return true;
            }, 0);
            return candidates.Count == 1 ? candidates[0] : 0;
        }
        void WaitForUnauthenticatedAttempt(Guid id, int beforeOpenCount, int expectedProcesses, Action verifyRetained)
        {
            Wait(() => processes.Count == expectedProcesses && !Child(id).HasExited &&
                sessions!.State(id) == ViewerState.Open && FindDialog(id) != 0,
                "Actual unauthenticated Viewer dialog did not become visible.");
            // Observe the production capture loop rejecting the dialog after
            // its initial wait, not just before it has had a chance to capture.
            // B remains open, so scope this assertion to A's new session.
            string? session = null;
            Wait(() =>
            {
                var lines = LogLines();
                var opened = lines.Where(line => line.Contains(" ViewerOpened ", StringComparison.Ordinal)).ToArray();
                if (opened.Length != beforeOpenCount + 1) return false;
                session = opened[^1].Split(' ').Single(value => value.StartsWith("session=", StringComparison.Ordinal));
                return lines.Any(line => line.Contains(" Preview ", StringComparison.Ordinal) &&
                    line.Contains(" " + session + " ", StringComparison.Ordinal) &&
                    line.Contains(" stage=Window ", StringComparison.Ordinal) &&
                    !line.Contains(" status=Ready ", StringComparison.Ordinal) &&
                    !line.Contains(" visible=0 ", StringComparison.Ordinal));
            }, "Unauthenticated Viewer did not reach the production window-capture rejection boundary.", 16);
            Require(FindDialog(id) != 0 && DesktopHandle(id) == 0,
                "Authentication/error dialog was replaced by a capture-eligible desktop.");
            verifyRetained();
            var dialog = FindDialog(id);
            GetWindowThreadProcessId(dialog, out uint owner);
            Require(dialog != 0 && owner == (uint)Child(id).Id && PostMessage(dialog, 0x0010, 0, 0),
                "Could not cancel the actual unauthenticated Viewer dialog.");
            Wait(() => Child(id).HasExited && sessions!.State(id) == ViewerState.Closed,
                "Canceled unauthenticated Viewer did not close and release its connection.");
            var closedLog = LogLines();
            Require(session != null && closedLog.Any(line => line.Contains(" ViewerClosed ", StringComparison.Ordinal) &&
                line.Contains(" " + session + " ", StringComparison.Ordinal)) &&
                !closedLog.Any(line => line.Contains(" Preview ", StringComparison.Ordinal) &&
                    line.Contains(" " + session + " ", StringComparison.Ordinal) &&
                    line.Contains(" status=Saved ", StringComparison.Ordinal)),
                "Unauthenticated Viewer did not record closure or emitted a successful preview capture.");
            verifyRetained();
        }
        void Close(Guid id)
        {
            // Process.MainWindowHandle can pick the visible FLTK timer. Close
            // the confirmed desktop HWND, as a user would via its close button.
            var desktop = DesktopHandle(id);
            Require(desktop != 0 && PostMessage(desktop, 0x0010, 0, 0), "Could not close the real Viewer desktop.");
            Wait(() => Child(id).HasExited && sessions!.State(id) == ViewerState.Closed, "Viewer did not close and release connection.");
        }
        void Delete(Guid id, bool confirm)
        {
            Select(id);
            int calls = 0;
            window.ConfirmOverride = _ => { calls++; return confirm; };
            var item = window.ConnectionList.ContextMenu!.Items.OfType<MenuItem>()
                .Single(i => Equals(i.Header, "Delete connection…"));
            item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, item));
            Sync();
            Require(calls == 1, "Closed connection deletion did not request confirmation.");
        }

        try
        {
            var managedRelease = Task.Run(() => installation.Managed.CheckAsync()).GetAwaiter().GetResult();
            var managedPath = Task.Run(() => installation.Managed.InstallAsync(managedRelease)).GetAwaiter().GetResult();
            installation.Managed.Activate(managedRelease);
            installation.Save(ViewerInstallation.ManagedSelection);
            using (var image = installation.Resolve(ViewerInstallation.ManagedSelection))
                Require(image?.SupportsAutomaticPassword == true, "Official automatic-auth fixture not recognized.");
            string? legacy = Environment.GetEnvironmentVariable("VNCHARBOR_TEST_LEGACY_VIEWER");
            if (!string.IsNullOrEmpty(legacy))
            {
                var legacyInstallation = new ViewerInstallation(Path.Combine(folder.FullName, "legacy-viewer"), diagnostics: diagnostics);
                legacyInstallation.Save(legacy);
                using var legacyImage = legacyInstallation.Resolve(legacy);
                Require(legacyImage?.SupportsAutomaticPassword == true &&
                    legacyImage.ParsedVersion is { Major: 1, Minor: 13, Build: 1 },
                    "Official minimum-version Viewer fixture not recognized.");
                legacyLauncher = new ViewerLauncher(legacyInstallation, vault, diagnostics);
                Console.WriteLine("Real Viewer smoke: B uses official legacy 1.13.1 Viewer.");
            }
            else Console.WriteLine("Real Viewer smoke: legacy 1.13.1 fixture unavailable; B uses primary Viewer.");
            window.Width = 1070; window.Height = 680;
            shell.Preferences.SetTheme(ShellViewModel.LightTheme);
            Restart();
            Require(model.IsEmpty && model.CanRemember, "Fresh isolated connection catalogue failed.");
            // Use the actual modal editor and production repository/vault;
            // the test peer credentials are fixed, synthetic and loopback-only.
            for (int i = 0; i < 2; i++)
            {
                string name = i == 0 ? "Loopback A" : "Loopback B";
                int port = ports[i];
                string secret = i == 0 ? "SmokeA12" : "SmokeB34";
                Exception? error = null;
                bool visited = false;
                window.Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(() =>
                {
                    var d = window.OwnedWindows.OfType<ConnectionDialog>().SingleOrDefault();
                    try
                    {
                        Require(d is { IsVisible: true } && d.Remember.IsChecked == false, "New real fixture editor did not open.");
                        visited = true;
                        d!.NameBox.Text = name;
                        d.HostBox.Text = "127.0.0.1";
                        d.PortBox.Text = port.ToString(System.Globalization.CultureInfo.InvariantCulture);
                        d.Remember.IsChecked = true;
                        d.SecretBox.Password = secret;
                        d.SaveButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, d.SaveButton));
                        Require(!d.IsVisible, "Real credential/catalogue editor save failed.");
                    }
                    catch (Exception ex) { error = ex; }
                    finally { if (d?.IsVisible == true) d.Close(); }
                }));
                window.NewButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, window.NewButton));
                if (error != null) throw new InvalidOperationException("Real fixture editor failed.", error);
                Require(visited, "New action did not open modal editor.");
                profiles.Add(model.Items.Single(x => x.Name == name).Profile);
            }
            var a = profiles[0]; var b = profiles[1];
            Open(a.Id);
            Wait(() => Desktop(a.Id) && sessions!.State(a.Id) == ViewerState.Open, "A did not reach an authenticated desktop.");
            Open(b.Id);
            Wait(() => Desktop(b.Id) && sessions!.State(b.Id) == ViewerState.Open, "B did not reach an authenticated desktop.");
            Require(processes.Count == 2 && Child(a.Id).Id != Child(b.Id).Id, "Each endpoint needs its own Viewer.");
            bool removalBlocked = false, fallbackAttempted = false;
            try { installation.Managed.Remove(() => fallbackAttempted = true); }
            catch (InvalidOperationException ex) when (ex.Message.Contains("Close all managed", StringComparison.Ordinal))
            { removalBlocked = true; }
            Require(removalBlocked && !fallbackAttempted && File.Exists(managedPath) &&
                installation.ManualPath() == ViewerInstallation.ManagedSelection &&
                !Child(a.Id).HasExited && !Child(b.Id).HasExited, "Live managed Viewer removal must not delete, switch or interrupt either session.");
            Console.WriteLine("Real Viewer smoke: live managed executable removal blocked before selection change.");
            Open(a.Id); Sync();
            Require(processes.Count == 2 && sessions!.State(a.Id) == ViewerState.Open,
                "Already-open real Viewer started twice.");

            if (capture)
            {
                Wait(() => IsColor(store.Load(a), FixtureColor.Red) && IsColor(store.Load(b), FixtureColor.Blue), "Real Viewer WGC did not capture distinct remote colors.", 32);
                Require(Tile(a.Id).PreviewImage != null && Tile(b.Id).PreviewImage != null,
                    "Real preview images did not reach the two cards.");
                // Only the app-rendered manager with two known synthetic, loopback
                // desktops is eligible for a screenshot. Nothing in the user's catalogue is used.
                screenshots.Capture(window.Shell, "32-real-loopback.png");
                Console.WriteLine("Real Viewer smoke: WGC captured distinct authenticated desktops.");

                // B is an actual larger, static desktop (the peer holds incremental
                // requests). Verify a nonforeground window, minimize/restore, and a
                // changed native window size without relying on a new remote frame.
                var bWindow = DesktopHandle(b.Id);
                Bounds beforeBounds = default;
                Require(bWindow != 0 && GetWindowRect(bWindow, out beforeBounds),
                    "Static Viewer did not expose real window geometry.");
                Require(ShowWindowAsync(bWindow, 6), "Could not minimize static Viewer.");
                Wait(() => IsIconic(bWindow), "Static Viewer did not minimize.");
                var retainedTime = store.Load(b)?.CapturedAt ?? throw new InvalidOperationException("Static preview missing before restore.");
                Require(IsColor(store.Load(b), FixtureColor.Blue) && DesktopHandle(b.Id) == 0,
                    "Minimized Viewer lost the last valid preview or was admitted for capture.");
                Require(ShowWindowAsync(bWindow, 9), "Could not restore static Viewer.");
                Wait(() => !IsIconic(bWindow) && DesktopHandle(b.Id) == bWindow, "Static Viewer did not restore.");
                Require(SetWindowPos(bWindow, 0, 0, 0, 560, 390, 0x0016), "Could not resize static Viewer.");
                Wait(() => GetWindowRect(bWindow, out var afterBounds) &&
                    (afterBounds.Right - afterBounds.Left != beforeBounds.Right - beforeBounds.Left ||
                     afterBounds.Bottom - afterBounds.Top != beforeBounds.Bottom - beforeBounds.Top),
                    "Static Viewer window size did not change.");
                Wait(() => store.Load(b) is { } refreshed && refreshed.CapturedAt > retainedTime && IsColor(refreshed, FixtureColor.Blue),
                    "Static Viewer did not update after restore and resize.", 36);
                Console.WriteLine("Real Viewer smoke: static larger desktop, retained minimized image, restore and resize passed.");
            }
            else Console.WriteLine("Real Viewer smoke: WGC unavailable in this desktop environment.");

            Close(a.Id);
            Require(!Child(b.Id).HasExited && sessions!.State(b.Id) == ViewerState.Open,
                "Closing A interrupted B.");
            Restart(); // actual persistence / session recovery through production classes
            Wait(() => sessions!.State(b.Id) == ViewerState.Open && Tile(b.Id).IsOpen,
                "Existing real Viewer was not recovered.");
            Require(processes.Count == 2 && Tile(a.Id).Session == ViewerState.Closed,
                "Manager recovery launched or misidentified a Viewer.");
            if (capture)
                Require(IsColor(store.Load(a), FixtureColor.Red) && Tile(a.Id).PreviewImage != null,
                    "Closed preview was not retained through manager recovery.");
            var previous = store.Load(a);
            string imageFile = Path.Combine(folder.FullName, "previews", a.Id.ToString("N") + ".preview");
            var retainedBytes = capture ? File.ReadAllBytes(imageFile) : null;
            if (capture) Require(previous is not null && IsColor(previous, FixtureColor.Red), "Prior authenticated preview missing.");

            void VerifyRetained()
            {
                Require(!Child(b.Id).HasExited && sessions!.State(b.Id) == ViewerState.Open,
                    "Authentication failure/cancel on A interrupted B.");
                if (!capture)
                {
                    Require(store.Load(a) == null && Tile(a.Id).PreviewImage == null,
                        "Unauthenticated window created a preview when WGC was unavailable.");
                    return;
                }
                var snapshot = store.Load(a);
                Require(snapshot != null && previous != null && snapshot.CapturedAt == previous.CapturedAt &&
                    snapshot.Png.AsSpan().SequenceEqual(previous.Png) &&
                    File.ReadAllBytes(imageFile).AsSpan().SequenceEqual(retainedBytes!) &&
                    Tile(a.Id).PreviewTime == previous.CapturedAt && Tile(a.Id).PreviewImage != null,
                    "Wrong-password or unauthenticated Viewer modified the previous valid preview.");
            }

            // Replace the saved credential through the real editor, then
            // reconnect via the usual double click. The independent RFB peer
            // must reject the password and send no framebuffer.
            a = EditPassword(a.Id, "WrongA12");
            VerifyRetained();
            int openCount = ViewerOpenedCount();
            Open(a.Id);
            WaitForUnauthenticatedAttempt(a.Id, openCount, 3, VerifyRetained);

            // Restore the correct saved password. A deliberate manual connect
            // must bypass it and prompt instead; closing the prompt aborts the
            // challenge. The peer separately observes that no response arrived.
            a = EditPassword(a.Id, "SmokeA12");
            VerifyRetained();
            var restoredCredential = a.CredentialId;
            openCount = ViewerOpenedCount();
            OpenManual(a.Id);
            WaitForUnauthenticatedAttempt(a.Id, openCount, 4, VerifyRetained);
            using (var retained = vault.ReadPassword(a))
                Require(Tile(a.Id).Profile.CredentialId == restoredCredential && retained is { Length: 8 },
                    "Canceling manual authentication removed the saved credential.");

            // The next ordinary double click uses the restored saved password.
            // The peer's second authenticated A session is green instead of
            // red, so a stale persisted thumbnail cannot satisfy acceptance.
            Open(a.Id);
            Wait(() => processes.Count == 5 && Desktop(a.Id) && sessions!.State(a.Id) == ViewerState.Open,
                "Viewer did not reconnect after the rejected/canceled attempts.");
            if (capture)
            {
                Wait(() => store.Load(a) is { } snapshot && previous != null &&
                    snapshot.CapturedAt > previous.CapturedAt && IsColor(snapshot, FixtureColor.Green),
                    "Successful retry did not capture the new authenticated framebuffer.", 32);
                Sync();
                Require(!File.ReadAllBytes(imageFile).AsSpan().SequenceEqual(retainedBytes!) &&
                    Tile(a.Id).PreviewTime is { } updatedTime && updatedTime > previous!.CapturedAt &&
                    Tile(a.Id).PreviewImage != null &&
                    IsColor(store.Load(b), FixtureColor.Blue), "Recovered preview did not update only the authenticated A card.");
                Console.WriteLine("Real Viewer smoke: unauthenticated windows preserved prior preview bytes; retry captured changed framebuffer.");
            }
            else
            {
                Thread.Sleep(1000); Sync(); // allow independent framebuffer exchange to finish
                Console.WriteLine("Real Viewer smoke: unauthenticated preview retention not exercised (WGC unavailable).");
            }
            Console.WriteLine("Real Viewer smoke: authentication rejection, manual cancellation and successful retry passed.");
            Close(a.Id);
            Close(b.Id);
            Delete(a.Id, false);
            Require(model.Items.Count == 2 && (!capture || IsColor(store.Load(a), FixtureColor.Green)), "Cancelled delete changed state.");
            Delete(a.Id, true);
            Wait(() => model.Items.Count == 1, "Confirmed delete failed.");
            using (var removed = vault.ReadPassword(a))
            using (var retained = vault.ReadPassword(b))
                Require(removed == null && retained is { Length: 8 } && store.Load(a) == null &&
                    !File.Exists(Path.Combine(folder.FullName, "previews", a.Id.ToString("N") + ".preview")),
                    "Delete did not clean only the selected credential/preview.");
            Delete(b.Id, true);
            Wait(() => model.Items.Count == 0, "Second deletion failed.");
            using (var removed = vault.ReadPassword(b))
                Require(removed == null && store.Load(b) == null &&
                    !File.Exists(Path.Combine(folder.FullName, "previews", b.Id.ToString("N") + ".preview")) &&
                    repo.Load().Connections.Count == 0, "Final credential/preview/catalogue cleanup failed.");
            var log = File.ReadAllText(Path.Combine(folder.FullName, "logs", LocalDiagnostics.FileName));
            Require(log.Contains("ViewerOpened") && log.Contains("ViewerClosed") && log.Contains("viewer=1.16.2") &&
                (!capture || log.Contains("status=Saved")),
                "Actual Viewer/preview diagnostic lifecycle was not recorded.");
            if (legacyLauncher != null) Require(log.Contains("viewer=1.13.1"), "Legacy Viewer version missing from diagnostics.");
            foreach (var (kind,status) in new[] { ("ViewerLaunch","Started"),("ViewerLaunch","Succeeded"),
                ("ViewerDiscovery","Succeeded"),("ManagedReleaseCheck","Succeeded"),("ManagedDownload","Succeeded"),
                ("ManagedActivation","Succeeded"),("ManagedRemoval","Blocked"),("ConnectionRead","Succeeded"),
                ("ConnectionWrite","Succeeded"),("CredentialWrite","Succeeded"),("CredentialRead","Succeeded"),
                ("CredentialHandoff","Succeeded"),("CredentialDelete","Succeeded"),("PreviewDelete","Succeeded"),
                ("SessionRecovery","Recovered"),("SessionWrite","Succeeded") })
                Require(log.Split('\n').Any(line => line.Contains(" " + kind + " ") && line.Contains(" status=" + status + " ")),
                    "Missing diagnostic outcome from real Viewer flow: " + kind + "/" + status);
            Require(new[] { "127.0.0.1", "Loopback A", "Loopback B", "SmokeA12", "SmokeB34",
                "WrongA12", "VncHarbor fixture", viewer }.All(secret => !log.Contains(secret, StringComparison.OrdinalIgnoreCase)),
                "Actual Viewer diagnostics disclosed synthetic sensitive payload.");
            Console.WriteLine("Real Viewer smoke: local diagnostics recorded lifecycle and preview status without sensitive fixture fields.");
            finished = true;
            Console.WriteLine("Real Viewer smoke: two loopback VncAuth desktops, reuse, isolated close, recovery, reconnect and deletion passed.");
        }
        finally
        {
            window.ConfirmOverride = null;
            window.DataContext = shell;
            var cleanup = new List<Exception>();
            void Clean(Action action) { try { action(); } catch (Exception ex) { cleanup.Add(ex); } }
            Clean(() => sessions?.Dispose());
            // Only process handles returned by this test's own launcher are
            // touched. Continue cleaning the rest even if one has already exited.
            foreach (var (_, child) in processes)
            {
                Clean(() =>
                {
                    if (!child.HasExited)
                    {
                        try { child.Kill(); } catch (InvalidOperationException) when (child.HasExited) { }
                        if (!child.WaitForExit(5000)) throw new InvalidOperationException("Fixture Viewer cleanup timed out.");
                    }
                });
                child.Dispose();
            }
            // If a dialog failed after committing but before recording its ID,
            // recover the synthetic credentials from the isolated catalogue.
            Clean(() => profiles.AddRange(new JsonConnectionRepository(folder.FullName, vault).Load().Connections));
            foreach (var profile in profiles.Where(x => x.CredentialId.HasValue).DistinctBy(x => (x.Id, x.CredentialId)))
                Clean(() => vault.DeletePassword(profile.Id, profile.CredentialId!.Value));
            Clean(() => folder.Delete(true));
            if (cleanup.Count > 0)
            {
                if (finished) throw new AggregateException("Synthetic fixture cleanup failed.", cleanup);
                Console.Error.WriteLine("Synthetic fixture cleanup encountered an error; preserving the original test failure.");
            }
        }
    }

    // A colored title bar or placeholder cannot satisfy the framebuffer check.
    // Require a substantial fraction of the real captured image to match its peer.
    private enum FixtureColor { Red, Green, Blue }
    private static bool IsColor(PreviewSnapshot? snapshot, FixtureColor color)
    {
        if (snapshot == null || PreviewBitmap.Decode(snapshot.Png) is not { } source) return false;
        var image = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
        var bytes = new byte[image.PixelWidth * image.PixelHeight * 4];
        image.CopyPixels(bytes, image.PixelWidth * 4, 0);
        int count = 0;
        for (int i = 0; i < bytes.Length; i += 4)
        {
            int b = bytes[i], g = bytes[i + 1], r = bytes[i + 2];
            if (color switch
                {
                    FixtureColor.Red => r > 160 && r > b + 75 && r > g + 75,
                    FixtureColor.Green => g > 160 && g > r + 75 && g > b + 75,
                    FixtureColor.Blue => b > 160 && b > r + 75 && b > g + 75,
                    _ => false
                })
                count++;
        }
        return count > image.PixelWidth * image.PixelHeight / 3;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Bounds { public int Left, Top, Right, Bottom; }
    private delegate bool WindowCallback(nint hwnd, nint data);
    [DllImport("user32.dll")] private static extern bool EnumWindows(WindowCallback callback, nint data);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint hwnd, out uint id);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32.dll")] private static extern bool IsWindowEnabled(nint hwnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool PostMessage(nint hwnd, uint message, nint wParam, nint lParam);
    [DllImport("user32.dll")] private static extern bool IsIconic(nint hwnd);
    [DllImport("user32.dll")] private static extern bool ShowWindowAsync(nint hwnd, int command);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(nint hwnd, nint after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint hwnd, out Bounds bounds);

    private static void Require(bool condition, string error)
    {
        if (!condition) throw new InvalidOperationException(error);
    }
}
