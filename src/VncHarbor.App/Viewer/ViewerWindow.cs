using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace VncHarbor.App;

// Keep the original process handle. Never look up by title, image name or PID alone.
internal sealed class ViewerWindow(Process process, string image)
{
    private readonly int pid = process.Id;
    private readonly long started = process.StartTime.ToUniversalTime().Ticks;
    private nint window;

    private bool Matches() => !process.HasExited && process.Id == pid &&
        process.StartTime.ToUniversalTime().Ticks == started &&
        StringComparer.OrdinalIgnoreCase.Equals(process.MainModule?.FileName, image);

    private static int Owner(nint hwnd)
    {
        GetWindowThreadProcessId(hwnd, out var id);
        return id;
    }

    private bool Owned(nint hwnd) => hwnd != 0 && IsWindowVisible(hwnd) && Owner(hwnd) == pid && !process.HasExited;

    // Only the connection ID, PID and an identity digest need to survive a clean exit.
    // No command lines, target addresses, secrets or properties left on foreign HWNDs.
    internal sealed record Ticket(Guid Id, int Pid, string Fingerprint);

    public Ticket? Snapshot(Guid id)
    {
        if (!Locate()) return null;
        var key = FormattableString.Invariant($"{id:N}/{pid}/{started}/{image.ToUpperInvariant()}/{window}");
        return new Ticket(id, pid, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key))));
    }

    public bool Locate()
    {
        if (!Matches()) return false;
        nint found = 0;
        EnumWindows((hwnd, _) =>
        {
            if (!Owned(hwnd) || !IsWindowEnabled(hwnd)) return true;
            found = hwnd;
            return false;
        }, 0);
        if (!Owned(found)) return false;
        window = found;
        return true;
    }

    public bool Activate()
    {
        if (!Locate()) return false;
        if (IsIconic(window) && Owned(window)) ShowWindowAsync(window, 9); // SW_RESTORE
        return Owned(window) && SetForegroundWindow(window);
    }

    public static ViewerLaunch? Recover(Ticket ticket, Func<string, bool> trusted)
    {
        Process? candidate = null;
        try
        {
            candidate = Process.GetProcessById(ticket.Pid);
            _ = candidate.Handle;
            var path = candidate.MainModule?.FileName ?? "";
            var identity = new ViewerWindow(candidate, path);
            // Locate enumerates this desktop. Never open a path from a saved record.
            if (identity.Snapshot(ticket.Id) == ticket && trusted(path) && identity.Matches())
                return new ViewerLaunch(candidate, Image: path);
        }
        catch (Exception) { /* A stale, inaccessible or exited process cannot be recovered. */ }
        candidate?.Dispose();
        return null;
    }

    private delegate bool WindowCallback(nint hwnd, nint data);
    [DllImport("user32.dll")] private static extern bool EnumWindows(WindowCallback callback, nint data);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint hwnd, out int id);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32.dll")] private static extern bool IsWindowEnabled(nint hwnd);
    [DllImport("user32.dll")] private static extern bool IsIconic(nint hwnd);
    [DllImport("user32.dll")] private static extern bool ShowWindowAsync(nint hwnd, int command);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(nint hwnd);
}
