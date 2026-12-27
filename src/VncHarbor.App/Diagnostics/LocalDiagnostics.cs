using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Security;
using System.Text;
using System.Text.Json;

namespace VncHarbor.App;

// Fixed categories and numeric metadata only: never accept an arbitrary message,
// exception text, endpoint, path, title, account, image or command line.
internal enum DiagnosticLevel { Info, Warning, Error }
internal enum DiagnosticSubsystem { Application, Viewer, ManagedViewer, Storage, Credentials, Preview }
internal enum DiagnosticEvent
{
    ApplicationStarted, ApplicationStopped, ApplicationInitialization,
    ViewerDiscovery, ViewerLaunch, ViewerActivation, ViewerSelection, ViewerOpened, ViewerClosed,
    ManagedReleaseCheck, ManagedDownload, ManagedActivation, ManagedRemoval,
    SettingsRead, SettingsWrite, ConnectionRead, ConnectionWrite, SessionRecovery, SessionWrite,
    CredentialRead, CredentialWrite, CredentialDelete, CredentialHandoff,
    Preview, PreviewRead, PreviewWrite, PreviewDelete
}
internal enum DiagnosticStatus
{
    None, Started, Succeeded, Failed, Canceled, NotFound, Unavailable, Invalid, Rejected, Blocked, Recovered
}
internal enum DiagnosticError
{
    None, Io, NotFound, Unauthorized, InvalidData, Argument, InvalidOperation, Security,
    Win32, Network, Timeout, Canceled, Other
}
internal enum PreviewStage { None, Window, Support, Device, Item, FramePool, Session, Frame, Surface, Pixels, Encode, Read, Save, Display }
internal enum PreviewStatus
{
    None, Ready, NoVisibleWindow, ProcessMismatch, ProcessMetadataUnavailable, EnumerationFailed,
    AmbiguousWindows, Disabled, Minimized, OwnedWindow, CloakQueryFailed, Cloaked, WindowClassUnavailable,
    UnexpectedClass, UnverifiedTimer, CaptionUnavailable, CaptionMismatch, UnexpectedStyle, IdentityChanged,
    Unsupported, InvalidSize, FrameTimeout, FrameSizeChanged, EmptyFrame, InvalidEncodedSize,
    IncompleteRead, CaptureFailed, CaptureStalled, RevisionChanged, InvalidPng, SaveFailed, Saved,
    StoredPreviewInvalid, StoredPreviewReadFailed, TileDecodeFailed
}

internal readonly record struct PreviewObservation(PreviewStatus Status, PreviewStage Stage = PreviewStage.None,
    int HResult = 0, int Width = 0, int Height = 0, int Dpi = 0, int Visible = 0, int Timers = 0,
    PreviewStatus OtherWindow = PreviewStatus.None, int RequestedWidth = 0, int RequestedHeight = 0,
    int BufferWidth = 0, int BufferHeight = 0, int Resizes = 0);


/// <summary>One local, thread-safe, best-effort writer; current log plus two rotated files.</summary>
internal sealed class LocalDiagnostics(string dataDirectory, int limitBytes = 1024 * 1024)
{
    private static readonly UTF8Encoding Utf8 = new(false);
    private readonly string directory = Path.Combine(dataDirectory, "logs");
    private readonly object gate = new();
    private readonly Guid run = Guid.NewGuid();
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private readonly OutcomeDiagnosticRate outcomeRate = new();
    private int nextSession;
    internal const string FileName = "diagnostics.log";
    internal string LogDirectory => directory;
    internal int NewSession() => Interlocked.Increment(ref nextSession);

