using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

// Test-only RFB 3.8 peer. Listens exclusively on ephemeral loopback ports and
// accepts two synthetic VncAuth credentials. Never built into the manager ZIP.
if (args.Length != 1) throw new ArgumentException("Expected an isolated readiness file.");
var readyFile = RequireReadinessFile(args[0]);
using var cancellation = new CancellationTokenSource(TimeSpan.FromMinutes(4));
var endpoints = new[] { new Fixture("A", "SmokeA12", 216, 52, 48, 320, 200, false), new Fixture("B", "SmokeB34", 35, 91, 217, 1280, 720, true) };
try
{
    foreach (var endpoint in endpoints) endpoint.Listener.Start();
    var ready = readyFile + ".tmp";
    using (var output = new FileStream(ready, FileMode.CreateNew, FileAccess.Write, FileShare.None))
    using (var writer = new StreamWriter(output, new UTF8Encoding(false)))
        writer.Write(string.Join(",", endpoints.Select(x => ((IPEndPoint)x.Listener.LocalEndpoint).Port)));
    File.Move(ready, readyFile, overwrite: false);
    await Task.WhenAll(endpoints.Select(x => x.RunAsync(cancellation.Token)));
}
catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
finally { foreach (var endpoint in endpoints) endpoint.Listener.Stop(); }

static string RequireReadinessFile(string supplied)
{
    // This test-only executable may write only a fresh, exact readiness
    // filename inside a dedicated direct child of the system temp directory.
    var full = Path.GetFullPath(supplied);
    var parent = Path.GetDirectoryName(full);
    var temp = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath()));
    const string prefix = "VncHarbor-rfb-run-";
    if (!Path.IsPathFullyQualified(supplied) || !StringComparer.OrdinalIgnoreCase.Equals(full, supplied) ||
        !StringComparer.Ordinal.Equals(Path.GetFileName(full), "ports.txt") || parent == null ||
        !StringComparer.OrdinalIgnoreCase.Equals(Path.GetDirectoryName(parent), temp) ||
        !Path.GetFileName(parent).StartsWith(prefix, StringComparison.Ordinal) ||
        Path.GetFileName(parent).Length <= prefix.Length || !Directory.Exists(parent) ||
        (File.GetAttributes(parent) & FileAttributes.ReparsePoint) != 0 ||
        Path.Exists(full) || Path.Exists(full + ".tmp"))
        throw new ArgumentException("Readiness file must be new and within an isolated RFB temp directory.");
    return full;
}

sealed class Fixture(string name, string password, byte red, byte green, byte blue, int width, int height, bool quiet)
{
    public TcpListener Listener { get; } = new(IPAddress.Loopback, 0);
    private int accepted;

