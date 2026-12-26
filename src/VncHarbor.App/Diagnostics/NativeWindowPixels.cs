using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;

namespace VncHarbor.App;

/// <summary>Smoke-only capture of a verified foreground window's composited pixels.</summary>
internal sealed class NativeWindowPixels(Drawing.Bitmap bitmap, double captionLuminance) : IDisposable
{
    public Drawing.Bitmap Bitmap { get; } = bitmap;
    public double CaptionLuminance { get; } = captionLuminance;

    internal static NativeWindowPixels? TryCapture(Window window, out string reason)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        reason = "The window is not the visible foreground window.";
        if (hwnd == 0 || !window.IsVisible || window.WindowState == WindowState.Minimized ||
            GetForegroundWindow() != hwnd) return null;
        Point client = default;
        if (DwmGetWindowAttribute(hwnd, 9 /* DWMWA_EXTENDED_FRAME_BOUNDS */, out Rect bounds,
                Marshal.SizeOf<Rect>()) != 0 || !ClientToScreen(hwnd, ref client))
        {
            reason = "Native frame bounds are unavailable.";
            return null;
        }

        var region = Drawing.Rectangle.FromLTRB(bounds.Left, bounds.Top, bounds.Right, bounds.Bottom);
        int captionHeight = client.Y - bounds.Top;
        if (region.Width is < 300 or > 4096 || region.Height is < 180 or > 4096 ||
            captionHeight < 12 || captionHeight > 96 ||
            !Forms.Screen.FromHandle(hwnd).Bounds.Contains(region))
        {
            reason = "The whole native window is not on one display, or its caption bounds are unavailable.";
            return null;
        }
        if (DwmFlush() != 0) { reason = "DWM composition is unavailable."; return null; }

        Drawing.Bitmap? image = null;
        try
        {
            image = new Drawing.Bitmap(region.Width, region.Height, Drawing.Imaging.PixelFormat.Format32bppRgb);
            using (var graphics = Drawing.Graphics.FromImage(image))
                graphics.CopyFromScreen(region.Location, Drawing.Point.Empty, region.Size);
            if (GetForegroundWindow() != hwnd)
            {
                reason = "Foreground window changed during capture.";
                return null;
            }
            // Center of the actual caption, avoiding icon/title and caption buttons.
            var samples = new List<double>();
            for (int y = captionHeight / 3; y < 2 * captionHeight / 3; y++)
                for (int x = region.Width * 2 / 5; x < region.Width * 3 / 5; x += 2)
                {
                    var pixel = image.GetPixel(x, y);
                    samples.Add(.2126 * pixel.R + .7152 * pixel.G + .0722 * pixel.B);
                }
            samples.Sort();
            var capture = new NativeWindowPixels(image, samples[samples.Count / 2]);
            image = null;
            reason = "";
            return capture;
        }
        catch (Exception ex) when (ex is ExternalException or ArgumentException)
        {
            reason = "The interactive desktop could not be captured.";
            return null;
        }
        finally { image?.Dispose(); }
    }

    public void Dispose() => Bitmap.Dispose();

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct Point { public int X, Y; }

    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool ClientToScreen(nint hwnd, ref Point point);
    [DllImport("dwmapi.dll")] private static extern int DwmFlush();
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(nint hwnd, int attribute, out Rect value, int size);
}
