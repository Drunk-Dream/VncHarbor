using System.Runtime.InteropServices;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;
using WinRT;

namespace VncHarbor.App;

// Short-lived Windows Graphics Capture sessions: no monitor capture, no persistent
// capture thread, and no secrets or source pixels written to disk before validation.
internal static class WindowsPreviewCapture
{
    public static bool Supported => OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041) &&
        GraphicsCaptureSession.IsSupported();

    public static async Task<PreviewSnapshot?> CaptureAsync(ViewerWindow identity, nint hwnd, CancellationToken token)
    {
        if (!Supported || hwnd == 0 || identity.DesktopHandle() != hwnd) return null;
        using var device = CreateDevice();
        var item = CreateItem(hwnd);
        var size = item.Size;
        if (size.Width <= 0 || size.Height <= 0 || size.Width > 8192 || size.Height > 8192) return null;
        using var pool = Direct3D11CaptureFramePool.CreateFreeThreaded(device,
            DirectXPixelFormat.B8G8R8A8UIntNormalized, 1, size);
        using var session = pool.CreateCaptureSession(item);
        session.IsCursorCaptureEnabled = false;
        session.StartCapture();
        // Give DWM a bounded interval to supply a frame; this does not probe the remote server.
        for (int attempt = 0; attempt < 30; attempt++)
        {
            token.ThrowIfCancellationRequested();
            if (identity.DesktopHandle() != hwnd) return null;
            using var frame = pool.TryGetNextFrame();
            if (frame == null)
            {
                await Task.Delay(100, token).ConfigureAwait(false);
                continue;
            }
            var capturedAt = DateTimeOffset.UtcNow;
            if (frame.ContentSize.Width != size.Width || frame.ContentSize.Height != size.Height) return null;
            using var bitmap = await SoftwareBitmap.CreateCopyFromSurfaceAsync(frame.Surface, BitmapAlphaMode.Ignore);
            if (bitmap.PixelWidth != size.Width || bitmap.PixelHeight != size.Height) return null;
            // An all-zero capture is normally unavailable/protected content. Preserve the last image.
            // Non-black uniform images (e.g. a solid wallpaper) remain valid.
            uint length = checked((uint)(bitmap.PixelWidth * bitmap.PixelHeight * 4));
            var buffer = new Windows.Storage.Streams.Buffer(length);
            bitmap.CopyToBuffer(buffer);
            using var pixels = DataReader.FromBuffer(buffer);
            pixels.ByteOrder = ByteOrder.LittleEndian;
            bool hasPixels = false;
            for (uint i = 0; i < length / 4; i++)
            {
                if ((pixels.ReadUInt32() & 0x00ffffff) != 0) { hasPixels = true; break; }
            }
            if (!hasPixels || identity.DesktopHandle() != hwnd) return null;
            using var stream = new InMemoryRandomAccessStream();
            var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
            encoder.SetSoftwareBitmap(bitmap);
            double scale = Math.Min(1.0, Math.Min(640.0 / size.Width, 400.0 / size.Height));
            encoder.BitmapTransform.ScaledWidth = (uint)Math.Max(1, Math.Round(size.Width * scale));
            encoder.BitmapTransform.ScaledHeight = (uint)Math.Max(1, Math.Round(size.Height * scale));
            encoder.BitmapTransform.InterpolationMode = BitmapInterpolationMode.Fant;
            await encoder.FlushAsync();
            if (stream.Size is 0 or > 2 * 1024 * 1024 || identity.DesktopHandle() != hwnd) return null;
            using var reader = new DataReader(stream.GetInputStreamAt(0));
            var data = new byte[(int)stream.Size];
            if (await reader.LoadAsync((uint)data.Length) != data.Length) return null;
            reader.ReadBytes(data);
            token.ThrowIfCancellationRequested();
            return identity.DesktopHandle() == hwnd ? new(data, capturedAt) : null;
        }
        return null;
    }

    private static GraphicsCaptureItem CreateItem(nint hwnd)
    {
        var interop = GraphicsCaptureItem.As<ICaptureItemInterop>();
        var pointer = interop.CreateForWindow(hwnd, new Guid("79C3F95B-31F7-4EC2-A464-632EF5D30760"));
        try { return GraphicsCaptureItem.FromAbi(pointer); }
        finally { Marshal.Release(pointer); }
    }

    private static IDirect3DDevice CreateDevice()
    {
        nint device = 0, context = 0, dxgi = 0, wrapped = 0;
        try
        {
            // D3D11_CREATE_DEVICE_BGRA_SUPPORT; no external D3D wrapper dependency.
            int hr = D3D11CreateDevice(0, 1, 0, 0x20, 0, 0, 7, out device, out _, out context);
            Marshal.ThrowExceptionForHR(hr);
            var iid = new Guid("54ec77fa-1377-44e6-8c32-88fd5f44c84c"); // IDXGIDevice
            Marshal.ThrowExceptionForHR(Marshal.QueryInterface(device, ref iid, out dxgi));
            Marshal.ThrowExceptionForHR(CreateDirect3D11DeviceFromDXGIDevice(dxgi, out wrapped));
            return MarshalInterface<IDirect3DDevice>.FromAbi(wrapped);
        }
        finally
        {
            if (wrapped != 0) Marshal.Release(wrapped);
            if (dxgi != 0) Marshal.Release(dxgi);
            if (context != 0) Marshal.Release(context);
            if (device != 0) Marshal.Release(device);
        }
    }

    [ComImport, Guid("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ICaptureItemInterop
    {
        nint CreateForWindow(nint hwnd, in Guid iid);
    }

    [DllImport("d3d11.dll")]
    private static extern int D3D11CreateDevice(nint adapter, int driverType, nint software, uint flags,
        nint featureLevels, uint featureLevelCount, uint sdkVersion, out nint device, out uint selectedLevel, out nint context);
    [DllImport("d3d11.dll")]
    private static extern int CreateDirect3D11DeviceFromDXGIDevice(nint dxgiDevice, out nint graphicsDevice);
}
