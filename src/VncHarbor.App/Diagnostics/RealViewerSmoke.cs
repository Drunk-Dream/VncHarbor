using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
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

        var folder = Directory.CreateTempSubdirectory("VncHarbor-rfb-");
        var vault = new WindowsCredentialStore();
        var installation = new ViewerInstallation(folder.FullName);
        var store = new PreviewStore(folder.FullName);
        var launcher = new ViewerLauncher(installation, vault);
        var repo = new JsonConnectionRepository(folder.FullName, vault);
        var processes = new List<(Guid Id, Process Process)>();
        var profiles = new List<ConnectionProfile>();
        ViewerSessions? sessions = null;
        ShellViewModel model = shell;
        bool capture = WindowsPreviewCapture.Supported;
        bool finished = false;
        async Task<ViewerLaunch> Launch(ConnectionProfile profile, CancellationToken token)
        {
            var launch = await launcher.StartAsync(profile, token);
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
                Describe(child, sessions?.State(id));
            throw new InvalidOperationException(error + " " + model.Notice);
        }
        void Restart()
        {
            sessions?.Dispose();
            sessions = new ViewerSessions(Launch, folder.FullName, store);
            model = new ShellViewModel(new JsonConnectionRepository(folder.FullName, vault), sessions,
                store, installation);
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
            installation.Save(viewer);
            using (var image = installation.Resolve(viewer))
                Require(image?.SupportsAutomaticPassword == true, "Official automatic-auth fixture not recognized.");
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
            Open(a.Id); Sync();
            Require(processes.Count == 2 && sessions!.State(a.Id) == ViewerState.Open,
                "Already-open real Viewer started twice.");

            if (capture)
            {
                Wait(() => IsColor(store.Load(a), true) && IsColor(store.Load(b), false), "Real Viewer WGC did not capture distinct remote colors.", 32);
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
                Require(IsColor(store.Load(b), false) && DesktopHandle(b.Id) == 0,
                    "Minimized Viewer lost the last valid preview or was admitted for capture.");
                Require(ShowWindowAsync(bWindow, 9), "Could not restore static Viewer.");
                Wait(() => !IsIconic(bWindow) && DesktopHandle(b.Id) == bWindow, "Static Viewer did not restore.");
                Require(SetWindowPos(bWindow, 0, 0, 0, 560, 390, 0x0016), "Could not resize static Viewer.");
                Wait(() => GetWindowRect(bWindow, out var afterBounds) &&
                    (afterBounds.Right - afterBounds.Left != beforeBounds.Right - beforeBounds.Left ||
                     afterBounds.Bottom - afterBounds.Top != beforeBounds.Bottom - beforeBounds.Top),
                    "Static Viewer window size did not change.");
                Wait(() => store.Load(b) is { } refreshed && refreshed.CapturedAt > retainedTime && IsColor(refreshed, false),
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
                Require(IsColor(store.Load(a), true) && Tile(a.Id).PreviewImage != null,
                    "Closed preview was not retained through manager recovery.");
            var before = store.Load(a)?.CapturedAt;
            Open(a.Id);
            Wait(() => processes.Count == 3 && Desktop(a.Id), "Closed real Viewer did not reconnect.");
            if (capture)
                Wait(() => store.Load(a) is { } snapshot && before.HasValue && snapshot.CapturedAt > before.Value && IsColor(snapshot, true),
                    "Reconnected desktop did not update the retained preview.", 32);
            else { Thread.Sleep(1000); Sync(); } // allow the independent framebuffer exchange to finish
            Close(a.Id);
            Close(b.Id);
            Delete(a.Id, false);
            Require(model.Items.Count == 2 && (!capture || IsColor(store.Load(a), true)), "Cancelled delete changed state.");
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
    private static bool IsColor(PreviewSnapshot? snapshot, bool red)
    {
        if (snapshot == null || PreviewBitmap.Decode(snapshot.Png) is not { } source) return false;
        var image = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
        var bytes = new byte[image.PixelWidth * image.PixelHeight * 4];
        image.CopyPixels(bytes, image.PixelWidth * 4, 0);
        int count = 0;
        for (int i = 0; i < bytes.Length; i += 4)
        {
            int b = bytes[i], g = bytes[i + 1], r = bytes[i + 2];
            if (red ? r > 160 && r > b + 75 && r > g + 75 : b > 160 && b > r + 75 && b > g + 75)
                count++;
        }
        return count > image.PixelWidth * image.PixelHeight / 3;
    }

    // Failure diagnostics are scoped to the two explicitly synthesized Viewer
    // processes. Never enumerate or log windows of the user's other sessions.
    private static void Describe(Process child, ViewerState? state)
    {
        try
        {
            Console.WriteLine($"Fixture Viewer diagnostic: state={state}, exited={child.HasExited}");
            if (child.HasExited) return;
            EnumWindows((hwnd, _) =>
            {
                GetWindowThreadProcessId(hwnd, out uint pid);
                if (pid != (uint)child.Id) return true;
                var title = new StringBuilder(512);
                var cls = new StringBuilder(128);
                GetWindowText(hwnd, title, title.Capacity);
                GetClassName(hwnd, cls, cls.Capacity);
                var owner = GetWindow(hwnd, 4);
                var hr = DwmGetWindowAttribute(hwnd, 14, out int cloaked, sizeof(int));
                GetWindowRect(hwnd, out var bounds);
                Console.WriteLine($"Fixture HWND: class={cls}, title={title}, visible={IsWindowVisible(hwnd)}, enabled={IsWindowEnabled(hwnd)}, iconic={IsIconic(hwnd)}, owner={(owner != 0)}, ownerVisible={owner != 0 && IsWindowVisible(owner)}, style=0x{GetWindowLongPtr(hwnd, -16).ToInt64():x}, exStyle=0x{GetWindowLongPtr(hwnd, -20).ToInt64():x}, size={bounds.Right - bounds.Left}x{bounds.Bottom - bounds.Top}, cloakResult=0x{hr:x}, cloaked={cloaked}");
                return true;
            }, 0);
        }
        catch (Exception ex) { Console.Error.WriteLine("Fixture diagnostic unavailable: " + ex.GetType().Name); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Bounds { public int Left, Top, Right, Bottom; }
    private delegate bool WindowCallback(nint hwnd, nint data);
    [DllImport("user32.dll")] private static extern bool EnumWindows(WindowCallback callback, nint data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool PostMessage(nint hwnd, uint message, nint wParam, nint lParam);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint hwnd, out uint id);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(nint hwnd, StringBuilder name, int capacity);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(nint hwnd, StringBuilder text, int capacity);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32.dll")] private static extern bool IsWindowEnabled(nint hwnd);
    [DllImport("user32.dll")] private static extern bool IsIconic(nint hwnd);
    [DllImport("user32.dll")] private static extern bool ShowWindowAsync(nint hwnd, int command);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(nint hwnd, nint after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")] private static extern nint GetWindow(nint hwnd, uint command);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint hwnd, out Bounds bounds);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern nint GetWindowLongPtr(nint hwnd, int index);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(nint hwnd, int attribute, out int value, int size);

    private static void Require(bool condition, string error)
    {
        if (!condition) throw new InvalidOperationException(error);
    }
}
