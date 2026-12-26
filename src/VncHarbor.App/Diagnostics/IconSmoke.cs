using System.Diagnostics;
using System.Reflection;
using System.Windows;
using System.Windows.Media.Imaging;
using Drawing = System.Drawing;

namespace VncHarbor.App;

internal static class IconSmoke
{
    public static void Run(MainWindow window)
    {
        var uri = new Uri("pack://application:,,,/Assets/VncHarbor.ico");
        using var stream = (Application.GetResourceStream(uri) ?? throw new InvalidOperationException("Missing icon resource.")).Stream;
        var decoder = new IconBitmapDecoder(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        int[] required = [16, 24, 32, 48, 64, 128, 256];
        if (!required.All(size => decoder.Frames.Any(f => f.PixelWidth == size && f.PixelHeight == size)) ||
            window.Icon is null || window.BrandMark.Source is null)
            throw new InvalidOperationException("Missing named app icon, sidebar mark or ICO frame.");
        using var associated = Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath!);
        if (associated == null || !HasBrandColors(associated))
            throw new InvalidOperationException("The executable is missing the approved native icon.");
        var file = FileVersionInfo.GetVersionInfo(Environment.ProcessPath!);
        var version = typeof(App).Assembly.GetCustomAttribute<AssemblyFileVersionAttribute>()?.Version;
        if (System.IO.Path.GetFileName(Environment.ProcessPath) != "VncHarbor.exe" || file.ProductName != "VncHarbor" || version == null || file.FileVersion != version)
            throw new InvalidOperationException("Wrong portable executable product or version.");
        Console.WriteLine("Icon smoke: seven ICO sizes, WPF window/sidebar and executable icon verified.");
    }

    internal static bool HasBrandColors(Drawing.Icon icon)
    {
        using var image = icon.ToBitmap();
        int blue = 0, teal = 0, white = 0;
        for (int y = 0; y < image.Height; y++)
        for (int x = 0; x < image.Width; x++)
        {
            var p = image.GetPixel(x, y);
            if (p.A < 180) continue;
            if (Math.Abs(p.R - 40) < 22 && Math.Abs(p.G - 59) < 22 && Math.Abs(p.B - 119) < 25) blue++;
            if (Math.Abs(p.R - 132) < 30 && Math.Abs(p.G - 218) < 28 && Math.Abs(p.B - 202) < 30) teal++;
            if (p.R > 235 && p.G > 235 && p.B > 235) white++;
        }
        return blue > image.Width * image.Height / 5 && teal >= 2 && white >= 2;
    }
}
