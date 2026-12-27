using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using VncHarbor.Core;

namespace VncHarbor.App;

internal enum ViewerState { Closed, Starting, Open }

// All transitions run on the WPF dispatcher. Reserve the ID before the first await.
internal sealed class ViewerSessions(Func<ConnectionProfile, CancellationToken, Task<ViewerLaunch>> start,
    string? directory = null, PreviewStore? previews = null, LocalDiagnostics? diagnostics = null) : IDisposable
{
    private readonly Dictionary<Guid, Process?> active = [];
    private readonly Dictionary<Guid, ViewerWindow> windows = [];
    private readonly Dictionary<Guid, ConnectionProfile> accounts = [];
    private readonly Dictionary<Guid, string> launchPaths = [];
    private readonly Dictionary<Guid, int> diagnosticSessions = [];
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
        catch (Exception ex)
        {
            diagnostics?.WriteOutcome(DiagnosticLevel.Warning, DiagnosticEvent.SessionRecovery, DiagnosticStatus.Failed, ex);
            return;
        }
        var known = profiles.ToDictionary(p => p.Id);
        foreach (var ticket in tickets)
        {
            if (ticket == null || !known.TryGetValue(ticket.Id, out var profile) || active.ContainsKey(ticket.Id)) continue;
            if (ViewerWindow.Recover(ticket, profile, trusted ?? Verified) is not { Process: { } process } launch) continue;
            active.Add(ticket.Id, process);
            accounts[ticket.Id] = profile;
            launchPaths[ticket.Id] = launch.Image!;
            int session = diagnostics?.NewSession() ?? 0;
            diagnosticSessions[ticket.Id] = session;
            diagnostics?.WriteOutcome(DiagnosticLevel.Info, DiagnosticEvent.SessionRecovery, DiagnosticStatus.Recovered, session: session);
            _ = WatchAsync(profile, process, launch.Image!, session);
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
            try
            {
                if (window.Activate())
                {
                    diagnostics?.WriteOutcome(DiagnosticLevel.Info, DiagnosticEvent.ViewerActivation, DiagnosticStatus.Succeeded,
                        session: diagnosticSessions.GetValueOrDefault(id));
                    return;
                }
                diagnostics?.WriteOutcome(DiagnosticLevel.Warning, DiagnosticEvent.ViewerActivation, DiagnosticStatus.Failed,
                    session: diagnosticSessions.GetValueOrDefault(id));
            }
            catch (Exception e) when (e is Win32Exception or InvalidOperationException)
            {
                diagnostics?.WriteOutcome(DiagnosticLevel.Warning, DiagnosticEvent.ViewerActivation, DiagnosticStatus.Failed, e,
                    session: diagnosticSessions.GetValueOrDefault(id));
            }
            Changed?.Invoke(id, ViewerState.Open, "Could not bring TigerVNC forward. Check the taskbar and try again.");
            return;
        }

        active.Add(id, null);
        int session = diagnostics?.NewSession() ?? 0;
        diagnosticSessions[id] = session;
        diagnostics?.WriteOutcome(DiagnosticLevel.Info, DiagnosticEvent.ViewerLaunch, DiagnosticStatus.Started, session: session);
        Changed?.Invoke(id, ViewerState.Starting, null);
        ViewerLaunch launch;
        Exception? launchError = null;
        try { launch = await start(manual ? profile with { RememberPassword = false, CredentialId = null } : profile, lifetime.Token); }
        catch (OperationCanceledException) { launch = new(null, "Viewer launch canceled.", Outcome: DiagnosticStatus.Canceled); }
        catch (Win32Exception e) when (e.NativeErrorCode == 1223) { launch = new(null, "Viewer launch canceled.", Outcome: DiagnosticStatus.Canceled); }
        catch (Exception ex)
        {
            launchError = ex;
            launch = new(null, "Could not start TigerVNC. Check Viewer settings and permissions, then retry.", Outcome: DiagnosticStatus.Failed);
        }

        if (lifetime.IsCancellationRequested)
        {
            diagnostics?.WriteOutcome(DiagnosticLevel.Info, DiagnosticEvent.ViewerLaunch, DiagnosticStatus.Canceled, session: session);
            launch.Process?.Dispose();
            return;
        }
        if (launch.Process is not { } process)
        {
            diagnostics?.WriteOutcome(launch.Outcome == DiagnosticStatus.Canceled ? DiagnosticLevel.Info : DiagnosticLevel.Warning,
                DiagnosticEvent.ViewerLaunch, launch.Outcome, launchError, session: session);
            diagnosticSessions.Remove(id);
            active.Remove(id);
            Changed?.Invoke(id, ViewerState.Closed, launch.Notice);
            return;
        }
        active[id] = process;
        accounts[id] = profile;
        launchPaths[id] = launch.Image!;
        diagnostics?.WriteOutcome(DiagnosticLevel.Info, DiagnosticEvent.ViewerLaunch, DiagnosticStatus.Succeeded, session: session);
        Changed?.Invoke(id, ViewerState.Starting, launch.Notice);
        _ = WatchAsync(profile, process, launch.Image!, session);
    }

    private async Task WatchAsync(ConnectionProfile profile, Process process, string path, int diagnosticSession)
    {
        var id = profile.Id;
        var token = lifetime.Token;
        var notice = "Viewer closed or canceled before a window opened. Try again.";
        bool opened = false;
        Exception? watchError = null;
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
                        opened = true;
                        diagnostics?.Write(DiagnosticLevel.Info, DiagnosticEvent.ViewerOpened, diagnosticSession,
                            viewer: SafeViewerVersion(path));
                        if (previews != null) _ = CaptureLoopAsync(profile, window, diagnosticSession, token);
                        await process.WaitForExitAsync(token);
                        notice = process.ExitCode == 0 ? null : "TigerVNC exited unexpectedly. Check the connection and retry.";
                        break;
                    }
                }
                catch (Exception e) when (e is InvalidOperationException or Win32Exception) { }
                if (!warned && elapsed.Elapsed.TotalSeconds >= 10)
                {
                    Changed?.Invoke(id, ViewerState.Starting, Waiting);
                    diagnostics?.WriteOutcome(DiagnosticLevel.Warning, DiagnosticEvent.ViewerLaunch, DiagnosticStatus.Unavailable, session: diagnosticSession);
                    warned = true;
                }
                await Task.Delay(warned ? 1000 : 120, token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) { watchError = ex; notice = "Could not track the TigerVNC window. Check the taskbar."; }
        finally
        {
            if (!token.IsCancellationRequested)
            {
                // Manager shutdown detaches a Viewer; it is not a Viewer close.
                diagnostics?.WriteOutcome(notice == null ? DiagnosticLevel.Info : DiagnosticLevel.Warning,
                    DiagnosticEvent.ViewerClosed, notice == null ? DiagnosticStatus.Succeeded
                        : opened ? DiagnosticStatus.Failed : DiagnosticStatus.Unavailable, watchError, session: diagnosticSession);
                diagnosticSessions.Remove(id);
                windows.Remove(id);
                active.Remove(id);
                accounts.Remove(id);
                launchPaths.Remove(id);
                process.Dispose();
                Changed?.Invoke(id, ViewerState.Closed, notice);
            }
        }
    }

    private static Version? SafeViewerVersion(string path)
    {
        try
        {
            var info = FileVersionInfo.GetVersionInfo(path);
            return Version.TryParse(info.ProductVersion, out var version) ? version : null;
        }
        catch (Exception) { return null; }
    }

    private async Task CaptureLoopAsync(ConnectionProfile profile, ViewerWindow identity, int diagnosticSession,
        CancellationToken token)
    {
        var id = profile.Id;
        if (previews == null) return;
        var rate = new PreviewDiagnosticRate();
        var elapsed = Stopwatch.StartNew();
        void Report(PreviewObservation observation)
        {
            if (diagnostics == null || !rate.ShouldWrite(observation, elapsed.Elapsed)) return;
            var level = observation.Status switch
            {
                PreviewStatus.Saved or PreviewStatus.Minimized or PreviewStatus.NoVisibleWindow or
                    PreviewStatus.Disabled or PreviewStatus.RevisionChanged => DiagnosticLevel.Info,
                PreviewStatus.CaptureFailed or PreviewStatus.SaveFailed => DiagnosticLevel.Error,
                _ => DiagnosticLevel.Warning
            };
            diagnostics.Write(level, DiagnosticEvent.Preview, diagnosticSession, observation);
        }
        try
        {
            // Window discovery may first see an authentication dialog. Do not
            // start WGC until the actual desktop window is positively identified.
            await Task.Delay(TimeSpan.FromSeconds(3), token);
            while (!token.IsCancellationRequested &&
                windows.TryGetValue(id, out var current) && ReferenceEquals(current, identity))
            {
                var inspection = identity.InspectDesktop();
                var hwnd = inspection.Handle;
                var windowObservation = inspection.Observation;
                PreviewObservation WithWindow(PreviewObservation value) => value with
                {
                    Dpi = windowObservation.Dpi, Visible = windowObservation.Visible,
                    Timers = windowObservation.Timers, OtherWindow = windowObservation.OtherWindow,
                    Width = value.Width == 0 ? windowObservation.Width : value.Width,
                    Height = value.Height == 0 ? windowObservation.Height : value.Height
                };
                if (hwnd == 0) Report(windowObservation);
                else
                {
                    var revision = previews.Revision(id);
                    int stage = (int)PreviewStage.Support;
                    try
                    {
                        var work = Task.Run(() => WindowsPreviewCapture.CaptureAsync(identity, hwnd, token,
                            phase => Volatile.Write(ref stage, (int)phase)), token);
                        // Detect a driver/WinRT await that never finishes. Do not
                        // spawn another graphics session while this one is live.
                        if (diagnostics != null &&
                            await Task.WhenAny(work, Task.Delay(TimeSpan.FromSeconds(10), token)) != work &&
                            !token.IsCancellationRequested)
                            Report(WithWindow(new(PreviewStatus.CaptureStalled, (PreviewStage)Volatile.Read(ref stage))));
                        var result = await work;
                        if (result.Snapshot == null) Report(WithWindow(result.Observation));
                        else if (!token.IsCancellationRequested &&
                            windows.TryGetValue(id, out current) && ReferenceEquals(current, identity))
                        {
                            if (identity.DesktopHandle() != hwnd)
                                Report(WithWindow(new(PreviewStatus.IdentityChanged, PreviewStage.Save)));
                            else
                            {
                                try
                                {
                                    var saved = previews.Save(profile, result.Snapshot, revision);
                                    Report(WithWindow(result.Observation with { Status = saved, Stage = PreviewStage.Save }));
                                }
                                catch (Exception ex)
                                {
                                    Report(WithWindow(result.Observation with { Status = PreviewStatus.SaveFailed, Stage = PreviewStage.Save, HResult = ex.HResult }));
                                }
                            }
                        }
                    }
                    catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
                    catch (Exception ex)
                    {
                        Report(WithWindow(new(PreviewStatus.CaptureFailed, (PreviewStage)Volatile.Read(ref stage), ex.HResult)));
                    }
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
                diagnostics?.WriteOutcome(DiagnosticLevel.Info, DiagnosticEvent.SessionWrite, DiagnosticStatus.Succeeded);
            }
            catch (Exception ex)
            {
                diagnostics?.WriteOutcome(DiagnosticLevel.Warning, DiagnosticEvent.SessionWrite, DiagnosticStatus.Failed, ex);
                /* Recovery is best effort. Never hold up exit. */
            }
        }
        foreach (var process in active.Values) process?.Dispose();
        lifetime.Dispose();
    }
}
