using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace VncHarbor.App;

// Keep the original process handle. Never look up by title, image name or PID alone.
internal sealed class ViewerWindow(Process process, string image)
{
    private const string Managed = "VncHarbor.Managed";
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

    // The property lives on this HWND, disappearing automatically on destruction.
    // It also lets a restarted manager distinguish its windows from unrelated Viewers.
    private string Marker(Guid id, nint hwnd)
    {
        var key = FormattableString.Invariant($"{id:N}/{pid}/{started}/{image.ToUpperInvariant()}/{hwnd}");
        return "VncHarbor." + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)));
    }

    public bool Locate(Guid id)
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
        if (window != found)
        {
            window = found;
            if (SetPropW(window, Marker(id, window), 1)) SetPropW(window, Managed, 1);
        }
        return true;
    }

    public bool Activate(Guid id)
    {
        if (!Locate(id)) return false;
        if (IsIconic(window) && Owned(window)) ShowWindowAsync(window, 9); // SW_RESTORE
        return Owned(window) && SetForegroundWindow(window);
    }

    public static IEnumerable<(Guid Id, Process Process, string Image)> Recover(IEnumerable<Guid> ids, Func<string, bool> trusted)
    {
        var windows = new List<nint>();
        EnumWindows((hwnd, _) =>
        {
            if (GetPropW(hwnd, Managed) == 1 && IsWindowVisible(hwnd)) windows.Add(hwnd);
            return true;
        }, 0);
        foreach (var hwnd in windows)
        {
            Process? candidate = null;
            string path = "";
            Guid match = default;
            try
            {
                candidate = Process.GetProcessById(Owner(hwnd));
                _ = candidate.Handle;
                path = candidate.MainModule?.FileName ?? "";
                var identity = new ViewerWindow(candidate, path);
                match = ids.FirstOrDefault(id => GetPropW(hwnd, identity.Marker(id, hwnd)) == 1);
                if (match == default || !trusted(path) || !identity.Matches() || !identity.Owned(hwnd))
                    match = default;
            }
            catch (Exception) { match = default; }
            if (match != default) yield return (match, candidate!, path);
            else candidate?.Dispose();
        }
    }

    private delegate bool WindowCallback(nint hwnd, nint data);
    [DllImport("user32.dll")] private static extern bool EnumWindows(WindowCallback callback, nint data);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint hwnd, out int id);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32.dll")] private static extern bool IsWindowEnabled(nint hwnd);
    [DllImport("user32.dll")] private static extern bool IsIconic(nint hwnd);
    [DllImport("user32.dll")] private static extern bool ShowWindowAsync(nint hwnd, int command);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(nint hwnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern bool SetPropW(nint hwnd, string name, nint value);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern nint GetPropW(nint hwnd, string name);
}