    public async Task RunAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            using var client = await Listener.AcceptTcpClientAsync(token);
            try { await ServeAsync(client.GetStream(), token); }
            catch (InvalidDataException ex) { Console.Error.WriteLine("Protocol failure " + name + ": " + ex.Message); throw; }
            catch (IOException) { } // intentional Viewer close
        }
    }

    private async Task ServeAsync(NetworkStream stream, CancellationToken token)
    {
        async Task<byte[]> ReadAsync(int count)
        {
            var bytes = new byte[count];
            await stream.ReadExactlyAsync(bytes, token);
            return bytes;
        }
        async Task WriteAsync(byte[] bytes) => await stream.WriteAsync(bytes, token);

        await WriteAsync("RFB 003.008\n"u8.ToArray());
        if (!(await ReadAsync(12)).SequenceEqual("RFB 003.008\n"u8.ToArray()))
            throw new InvalidDataException("Expected RFB 3.8.");
        await WriteAsync([1, 2]); // VncAuth only
        if ((await ReadAsync(1))[0] != 2) throw new InvalidDataException("Expected VncAuth.");
        var challenge = RandomNumberGenerator.GetBytes(16);
        await WriteAsync(challenge);
        Console.WriteLine("AUTH_CHALLENGE " + name);
        byte[] response;
        try { response = await ReadAsync(16); }
        catch (IOException)
        {
            // The independent peer can verify that the challenged client closed
            // without supplying a complete credential response. It cannot infer
            // the GUI reason; the smoke harness separately verifies cancellation.
            Console.WriteLine("AUTH_ABORTED " + name);
            return;
        }
        using var cipher = DES.Create();
        cipher.Key = Encoding.ASCII.GetBytes(password).Select(ReverseBits).ToArray();
        var expected = cipher.EncryptEcb(challenge, PaddingMode.None);
        if (!CryptographicOperations.FixedTimeEquals(expected, response))
        {
            var reason = "Synthetic credential rejected."u8.ToArray();
            await WriteAsync([0, 0, 0, 1, 0, 0, 0, (byte)reason.Length, .. reason]);
            Console.WriteLine("AUTH_REJECTED " + name);
            return;
        }
        await WriteAsync([0, 0, 0, 0]);
        _ = await ReadAsync(1); // ClientInit
        Console.WriteLine("AUTH_OK " + name);
        accepted++;
        // On A's second accepted session use a visibly different framebuffer,
        // proving the recovered preview is fresh rather than the retained image.
        bool recovered = name == "A" && accepted > 1;
        byte frameRed = recovered ? (byte)38 : red;
        byte frameGreen = recovered ? (byte)202 : green;
        byte frameBlue = recovered ? (byte)84 : blue;
        string color = recovered ? "GREEN" : name == "A" ? "RED" : "BLUE";
        // 32-bit little-endian true color. Honor later SetPixelFormat requests.
        byte[] format = [32, 24, 0, 1, 0, 255, 0, 255, 0, 255, 16, 8, 0, 0, 0, 0];
        var init = new byte[24];
        U16(init, 0, width); U16(init, 2, height);
        format.CopyTo(init, 4);
        var desktop = Encoding.ASCII.GetBytes("VncHarbor fixture " + name);
        U32(init, 20, desktop.Length);
        await WriteAsync(init);
        await WriteAsync(desktop);
        bool firstFrame = true, idleReported = false;

        while (!token.IsCancellationRequested)
        {
            var type = (await ReadAsync(1))[0];
            switch (type)
            {
                case 0: // SetPixelFormat
                    format = (await ReadAsync(19))[3..];
                    if (format[0] is not (8 or 16 or 32) || format[3] == 0)
                        throw new InvalidDataException("Unsupported fixture pixel format.");
                    break;
                case 2: // SetEncodings
                    int count = BinaryPrimitives.ReadUInt16BigEndian((await ReadAsync(3)).AsSpan(1));
                    if (count > 512) throw new InvalidDataException("Too many encodings.");
                    _ = await ReadAsync(count * 4);
                    break;
                case 3: // FramebufferUpdateRequest
                    var request = await ReadAsync(9);
                    int x = BinaryPrimitives.ReadUInt16BigEndian(request.AsSpan(1));
                    int y = BinaryPrimitives.ReadUInt16BigEndian(request.AsSpan(3));
                    int w = Math.Min(width - x, BinaryPrimitives.ReadUInt16BigEndian(request.AsSpan(5)));
                    int h = Math.Min(height - y, BinaryPrimitives.ReadUInt16BigEndian(request.AsSpan(7)));
                    if (w <= 0 || h <= 0) throw new InvalidDataException("Invalid fixture rectangle.");
                    // A static desktop holds an incremental request until damage.
                    // Still answer explicit non-incremental refreshes and format changes.
                    if (quiet && !firstFrame && request[0] != 0)
                    {
                        if (!idleReported) { Console.WriteLine("STATIC_IDLE " + name); idleReported = true; }
                        break;
                    }
                    // Raw is required by RFB and works independently of negotiated
                    // compression preferences. Distinct colors expose cross-account capture.
                    var pixel = Pixel(format, frameRed, frameGreen, frameBlue);
                    var frame = new byte[16 + w * h * pixel.Length];
                    U16(frame, 2, 1); U16(frame, 4, x); U16(frame, 6, y);
                    U16(frame, 8, w); U16(frame, 10, h); // encoding 0 (Raw)
                    for (int i = 16; i < frame.Length; i += pixel.Length) pixel.CopyTo(frame, i);
                    await WriteAsync(frame);
                    if (firstFrame)
                    {
                        Console.WriteLine("FRAME_OK " + name);
                        Console.WriteLine("FRAME_COLOR " + name + " " + color);
                        firstFrame = false;
                    }
                    // Avoid an unbounded refresh loop in a synthetic peer.
                    await Task.Delay(200, token);
                    break;
                case 4: _ = await ReadAsync(7); break; // KeyEvent
                case 5: _ = await ReadAsync(5); break; // PointerEvent
                case 6: // ClientCutText
                    int length = BinaryPrimitives.ReadInt32BigEndian((await ReadAsync(7)).AsSpan(3));
                    if (length is < 0 or > 1024 * 1024) throw new InvalidDataException("Invalid fixture text length.");
                    _ = await ReadAsync(length);
                    break;
                default: throw new InvalidDataException("Unsupported client message in fixture: " + type);
            }
        }
    }

    private static byte[] Pixel(byte[] f, byte r, byte g, byte b)
    {
        int maxR = BinaryPrimitives.ReadUInt16BigEndian(f.AsSpan(4));
        int maxG = BinaryPrimitives.ReadUInt16BigEndian(f.AsSpan(6));
        int maxB = BinaryPrimitives.ReadUInt16BigEndian(f.AsSpan(8));
        uint value = ((uint)((r * maxR + 127) / 255) << f[10]) |
                     ((uint)((g * maxG + 127) / 255) << f[11]) |
                     ((uint)((b * maxB + 127) / 255) << f[12]);
        var result = new byte[f[0] / 8];
        for (int i = 0; i < result.Length; i++)
            result[f[2] == 0 ? i : result.Length - 1 - i] = (byte)(value >> (8 * i));
        return result;
    }

    private static byte ReverseBits(byte value)
    {
        byte reversed = 0;
        for (int i = 0; i < 8; i++) { reversed = (byte)((reversed << 1) | (value & 1)); value >>= 1; }
        return reversed;
    }

    private static void U16(byte[] buffer, int offset, int value) =>
        BinaryPrimitives.WriteUInt16BigEndian(buffer.AsSpan(offset), (ushort)value);
    private static void U32(byte[] buffer, int offset, int value) =>
        BinaryPrimitives.WriteInt32BigEndian(buffer.AsSpan(offset), value);
}
