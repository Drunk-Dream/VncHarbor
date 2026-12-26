using System.IO;
using System.Windows.Media.Imaging;

namespace VncHarbor.App;

internal static class PreviewBitmap
{
    // The preview store bounds the encoded size and dimensions. OnLoad releases all
    // input resources before publishing a frozen image, so later clear/replace never
    // has to wait for WPF to relinquish a file handle.
    public static BitmapSource? Decode(byte[] png)
    {
        if (png.Length is 0 or > 2 * 1024 * 1024) return null;
        try
        {
            using var stream = new MemoryStream(png,writable:false);
            var decoder = new PngBitmapDecoder(stream,BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad);
            if (decoder.Frames.Count != 1) return null;
            var image = decoder.Frames[0];
            if (image.PixelWidth is <= 0 or > 640 || image.PixelHeight is <= 0 or > 400) return null;
            image.Freeze();
            return image;
        }
        catch (Exception ex) when (ex is IOException or FormatException or ArgumentException or NotSupportedException
            or InvalidOperationException or System.Runtime.InteropServices.COMException)
        { return null; }
    }
}
