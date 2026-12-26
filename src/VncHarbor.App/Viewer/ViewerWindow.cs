using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using VncHarbor.Core;

namespace VncHarbor.App;

// Keep the original process handle. Never look up by title, image name or PID alone.
internal sealed class ViewerWindow(Process process, string image)
{
    private readonly int pid = process.Id;
    private readonly long started = process.StartTime.ToUniversalTime().Ticks;
    private readonly int session = process.SessionId;
    private static readonly int managerSession = CurrentSession();

    private static int CurrentSession()
    {
        using var current = Process.GetCurrentProcess();
        return current.SessionId;
    }
    private nint window;
    internal nint LocatedHandle => window;

    private bool Matches() => !process.HasExited && process.Id == pid &&
        process.StartTime.ToUniversalTime().Ticks == started && process.SessionId == session && session == managerSession &&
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

    public Ticket? Snapshot(ConnectionProfile profile)
    {
        // Process identity survives authentication-dialog replacement and a
        // Viewer that's still opening. Every actual window operation still
        // enumerates this desktop and checks ownership separately.
        if (!Matches()) return null;
        var key = FormattableString.Invariant($"v2/{profile.Id:N}/{ConnectionAccount.Digest(profile)}/{pid}/{started}/{session}/{image.ToUpperInvariant()}");
        return new Ticket(profile.Id, pid, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key))));
    }

    public bool Locate()
    {
        if (!Matches()) return false;
        nint found = 0;
        EnumWindows((hwnd, _) =>
        {
            if (!Owned(hwnd) || !IsWindowEnabled(hwnd) || IsTimerInfrastructure(hwnd)) return true;
            found = hwnd;
            return false;
        }, 0);
        if (!Owned(found) || IsTimerInfrastructure(found)) return false;
        window = found;
        return true;
    }

    // Upstream vncviewer sets the Windows class to "vncviewer". DesktopWindow
    // is constructed only after ServerInit (CConn::initDone), and gives itself
    // the server-name + " - TigerVNC" caption. Login, certificate and failure
    // dialogs do not have that caption or a resizable desktop window.
    // A PID with multiple visible UI windows is ambiguous: retain the old preview.
    // FLTK also creates a shown, zero/one-pixel timer HWND, which has no UI.
    public nint DesktopHandle()
    {
        try
        {
            if (!Matches()) return 0;
            nint found = 0;
            int visible = 0;
            EnumWindows((hwnd, _) =>
            {
                if (!Owned(hwnd) || IsTimerInfrastructure(hwnd)) return true;
                visible++;
                if (visible > 1) return false;
                if (DesktopWindow(hwnd)) found = hwnd;
                return true;
            }, 0);
            return visible == 1 && found != 0 && Matches() && Owned(found) &&
                DesktopWindow(found) ? found : 0;
        }
        catch (Exception) { return 0; }
    }

    // Actual TigerVNC on Windows uses FLTK's message timer. In FLTK 1.3
    // (Fl_win32.cxx, repeat_timeout), FLTimer is a 0x0 or 1x1 unnamed
    // WS_POPUP/WS_EX_TOOLWINDOW shown without activation. It must not
    // count as visible desktop UI or become the activation target.
    // Keep every other visible window ambiguous, even a larger/titled
    // window of this same class. Unknown or failed metadata is not ignored.
    private static bool IsTimerInfrastructure(nint hwnd)
    {
        var cls = new StringBuilder(128);
        var title = new StringBuilder(2);
        if (GetClassName(hwnd, cls, cls.Capacity) == 0 ||
            !StringComparer.Ordinal.Equals(cls.ToString(), "FLTimer") ||
            GetWindowText(hwnd, title, title.Capacity) != 0 ||
            GetWindow(hwnd, 4) != 0 ||
            !GetWindowRect(hwnd, out var bounds)) return false;
        long style = GetWindowLongPtr(hwnd, -16).ToInt64();
        long extended = GetWindowLongPtr(hwnd, -20).ToInt64();
        // Allow one physical pixel (up to two pixels under DPI virtualization).
        long width = (long)bounds.Right - bounds.Left, height = (long)bounds.Bottom - bounds.Top;
        return (style & 0x80000000L) != 0 && (style & 0x00c40000L) == 0 &&
            (extended & 0x80L) != 0 && width is >= 0 and <= 2 && height is >= 0 and <= 2;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { public int Left, Top, Right, Bottom; }

    private static bool DesktopWindow(nint hwnd)
    {
        if (!IsWindowEnabled(hwnd) || IsIconic(hwnd) || GetWindow(hwnd, 4) != 0) return false; // GW_OWNER
        if (DwmGetWindowAttribute(hwnd, 14, out int cloaked, sizeof(int)) != 0 || cloaked != 0) return false;
        var cls = new StringBuilder(128);
        var caption = new StringBuilder(512);
        if (GetClassName(hwnd, cls, cls.Capacity) == 0 ||
            !StringComparer.OrdinalIgnoreCase.Equals(cls.ToString(), "vncviewer") ||
            GetWindowText(hwnd, caption, caption.Capacity) == 0 ||
            !DesktopCaption(caption.ToString())) return false;
        long style = GetWindowLongPtr(hwnd, -16).ToInt64();
        return (style & 0x00040000L) != 0 || // WS_THICKFRAME
            (style & 0x80000000L) != 0 && (style & 0x00c00000L) == 0; // full screen popup without caption
    }

    private static bool DesktopCaption(string caption)
    {
        int suffix = caption.LastIndexOf("TigerVNC", StringComparison.Ordinal);
        if (suffix <= 0) return false;
        string prefix = caption[..suffix].TrimEnd();
        if (prefix.Length == 0 || prefix[^1] is not ('-' or '–' or '—')) return false;
        string tail = caption[(suffix + "TigerVNC".Length)..];
        // Translated keyboard-grabbed parenthesis; base suffix remains TigerVNC.
        return tail.Length == 0 || tail.StartsWith(" (", StringComparison.Ordinal) && tail.EndsWith(')');
    }

    public bool Activate()
    {
        if (!Locate()) return false;
        if (IsIconic(window) && Owned(window)) ShowWindowAsync(window, 9); // SW_RESTORE
        return Owned(window) && SetForegroundWindow(window);
    }

    public static ViewerLaunch? Recover(Ticket ticket, ConnectionProfile profile, Func<string, bool> trusted)
    {
        Process? candidate = null;
        try
        {
            candidate = Process.GetProcessById(ticket.Pid);
            _ = candidate.Handle;
            var path = candidate.MainModule?.FileName ?? "";
            var identity = new ViewerWindow(candidate, path);
            // Verify the live process, session and associated connection, not a
            // transient HWND. WatchAsync later locates windows on this desktop.
            // Old HWND-bound tickets fail the new digest and are safely ignored.
            if (identity.Snapshot(profile) == ticket && trusted(path) && identity.Matches())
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
    [DllImport("user32.dll")] private static extern nint GetWindow(nint hwnd, uint command);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint hwnd, out Rect bounds);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern nint GetWindowLongPtr(nint hwnd, int index);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(nint hwnd, StringBuilder name, int capacity);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(nint hwnd, StringBuilder text, int capacity);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(nint hwnd, int attribute, out int value, int size);
}
