using System.Diagnostics;
using System.IO;
using System.Security;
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
        bool Desktop(Guid id)
        {
            var item = processes.LastOrDefault(x => x.Id == id).Process;
            if (item == null || item.HasExited) return false;
            return new ViewerWindow(item, item.MainModule!.FileName).DesktopHandle() != 0;
        }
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
            Require(Child(id).CloseMainWindow(), "Could not close the real Viewer.");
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
            // Create via the real model/repository/vault boundary. ShellSmoke
            // separately exercises actual editor controls with synthetic services.
            for (int i = 0; i < 2; i++)
            {
                string name = i == 0 ? "Loopback A" : "Loopback B";
                var profile = new ConnectionProfile(Guid.NewGuid(), name, "127.0.0.1", ports[i], RememberPassword: true);
                using var secret = new SecureString();
                foreach (char c in i == 0 ? "SmokeA12" : "SmokeB34") secret.AppendChar(c);
                Require(model.SaveConnection(profile, secret) is null, "Real credential/catalogue save failed.");
                profiles.Add(Tile(profile.Id).Profile);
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
            Console.WriteLine("Real Viewer smoke: two loopback VncAuth desktops, reuse, isolated close, recovery, reconnect and deletion passed.");
        }
        finally
        {
            window.ConfirmOverride = null;
            window.DataContext = shell;
            sessions?.Dispose();
            foreach (var (_, child) in processes)
            {
                try { if (!child.HasExited) { child.Kill(); child.WaitForExit(5000); } }
                finally { child.Dispose(); }
            }
            foreach (var profile in profiles)
                if (profile.CredentialId is Guid revision) vault.DeletePassword(profile.Id, revision);
            folder.Delete(true);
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

    private static void Require(bool condition, string error)
    {
        if (!condition) throw new InvalidOperationException(error);
    }
}
