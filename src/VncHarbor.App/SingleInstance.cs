using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace VncHarbor.App;

// One manager per local catalogue. Viewer processes are independent and never
// terminated by this lease. The stale lock file is not an ownership signal;
// only the open file handle denies concurrent writers.
internal sealed class SingleInstance : IDisposable
{
    private readonly FileStream lease;
    private readonly EventWaitHandle request;
    private readonly EventWaitHandle acknowledgement;
    private RegisteredWaitHandle? listener;

    private SingleInstance(FileStream lease, EventWaitHandle request, EventWaitHandle acknowledgement)
    {
        this.lease = lease;
        this.request = request;
        this.acknowledgement = acknowledgement;
    }

    private static string LockPath(string directory) => Path.Combine(directory, ".instance.lock");
    private static string EventPrefix(string directory) => @"Local\VncHarbor." +
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(directory).ToUpperInvariant())));

    public static SingleInstance? TryAcquire(string directory)
    {
        Directory.CreateDirectory(directory);
        FileStream stream;
        try
        {
            // Read sharing is used only to tell the new foreground process
            // which manager may be granted foreground activation.
            stream = new FileStream(LockPath(directory), FileMode.OpenOrCreate,
                FileAccess.ReadWrite, FileShare.Read);
        }
        catch (IOException e) when ((e.HResult & 0xffff) is 32 or 33) { return null; }
        EventWaitHandle? request = null, ack = null;
        try
        {
            stream.SetLength(0);
            using (var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen:true))
            {
                writer.Write(Environment.ProcessId);
                writer.Flush();
                stream.Flush(true);
            }
            string prefix = EventPrefix(directory);
            request = new EventWaitHandle(false, EventResetMode.AutoReset, prefix + ".Activate");
            ack = new EventWaitHandle(false, EventResetMode.AutoReset, prefix + ".Activated");
            return new(stream, request, ack);
        }
        catch
        {
            request?.Dispose();
            ack?.Dispose();
            stream.Dispose();
            throw;
        }
    }

    public void Listen(Func<bool> activate)
    {
        listener = ThreadPool.RegisterWaitForSingleObject(request, (_, _) =>
        {
            try { if (activate()) acknowledgement.Set(); }
            catch (Exception) { /* Secondary launch times out with a clear notice. */ }
        }, null, Timeout.Infinite, executeOnlyOnce:false);
    }

    public static bool RequestActivation(string directory)
    {
        string prefix = EventPrefix(directory);
        // An instance might still be starting. Don't open a second catalogue
        // just because it has not yet created its local activation events.
        var elapsed = Stopwatch.StartNew();
        do
        {
            try
            {
                using var request = EventWaitHandle.OpenExisting(prefix + ".Activate");
                using var ack = EventWaitHandle.OpenExisting(prefix + ".Activated");
                using (var stream = new FileStream(LockPath(directory), FileMode.Open,FileAccess.Read,FileShare.ReadWrite))
                using (var reader = new BinaryReader(stream))
                {
                    int pid = reader.ReadInt32();
                    if (pid > 0) AllowSetForegroundWindow(pid);
                }
                ack.Reset();
                request.Set();
                return ack.WaitOne(TimeSpan.FromSeconds(3));
            }
            catch (WaitHandleCannotBeOpenedException) { Thread.Sleep(100); }
            catch (Exception) { return false; }
        } while (elapsed.Elapsed < TimeSpan.FromSeconds(2));
        return false;
    }

    public void Dispose()
    {
        listener?.Unregister(null);
        request.Dispose();
        acknowledgement.Dispose();
        lease.Dispose();
    }

    [DllImport("user32.dll")] private static extern bool AllowSetForegroundWindow(int processId);
}
