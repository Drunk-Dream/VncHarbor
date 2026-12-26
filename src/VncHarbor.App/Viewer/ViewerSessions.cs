using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using VncHarbor.Core;

namespace VncHarbor.App;

internal enum ViewerState { Closed, Starting, Open }

// All transitions run on the WPF dispatcher. Reserve the ID before the first await.
internal sealed class ViewerSessions(Func<ConnectionProfile, CancellationToken, Task<ViewerLaunch>> start,
    string? directory = null, PreviewStore? previews = null) : IDisposable
{
    private readonly Dictionary<Guid, Process?> active = [];
    private readonly Dictionary<Guid, ViewerWindow> windows = [];
    private readonly Dictionary<Guid, ConnectionProfile> accounts = [];
    private readonly Dictionary<Guid, string> launchPaths = [];
    private readonly CancellationTokenSource lifetime = new();

    internal const string Waiting = "Waiting for TigerVNC. Check its window or close it to retry.";
    public event Action<Guid, ViewerState, string?>? Changed;
    public ViewerState State(Guid id) => windows.ContainsKey(id) ? ViewerState.Open :
        active.ContainsKey(id) ? ViewerState.Starting : ViewerState.Closed;

    private string Tickets => Path.Combine(directory!, "sessions.json");

    public void Recover(IEnumerable<ConnectionProfile> profiles, Func<string, bool>? trusted = null)
    {
        static bool Verified(string path)
        {
            using var image = ViewerImage.Verify(path, "Running");
            return image != null;
        }
        if (directory == null || !File.Exists(Tickets)) return;
        ViewerWindow.Ticket?[] tickets;
        try { tickets = JsonSerializer.Deserialize<ViewerWindow.Ticket?[]>(File.ReadAllBytes(Tickets)) ?? []; }
        catch (Exception) { return; }
        var known = profiles.ToDictionary(p => p.Id);
        foreach (var ticket in tickets)
        {
            if (ticket == null || !known.TryGetValue(ticket.Id, out var profile) || active.ContainsKey(ticket.Id)) continue;
            if (ViewerWindow.Recover(ticket, profile, trusted ?? Verified) is not { Process: { } process } launch) continue;
            active.Add(ticket.Id, process);
            accounts[ticket.Id] = profile;
            launchPaths[ticket.Id] = launch.Image!;
            _ = WatchAsync(profile, process, launch.Image!);
        }
    }

    public async Task OpenAsync(ConnectionProfile profile, bool manual = false)
    {
        var id = profile.Id;
        if (lifetime.IsCancellationRequested) return;
        if (active.TryGetValue(id, out var current))
        {
            if (manual)
            {
                Changed?.Invoke(id, State(id), "Close the existing Viewer before connecting manually.");
                return;
            }
            if (current is null || current.HasExited || !windows.TryGetValue(id, out var window)) return;
            try { if (window.Activate()) return; }
            catch (Exception e) when (e is Win32Exception or InvalidOperationException) { }
            Changed?.Invoke(id, ViewerState.Open, "Could not bring TigerVNC forward. Check the taskbar and try again.");
            return;
        }

        active.Add(id, null);
        Changed?.Invoke(id, ViewerState.Starting, null);
        ViewerLaunch launch;
        try { launch = await start(manual ? profile with { RememberPassword = false, CredentialId = null } : profile, lifetime.Token); }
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
        accounts[id] = profile;
        launchPaths[id] = launch.Image!;
        Changed?.Invoke(id, ViewerState.Starting, launch.Notice);
        _ = WatchAsync(profile, process, launch.Image!);
    }

    private async Task WatchAsync(ConnectionProfile profile, Process process, string path)
    {
        var id = profile.Id;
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
                    if (window.Locate())
                    {
                        windows[id] = window;
                        Changed?.Invoke(id, ViewerState.Open, null);
                        if (previews != null) _ = CaptureLoopAsync(profile, window, token);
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
                accounts.Remove(id);
                launchPaths.Remove(id);
                process.Dispose();
                Changed?.Invoke(id, ViewerState.Closed, notice);
            }
        }
    }

    private async Task CaptureLoopAsync(ConnectionProfile profile, ViewerWindow identity, CancellationToken token)
    {
        var id = profile.Id;
        if (previews == null) return;
        try
        {
            // Window discovery may first see an authentication dialog. Do not
            // start WGC until the actual desktop window is positively identified.
            await Task.Delay(TimeSpan.FromSeconds(3), token);
            while (!token.IsCancellationRequested &&
                windows.TryGetValue(id, out var current) && ReferenceEquals(current, identity))
            {
                var hwnd = identity.DesktopHandle();
                if (hwnd != 0)
                {
                    var revision = previews.Revision(id);
                    try
                    {
                        var snapshot = await Task.Run(() => WindowsPreviewCapture.CaptureAsync(identity, hwnd, token), token);
                        if (!token.IsCancellationRequested && snapshot != null &&
                            windows.TryGetValue(id, out current) && ReferenceEquals(current, identity) &&
                            identity.DesktopHandle() == hwnd)
                            previews.Save(profile, snapshot, revision);
                    }
                    catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
                    catch (Exception) { /* Capture unavailable: leave the previous local image untouched. */ }
                }
                await Task.Delay(TimeSpan.FromSeconds(hwnd == 0 ? 3 : 20), token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    public void Dispose()
    {
        if (lifetime.IsCancellationRequested) return;
        lifetime.Cancel();
        if (directory != null)
        {
            var tickets = new List<ViewerWindow.Ticket>();
            foreach (var (id, process) in active)
            {
                // A launched Viewer may not have shown a window yet, or it
                // may replace the login dialog after manager exit.
                try
                {
                    if (process != null && accounts.TryGetValue(id, out var profile) &&
                        launchPaths.TryGetValue(id, out var path) && new ViewerWindow(process, path).Snapshot(profile) is { } ticket)
                        tickets.Add(ticket);
                }
                catch (Exception) { }
            }
            try
            {
                if (tickets.Count == 0) File.Delete(Tickets);
                else
                {
                    var temporary = Tickets + "." + Guid.NewGuid().ToString("N");
                    try
                    {
                        File.WriteAllBytes(temporary, JsonSerializer.SerializeToUtf8Bytes(tickets));
                        File.Move(temporary, Tickets, true);
                    }
                    finally { File.Delete(temporary); }
                }
            }
            catch (Exception) { /* Recovery is best effort. Never hold up exit. */ }
        }
        foreach (var process in active.Values) process?.Dispose();
        lifetime.Dispose();
    }
}
