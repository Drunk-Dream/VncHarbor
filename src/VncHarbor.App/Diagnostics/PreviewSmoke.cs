using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using VncHarbor.Core;

namespace VncHarbor.App;

internal static class PreviewSmoke
{
    private static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException("Preview smoke: " + message);
    }

    public static void Run()
    {
        string root = Path.Combine(Path.GetTempPath(), "VncHarbor-preview-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new PreviewStore(root);
            var first = new ConnectionProfile(Guid.NewGuid(), "First", "first.example");
            var second = new ConnectionProfile(Guid.NewGuid(), "Second", "second.example");
            var stamp = DateTimeOffset.UtcNow.AddMinutes(-2);
            var png = SyntheticPng();
            var snapshot = new PreviewSnapshot(png, stamp);
            Check(store.Load(first) == null, "empty store");
            Check(store.Save(first, snapshot) == PreviewStatus.Saved, "save valid PNG");
            var reloaded = new PreviewStore(root).Load(first);
            Check(reloaded != null && reloaded.CapturedAt == stamp && reloaded.Png.SequenceEqual(png), "restart image and time");
            Check(store.Load(second) == null, "connection isolation");
            Check(store.Save(first, new([1,2,3], DateTimeOffset.UtcNow)) == PreviewStatus.InvalidPng && store.Load(first)?.CapturedAt == stamp,
                "invalid frame must not replace prior image");
            Check(PreviewStore.HasBoundedPngHeader(png), "valid PNG header");
            var oversized = png.ToArray();
            BinaryPrimitives.WriteUInt32BigEndian(oversized.AsSpan(16,4), int.MaxValue);
            Check(!PreviewStore.HasBoundedPngHeader(oversized), "huge decoded width rejected before image decoding");
            Check(store.Save(first, new(oversized, DateTimeOffset.UtcNow)) == PreviewStatus.InvalidPng && store.Load(first)?.CapturedAt == stamp,
                "oversized image must not replace valid frame");
            BinaryPrimitives.WriteUInt32BigEndian(oversized.AsSpan(16,4), 16);
            BinaryPrimitives.WriteUInt32BigEndian(oversized.AsSpan(20,4), 401);
            Check(!PreviewStore.HasBoundedPngHeader(oversized), "height bound");
            Check(!PreviewStore.HasBoundedPngHeader(png.AsSpan(0,24)), "truncated IHDR rejected");
            var changed = first with { Host = "new.example", Username = "different" };
            Check(store.Load(changed) == null, "account mismatch must not show old image");
            Check(store.Save(changed, snapshot) == PreviewStatus.Saved && store.Load(first) == null && store.Load(changed) != null,
                "restored prior account cannot read newer endpoint image");
            var revision = store.Revision(first.Id);
            store.Delete(first.Id);
            Check(store.Save(first, snapshot, revision) == PreviewStatus.RevisionChanged && store.Load(first) == null, "clear invalidates in-flight capture");
            Check(store.Save(second, snapshot) == PreviewStatus.Saved, "second connection");
            store.Delete(first.Id);
            Check(store.Load(second) != null, "clear isolation");
            store.Delete(second.Id);
            Check(store.Load(second) == null, "delete cleanup");
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }

        // Temporarily hide the harness window; positively identify a real
        // synthetic top-level HWND using the same production predicate.
        var shell = Application.Current.MainWindow;
        shell.Hide();
        nint desktop = 0, dialog = 0, timer = 0;
        nint brush = CreateSolidBrush(0x003366cc);
        nint instance = GetModuleHandle(null);
        var wc = new WindowClass
        {
            Instance = instance, Name = "vncviewer", Background = brush, Procedure = WindowProcedure
        };
        Check(RegisterClass(ref wc) != 0, "register synthetic window");
        var timerClass = wc; timerClass.Name = "FLTimer";
        Check(RegisterClass(ref timerClass) != 0, "register timer infrastructure fixture");
        try
        {
            desktop = CreateWindowEx(0, wc.Name, "Synthetic desktop - TigerVNC", 0x10cf0000,
                100, 100, 480, 300, 0, 0, instance, 0);
            Check(desktop != 0, "create synthetic desktop");
            UpdateWindow(desktop);
            using var process = Process.GetCurrentProcess();
            var window = new ViewerWindow(process, process.MainModule!.FileName);
            var eligible = window.InspectDesktop();
            Check(eligible.Handle == desktop && eligible.Observation.Status == PreviewStatus.Ready &&
                eligible.Observation.Visible == 1 && eligible.Observation.Dpi > 0, "eligible desktop HWND and safe diagnostics");
            // Observed real TigerVNC registers and shows this non-UI FLTK timer
            // window. The earlier all-visible-HWND rule rejected its desktop.
            timer = CreateWindowEx(0x80, timerClass.Name, "", 0x94000000,
                0, 0, 1, 1, 0, 0, instance, 0);
            var timerInspection = window.InspectDesktop();
            Check(timer != 0 && timerInspection.Handle == desktop && timerInspection.Observation.Timers == 1 &&
                window.Locate() && window.LocatedHandle == desktop, "FLTK timer must neither block capture nor become activation target");
            SetWindowText(timer, "Not timer infrastructure");
            var ambiguous = window.InspectDesktop();
            Check(ambiguous.Handle == 0 && ambiguous.Observation.Status == PreviewStatus.AmbiguousWindows &&
                ambiguous.Observation.OtherWindow == PreviewStatus.UnverifiedTimer, "titled lookalike timer remains ambiguous with correct diagnosis");
            SetWindowText(timer, "");
            Check(window.DesktopHandle() == desktop, "noninteractive timer eligible to ignore again");
            Check(SetWindowPos(timer, 0, 0, 0, 120, 80, 0x0014) &&
                window.DesktopHandle() == 0, "larger lookalike timer remains ambiguous");
            DestroyWindow(timer); timer = 0;
            Check(window.DesktopHandle() == desktop, "desktop restored after ambiguous timer closes");
            SetWindowText(desktop, "Synthetic desktop — TigerVNC");
            Check(window.DesktopHandle() == desktop, "localized caption separator");
            SetWindowText(desktop, " - TigerVNC");
            Check(window.DesktopHandle() == desktop, "empty server-name caption");
            SetWindowText(desktop, "VNC authentication");
            var authentication = window.InspectDesktop();
            Check(authentication.Handle == 0 && authentication.Observation.Status == PreviewStatus.CaptionMismatch,
                "authentication not eligible; no raw caption in diagnostics");
            SetWindowText(desktop, "Synthetic desktop - TigerVNC");
            ShowWindow(desktop, 6);
            var minimized = window.InspectDesktop();
            Check(minimized.Handle == 0 && minimized.Observation.Status == PreviewStatus.Minimized, "minimized not eligible");
            ShowWindow(desktop, 9);
            dialog = CreateWindowEx(0, wc.Name, "Certificate check", 0x10ca0000,
                120, 120, 200, 150, desktop, 0, instance, 0);
            Check(dialog != 0 && window.DesktopHandle() == 0, "visible dialog makes capture ambiguous");
            DestroyWindow(dialog); dialog = 0;
            Check(window.DesktopHandle() == desktop, "desktop eligible after dialog closes");
            Console.WriteLine("Preview smoke: storage and window-identity checks passed.");
            if (!WindowsPreviewCapture.Supported)
            {
                Console.WriteLine("Preview smoke: WGC unavailable in this desktop environment.");
                return;
            }
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var task = Task.Run(() => WindowsPreviewCapture.CaptureAsync(window, desktop, timeout.Token));
            var pump = new DispatcherFrame();
            _ = task.ContinueWith(_ => Application.Current.Dispatcher.BeginInvoke(new Action(() => pump.Continue = false)));
            Dispatcher.PushFrame(pump);
            var result = task.GetAwaiter().GetResult();
            var frame = result.Snapshot;
            Check(frame != null, $"WGC supported but no valid synthetic frame returned: {result.Observation.Status}/{result.Observation.Stage}/0x{result.Observation.HResult:X8}");
            using var stream = new MemoryStream(frame!.Png);
            var image = new FormatConvertedBitmap(new PngBitmapDecoder(stream,
                BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0], PixelFormats.Bgra32, null, 0);
            var pixel = new byte[4];
            image.CopyPixels(new Int32Rect(image.PixelWidth/2, image.PixelHeight/2, 1, 1), pixel, 4, 0);
            Check(Math.Abs(pixel[0] - 0x33) < 20 && Math.Abs(pixel[1] - 0x66) < 20 &&
                Math.Abs(pixel[2] - 0xcc) < 20, "WGC frame contains actual synthetic desktop, not an unrelated HWND");
            Console.WriteLine("Preview smoke: WGC synthetic HWND captured.");
            // Exercise genuine WGC with a deterministic pool/content mismatch.
            // An oversized pool has undefined pixels outside ContentSize; an
            // undersized pool clips valid content and must be recreated.
            foreach (var poolSize in new[] { new Windows.Graphics.SizeInt32 { Width = 700, Height = 500 },
                         new Windows.Graphics.SizeInt32 { Width = 240, Height = 150 } })
            {
                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                var mismatch = Task.Run(() => WindowsPreviewCapture.CaptureAsync(window, desktop, deadline.Token,
                    initialPoolSize: poolSize));
                var mismatchPump = new DispatcherFrame();
                _ = mismatch.ContinueWith(_ => Application.Current.Dispatcher.BeginInvoke(new Action(() => mismatchPump.Continue = false)));
                Dispatcher.PushFrame(mismatchPump);
                var recovered = mismatch.GetAwaiter().GetResult();
                Check(recovered.Snapshot != null, $"WGC mismatched pool {poolSize.Width}x{poolSize.Height} rejected: {recovered.Observation.Status}/{recovered.Observation.Stage}; content={recovered.Observation.Width}x{recovered.Observation.Height}, buffer={recovered.Observation.BufferWidth}x{recovered.Observation.BufferHeight}, restarts={recovered.Observation.Resizes}");
                using var recoveredStream = new MemoryStream(recovered.Snapshot!.Png);
                var recoveredImage = new FormatConvertedBitmap(new PngBitmapDecoder(recoveredStream,
                    BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0], PixelFormats.Bgra32, null, 0);
                Check(recovered.Observation.RequestedWidth == poolSize.Width && recovered.Observation.RequestedHeight == poolSize.Height &&
                    recovered.Observation.Width == result.Observation.Width && recovered.Observation.Height == result.Observation.Height &&
                    (poolSize.Width > image.PixelWidth ? recovered.Observation.BufferWidth > recovered.Observation.Width && recovered.Observation.Resizes == 0 : recovered.Observation.Resizes > 0),
                    "actual pool/content mismatch exercised with crop or recreate, not a matching-size shortcut");
                Check(recoveredImage.PixelWidth == image.PixelWidth && recoveredImage.PixelHeight == image.PixelHeight,
                    "fixed preview uses actual content dimensions, not padding or clipped pool dimensions");
                foreach (var sample in new[] { (1, 1), (3, 1), (1, 3), (3, 3) })
                {
                    recoveredImage.CopyPixels(new Int32Rect(recoveredImage.PixelWidth*sample.Item1/4,
                        recoveredImage.PixelHeight*sample.Item2/4, 1, 1), pixel, 4, 0);
                    Check(Math.Abs(pixel[0] - 0x33) < 20 && Math.Abs(pixel[1] - 0x66) < 20 &&
                        Math.Abs(pixel[2] - 0xcc) < 20, "mismatched pool recovery includes valid desktop content at all four interior quadrants");
                }
            }
            Console.WriteLine("Preview smoke: actual WGC oversized/undersized pools preserve complete valid content.");
        }
        finally
        {
            if (dialog != 0) DestroyWindow(dialog);
            if (timer != 0) DestroyWindow(timer);
            if (desktop != 0) DestroyWindow(desktop);
            UnregisterClass(timerClass.Name, instance);
            UnregisterClass(wc.Name, instance);
            DeleteObject(brush);
            shell.Show();
        }
    }

    private static byte[] SyntheticPng()
    {
        var pixels = Enumerable.Repeat((byte)128, 16*16*3).ToArray();
        var bitmap = BitmapSource.Create(16,16,96,96,PixelFormats.Rgb24,null,pixels,16*3);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }

    private static readonly WndProc WindowProcedure = DefWindowProc;
    private delegate nint WndProc(nint hwnd, uint message, nint wParam, nint lParam);
    [StructLayout(LayoutKind.Sequential, CharSet=CharSet.Unicode)]
    private struct WindowClass
    {
        public uint Style;
        [MarshalAs(UnmanagedType.FunctionPtr)] public WndProc Procedure;
        public int ClassExtra, WindowExtra;
        public nint Instance, Icon, Cursor, Background;
        public string? Menu;
        public string Name;
    }
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] private static extern ushort RegisterClass(ref WindowClass wc);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] private static extern bool UnregisterClass(string name, nint instance);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] private static extern nint CreateWindowEx(uint exStyle, string cls, string title, uint style,
        int x, int y, int width, int height, nint parent, nint menu, nint instance, nint args);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] private static extern nint DefWindowProc(nint hwnd, uint message, nint wParam, nint lParam);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] private static extern bool SetWindowText(nint hwnd,string title);
    [DllImport("user32.dll")] private static extern bool ShowWindow(nint hwnd,int command);
    [DllImport("user32.dll")] private static extern bool UpdateWindow(nint hwnd);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(nint hwnd, nint after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(nint hwnd);
    [DllImport("kernel32.dll", CharSet=CharSet.Unicode)] private static extern nint GetModuleHandle(string? filename);
    [DllImport("gdi32.dll")] private static extern nint CreateSolidBrush(uint color);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(nint handle);
}
