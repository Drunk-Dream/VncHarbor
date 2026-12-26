using System.ComponentModel;
using System.Diagnostics;
using VncHarbor.Core;

namespace VncHarbor.App;

internal enum ViewerState { Closed, Starting, Open }

// All transitions run on the WPF dispatcher. Reserve the ID before the first await.
internal sealed class ViewerSessions(Func<ConnectionProfile, CancellationToken, Task<ViewerLaunch>> start) : IDisposable
{
    private readonly Dictionary<Guid, Process?> active = [];
    private readonly Dictionary<Guid, ViewerWindow> windows = [];
    private readonly CancellationTokenSource lifetime = new();

    internal const string Waiting = "Waiting for TigerVNC. Check its window or close it to retry.";
    public event Action<Guid, ViewerState, string?>? Changed;
    public ViewerState State(Guid id) => windows.ContainsKey(id) ? ViewerState.Open :
        active.ContainsKey(id) ? ViewerState.Starting : ViewerState.Closed;

    public void Recover(IEnumerable<Guid> ids, Func<string, bool>? trusted = null)
    {
        static bool Verified(string path)
        {
            using var image = ViewerImage.Verify(path, "Running");
            return image != null;
        }
        foreach (var (id, process, path) in ViewerWindow.Recover(ids, trusted ?? Verified))
        {
            if (!active.TryAdd(id, process)) { process.Dispose(); continue; }
            _ = WatchAsync(id, process, path);
        }
    }

    public async Task OpenAsync(ConnectionProfile profile)
    {
        var id = profile.Id;
        if (lifetime.IsCancellationRequested) return;
        if (active.TryGetValue(id, out var current))
        {
            if (current is null || current.HasExited || !windows.TryGetValue(id, out var window)) return;
            try { if (window.Activate(id)) return; }
            catch (Exception e) when (e is Win32Exception or InvalidOperationException) { }
            Changed?.Invoke(id, ViewerState.Open, "Could not bring TigerVNC forward. Check the taskbar and try again.");
            return;
        }

        active.Add(id, null);
        Changed?.Invoke(id, ViewerState.Starting, null);
        ViewerLaunch launch;
        try { launch = await start(profile, lifetime.Token); }
        catch (OperationCanceledException) { launch = new(null, "Viewer launch canceled."); }
        catch (Win32Exception e) when (e.NativeErrorCode == 1223) { launch = new(null, "Viewer launch canceled."); }
        catch (Exception) { launch = new(null, "Could not start TigerVNC. Check Viewer settings and permissions, then retry."); }

        if (lifetime.IsCancellationRequested) { launch.Process?.Dispose(); return; }
        if (launch.Process is not { } process)
        {
            active.Remove(id);
            Changed?.Invoke(id, ViewerState.Closed, launch.Notice);
            return;
        }
        active[id] = process;
        Changed?.Invoke(id, ViewerState.Starting, launch.Notice);
        _ = WatchAsync(id, process, launch.Image!);
    }

    private async Task WatchAsync(Guid id, Process process, string path)
    {
        var token = lifetime.Token;
        var notice = "Viewer closed or canceled before a window opened. Try again.";
        try
        {
            ViewerWindow? window = null;
            var elapsed = Stopwatch.StartNew();
            var warned = false;
            while (!process.HasExited)
            {
                try
                {
                    window ??= new ViewerWindow(process, path);
                    if (window.Locate(id))
                    {
                        windows[id] = window;
                        Changed?.Invoke(id, ViewerState.Open, null);
                        await process.WaitForExitAsync(token);
                        notice = process.ExitCode == 0 ? null : "TigerVNC exited unexpectedly. Check the connection and retry.";
                        break;
                    }
                }
                catch (Exception e) when (e is InvalidOperationException or Win32Exception) { }
                if (!warned && elapsed.Elapsed.TotalSeconds >= 10)
                {
                    Changed?.Invoke(id, ViewerState.Starting, Waiting);
                    warned = true;
                }
                await Task.Delay(warned ? 1000 : 120, token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception) { notice = "Could not track the TigerVNC window. Check the taskbar."; }
        finally
        {
            if (!token.IsCancellationRequested)
            {
                windows.Remove(id);
                active.Remove(id);
                process.Dispose();
                Changed?.Invoke(id, ViewerState.Closed, notice);
            }
        }
    }

    public void Dispose()
    {
        lifetime.Cancel();
        foreach (var (id, process) in active)
        {
            // The desktop HWND may have replaced an authentication dialog since launch.
            try { if (windows.TryGetValue(id, out var window)) window.Locate(id); }
            catch (Exception) { }
            process?.Dispose();
        }
        lifetime.Dispose();
    }
}
