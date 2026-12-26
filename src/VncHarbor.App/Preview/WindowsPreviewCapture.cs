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

    internal readonly record struct CaptureResult(PreviewSnapshot? Snapshot, PreviewObservation Observation);

    public static async Task<CaptureResult> CaptureAsync(ViewerWindow identity, nint hwnd, CancellationToken token,
        Action<PreviewStage>? progress = null, Windows.Graphics.SizeInt32? initialPoolSize = null)
    {
        PreviewStage stage = PreviewStage.Support;
        int width = 0, height = 0, requestedWidth = 0, requestedHeight = 0;
        int bufferWidth = 0, bufferHeight = 0, resizes = 0;
        void Enter(PreviewStage next) { stage = next; progress?.Invoke(next); }
        PreviewObservation Observe(PreviewStatus reason, int hr = 0) =>
            new(reason, stage, hr, width, height, RequestedWidth: requestedWidth,
                RequestedHeight: requestedHeight, BufferWidth: bufferWidth, BufferHeight: bufferHeight,
                Resizes: resizes);
        CaptureResult Fail(PreviewStatus reason, int hr = 0) => new(null, Observe(reason, hr));
        try
        {
            Enter(PreviewStage.Support);
            if (!Supported) return Fail(PreviewStatus.Unsupported);
            Enter(PreviewStage.Window);
            if (hwnd == 0 || identity.DesktopHandle() != hwnd) return Fail(PreviewStatus.IdentityChanged);
            Enter(PreviewStage.Device);
            using var device = CreateDevice();
            Enter(PreviewStage.Item);
            var item = CreateItem(hwnd);
            var size = initialPoolSize ?? item.Size;
            requestedWidth = width = size.Width;
            requestedHeight = height = size.Height;
            if (!ValidSize(width, height)) return Fail(PreviewStatus.InvalidSize);
            int attempt = 0;
            while (attempt < 30)
            {
                token.ThrowIfCancellationRequested();
                if (identity.DesktopHandle() != hwnd) return Fail(PreviewStatus.IdentityChanged);
                Enter(PreviewStage.FramePool);
                using var pool = Direct3D11CaptureFramePool.CreateFreeThreaded(device,
                    DirectXPixelFormat.B8G8R8A8UIntNormalized, 1, size);
                Enter(PreviewStage.Session);
                using var session = pool.CreateCaptureSession(item);
                session.IsCursorCaptureEnabled = false;
                session.StartCapture();
                // WGC allocates surfaces at the requested pool size, but the
                // valid rectangle is ContentSize. Smaller content leaves undefined
                // pixels; larger content is clipped. Never encode either padding
                // or a clipped frame as a complete desktop.
                // https://learn.microsoft.com/windows/apps/develop/media-authoring-processing/screen-capture
                Enter(PreviewStage.Frame);
                for (; attempt < 30; attempt++)
                {
                    token.ThrowIfCancellationRequested();
                    if (identity.DesktopHandle() != hwnd) return Fail(PreviewStatus.IdentityChanged);
                    var frame = pool.TryGetNextFrame();
                    if (frame == null)
                    {
                        await Task.Delay(100, token).ConfigureAwait(false);
                        continue;
                    }

                    using (frame)
                    {
                        var content = frame.ContentSize;
                        width = content.Width;
                        height = content.Height;
                        bufferWidth = size.Width;
                        bufferHeight = size.Height;
                        if (!ValidSize(width, height)) return Fail(PreviewStatus.InvalidSize);
                        if (width <= size.Width && height <= size.Height)
                        {
                            var capturedAt = DateTimeOffset.UtcNow;
                            Enter(PreviewStage.Surface);
                            using var bitmap = await SoftwareBitmap.CreateCopyFromSurfaceAsync(frame.Surface, BitmapAlphaMode.Ignore);
                            bufferWidth = bitmap.PixelWidth;
                            bufferHeight = bitmap.PixelHeight;
                            if (!ValidSize(bufferWidth, bufferHeight) ||
                                bitmap.BitmapPixelFormat != BitmapPixelFormat.Bgra8)
                                return Fail(PreviewStatus.InvalidSize);
                            if (width > bufferWidth || height > bufferHeight)
                                return Fail(PreviewStatus.FrameSizeChanged);

                            // Copy only valid pixels before any scaling. BitmapTransform
                            // crops after scaling, which would blend undefined padding
                            // into the thumbnail. The full-size bitmap path stays fast.
                            Enter(PreviewStage.Pixels);
                            uint length = checked((uint)(bufferWidth * bufferHeight * 4));
                            var buffer = new Windows.Storage.Streams.Buffer(length);
                            bitmap.CopyToBuffer(buffer);
                            using var pixels = DataReader.FromBuffer(buffer);
                            pixels.ByteOrder = ByteOrder.LittleEndian;
                            bool hasPixels = false;
                            byte[]? cropped = null;
                            if (width == bufferWidth && height == bufferHeight)
                            {
                                for (uint i = 0; i < length / 4; i++)
                                {
                                    if ((pixels.ReadUInt32() & 0x00ffffff) != 0) { hasPixels = true; break; }
                                }
                            }
                            else
                            {
                                int stride = checked(width * 4);
                                var row = new byte[checked(bufferWidth * 4)];
                                cropped = new byte[checked(stride * height)];
                                for (int y = 0; y < height; y++)
                                {
                                    token.ThrowIfCancellationRequested();
                                    pixels.ReadBytes(row);
                                    System.Buffer.BlockCopy(row, 0, cropped, y * stride, stride);
                                    if (!hasPixels)
                                        for (int x = 0; x < stride; x += 4)
                                            if ((row[x] | row[x + 1] | row[x + 2]) != 0) { hasPixels = true; break; }
                                }
                            }
                            if (!hasPixels) return Fail(PreviewStatus.EmptyFrame);
                            if (identity.DesktopHandle() != hwnd) return Fail(PreviewStatus.IdentityChanged);
                            Enter(PreviewStage.Encode);
                            using var stream = new InMemoryRandomAccessStream();
                            var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
                            if (cropped == null) encoder.SetSoftwareBitmap(bitmap);
                            else encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore,
                                (uint)width, (uint)height, 96, 96, cropped);
                            double scale = Math.Min(1.0, Math.Min(640.0 / width, 400.0 / height));
                            encoder.BitmapTransform.ScaledWidth = (uint)Math.Max(1, Math.Round(width * scale));
                            encoder.BitmapTransform.ScaledHeight = (uint)Math.Max(1, Math.Round(height * scale));
                            encoder.BitmapTransform.InterpolationMode = BitmapInterpolationMode.Fant;
                            await encoder.FlushAsync();
                            if (stream.Size is 0 or > 2 * 1024 * 1024) return Fail(PreviewStatus.InvalidEncodedSize);
                            if (identity.DesktopHandle() != hwnd) return Fail(PreviewStatus.IdentityChanged);
                            Enter(PreviewStage.Read);
                            using var reader = new DataReader(stream.GetInputStreamAt(0));
                            var data = new byte[(int)stream.Size];
                            if (await reader.LoadAsync((uint)data.Length) != data.Length) return Fail(PreviewStatus.IncompleteRead);
                            reader.ReadBytes(data);
                            token.ThrowIfCancellationRequested();
                            return identity.DesktopHandle() == hwnd
                                ? new(new(data, capturedAt), Observe(PreviewStatus.Ready))
                                : Fail(PreviewStatus.IdentityChanged);
                        }
                    }

                    // Close the clipped capture session and pool before starting
                    // another one at ContentSize. Recreate on a running pool may
                    // not deliver a new frame on a static desktop.
                    if (++resizes > 3) return Fail(PreviewStatus.FrameSizeChanged);
                    size = new Windows.Graphics.SizeInt32 { Width = width, Height = height };
                    attempt++;
                    break;
                }
            }
            return Fail(PreviewStatus.FrameTimeout);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception ex) { return Fail(PreviewStatus.CaptureFailed, ex.HResult); }
    }

    private static bool ValidSize(int width, int height) =>
        width is > 0 and <= 8192 && height is > 0 and <= 8192;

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
            Marshal.ThrowExceptionForHR(Marshal.QueryInterface(device, in iid, out dxgi));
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