    private static DiagnosticSubsystem Subsystem(DiagnosticEvent kind) => kind switch
    {
        DiagnosticEvent.ApplicationStarted or DiagnosticEvent.ApplicationStopped or DiagnosticEvent.ApplicationInitialization
            => DiagnosticSubsystem.Application,
        DiagnosticEvent.ViewerDiscovery or DiagnosticEvent.ViewerLaunch or DiagnosticEvent.ViewerActivation or
            DiagnosticEvent.ViewerSelection or DiagnosticEvent.ViewerOpened or DiagnosticEvent.ViewerClosed
            => DiagnosticSubsystem.Viewer,
        DiagnosticEvent.ManagedReleaseCheck or DiagnosticEvent.ManagedDownload or DiagnosticEvent.ManagedActivation or
            DiagnosticEvent.ManagedRemoval => DiagnosticSubsystem.ManagedViewer,
        DiagnosticEvent.SettingsRead or DiagnosticEvent.SettingsWrite or DiagnosticEvent.ConnectionRead or
            DiagnosticEvent.ConnectionWrite or DiagnosticEvent.SessionRecovery or DiagnosticEvent.SessionWrite
            => DiagnosticSubsystem.Storage,
        DiagnosticEvent.CredentialRead or DiagnosticEvent.CredentialWrite or DiagnosticEvent.CredentialDelete or
            DiagnosticEvent.CredentialHandoff => DiagnosticSubsystem.Credentials,
        DiagnosticEvent.Preview or DiagnosticEvent.PreviewRead or DiagnosticEvent.PreviewWrite or
            DiagnosticEvent.PreviewDelete => DiagnosticSubsystem.Preview,
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };

    private string BaseLine(DiagnosticLevel level, DiagnosticEvent kind, int session, Version? viewer)
    {
        if (!Enum.IsDefined(level) || !Enum.IsDefined(kind)) throw new ArgumentOutOfRangeException(nameof(kind));
        var line = FormattableString.Invariant(
            $"{DateTimeOffset.UtcNow:O} {level} {kind} session={session} run={run:N} subsystem={Subsystem(kind)}");
        if (kind == DiagnosticEvent.ApplicationStarted)
            line += FormattableString.Invariant($" app={typeof(LocalDiagnostics).Assembly.GetName().Version} os={Environment.OSVersion.Version} x64={Environment.Is64BitProcess}");
        if (kind == DiagnosticEvent.ViewerOpened || viewer is not null)
            line += " viewer=" + (viewer?.ToString() ?? "unknown");
        return line;
    }

    // Preview observes an explicit, bounded set of fields; callers keep their existing
    // per-session rate state, including preserving the last verified frame.
    internal void Write(DiagnosticLevel level, DiagnosticEvent kind, int session = 0,
        PreviewObservation observation = default, Version? viewer = null)
    {
        try
        {
            var line = BaseLine(level, kind, session, viewer);
            if (observation.Status != PreviewStatus.None)
            {
                if (!Enum.IsDefined(observation.Status) || !Enum.IsDefined(observation.Stage) ||
                    !Enum.IsDefined(observation.OtherWindow)) return;
                line += FormattableString.Invariant(
                    $" status={observation.Status} stage={observation.Stage} hr=0x{unchecked((uint)observation.HResult):X8} size={observation.Width}x{observation.Height} dpi={observation.Dpi} visible={observation.Visible} timers={observation.Timers} other={observation.OtherWindow} requested={observation.RequestedWidth}x{observation.RequestedHeight} buffer={observation.BufferWidth}x{observation.BufferHeight} resizes={observation.Resizes}");
            }
            Append(line);
        }
        catch (Exception) { /* Diagnostics must never interrupt normal operation. */ }
    }

    // Business modules report only typed boundary outcomes. The exception is used
    // exclusively for a fixed category and bounded numeric codes, never its type
    // name, Message, Data, stack, inner exceptions or ToString().
    internal void WriteOutcome(DiagnosticLevel level, DiagnosticEvent kind, DiagnosticStatus status,
        Exception? error = null, int session = 0, Version? viewer = null, bool recurring = false)
    {
        try
        {
            if (!Enum.IsDefined(status)) return;
            var line = BaseLine(level, kind, session, viewer);
            var failure = SafeError.From(error);
            if (recurring && !outcomeRate.ShouldWrite(kind, session, level, status, failure, clock.Elapsed)) return;
            line += FormattableString.Invariant(
                $" status={status} error={failure.Kind} hr=0x{unchecked((uint)failure.HResult):X8} code={failure.Code}");
            Append(line);
        }
        catch (Exception) { /* Diagnostics must never interrupt normal operation. */ }
    }

    private void Append(string line)
    {
        byte[] bytes = Utf8.GetBytes(line + "\n");
        if (bytes.Length > limitBytes) return;
        lock (gate)
        {
            Directory.CreateDirectory(directory);
            var path = Path.Combine(directory, FileName);
            var first = path + ".1";
            var second = path + ".2";
            // A portable data directory may be redirected by Scoop. Never follow
            // unexpected links in the logs directory or its exact output files.
            if (IsLink(directory) || IsLink(path) || IsLink(first) || IsLink(second)) return;

            // Even oversized log files left by an older release cannot exceed
            // the current retention cap after a successful append.
            foreach (var rotated in new[] { first, second })
                if (File.Exists(rotated) && new FileInfo(rotated).Length > limitBytes)
                    File.Delete(rotated);

            if (File.Exists(path) && new FileInfo(path).Length + bytes.Length > limitBytes)
            {
                if (new FileInfo(path).Length > limitBytes)
                    File.Delete(path);
                else
                {
                    File.Delete(second);
                    if (File.Exists(first)) File.Move(first, second);
                    File.Move(path, first);
                }
            }
            using var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read);
            stream.Write(bytes);
        }
    }

    private static bool IsLink(string path)
    {
        try { return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0; }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
    }
}

// Numeric status/error fields only, independent of exception message and caller input.
internal readonly record struct SafeError(DiagnosticError Kind, int HResult = 0, int Code = 0)
{
    internal static SafeError From(Exception? error)
    {
        if (error is null) return default;
        var kind = error switch
        {
            UnauthorizedAccessException => DiagnosticError.Unauthorized,
            FileNotFoundException or DirectoryNotFoundException => DiagnosticError.NotFound,
            InvalidDataException or JsonException => DiagnosticError.InvalidData,
            IOException => DiagnosticError.Io,
            SecurityException => DiagnosticError.Security,
            ArgumentException => DiagnosticError.Argument,
            InvalidOperationException => DiagnosticError.InvalidOperation,
            Win32Exception => DiagnosticError.Win32,
            HttpRequestException => DiagnosticError.Network,
            TimeoutException => DiagnosticError.Timeout,
            OperationCanceledException => DiagnosticError.Canceled,
            _ => DiagnosticError.Other
        };
        var code = error switch
        {
            Win32Exception native => native.NativeErrorCode,
            HttpRequestException { StatusCode: { } status } => (int)status,
            _ => 0
        };
        return new(kind, error.HResult, code);
    }
}

/// <summary>Log meaningful state changes and persistent failures at most every two minutes.</summary>
internal sealed class DiagnosticRate<T> where T : struct
{
    private readonly object gate = new();
    private T? last;
    private TimeSpan lastWritten;

    internal bool ShouldWrite(T next, bool recurringFailure, TimeSpan elapsed)
    {
        lock (gate)
        {
            if (last is { } old && EqualityComparer<T>.Default.Equals(old, next) &&
                (!recurringFailure || elapsed - lastWritten < TimeSpan.FromMinutes(2)))
                return false;
            last = next;
            lastWritten = elapsed;
            return true;
        }
    }
}

// Shared writer polling states are bounded to a fixed number of event/session
// keys. Explicit actions bypass this; different events/sessions never collide.
internal sealed class OutcomeDiagnosticRate
{
    private const int MaxKeys = 256;
    private readonly object gate = new();
    private readonly Dictionary<(DiagnosticEvent Kind, int Session), DiagnosticRate<Outcome>> rates = [];
    private readonly record struct Outcome(DiagnosticLevel Level, DiagnosticStatus Status, SafeError Error);

    internal bool ShouldWrite(DiagnosticEvent kind, int session, DiagnosticLevel level,
        DiagnosticStatus status, SafeError error, TimeSpan elapsed)
    {
        lock (gate)
        {
            var key = (kind, session);
            if (!rates.TryGetValue(key, out var rate))
            {
                if (rates.Count >= MaxKeys) rates.Remove(rates.Keys.First());
                rates[key] = rate = new();
            }
            bool repeat = status is DiagnosticStatus.Failed or DiagnosticStatus.NotFound or
                DiagnosticStatus.Unavailable or DiagnosticStatus.Invalid or DiagnosticStatus.Rejected or DiagnosticStatus.Blocked;
            return rate.ShouldWrite(new(level, status, error), repeat, elapsed);
        }
    }
}

internal sealed class PreviewDiagnosticRate
{
    private readonly record struct State(PreviewStatus Status, PreviewStage Stage, int HResult,
        PreviewStatus OtherWindow, int Visible, int Timers);
    private readonly DiagnosticRate<State> rate = new();

    internal bool ShouldWrite(PreviewObservation next, TimeSpan elapsed) =>
        rate.ShouldWrite(new(next.Status, next.Stage, next.HResult, next.OtherWindow, next.Visible, next.Timers),
            next.Status != PreviewStatus.Saved, elapsed);
}
