using System.IO;
using System.Text;

namespace VncHarbor.App;

// Fixed categories and numeric metadata only: never accept an arbitrary message,
// exception text, endpoint, path, title, account, image or command line.
internal enum DiagnosticLevel { Info, Warning, Error }
internal enum DiagnosticEvent { ApplicationStarted, ApplicationStopped, ViewerOpened, ViewerClosed, Preview, PreviewRead }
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

/// <summary>Local, bounded, best-effort diagnostics. One current file and one rotated file.</summary>
internal sealed class LocalDiagnostics(string dataDirectory, int limitBytes = 256 * 1024)
{
    private static readonly UTF8Encoding Utf8 = new(false);
    private readonly string directory = Path.Combine(dataDirectory, "logs");
    private readonly object gate = new();
    private int nextSession;
    internal const string FileName = "diagnostics.log";
    internal int NewSession() => Interlocked.Increment(ref nextSession);

    internal void Write(DiagnosticLevel level, DiagnosticEvent kind, int session = 0,
        PreviewObservation observation = default, Version? viewer = null)
    {
        try
        {
            var line = FormattableString.Invariant(
                $"{DateTimeOffset.UtcNow:O} {level} {kind} session={session}");
            if (kind == DiagnosticEvent.ApplicationStarted)
                line += FormattableString.Invariant($" app={typeof(LocalDiagnostics).Assembly.GetName().Version} os={Environment.OSVersion.Version} x64={Environment.Is64BitProcess}");
            if (kind == DiagnosticEvent.ViewerOpened)
                line += " viewer=" + (viewer?.ToString() ?? "unknown");
            if (observation.Status != PreviewStatus.None)
                line += FormattableString.Invariant(
                    $" status={observation.Status} stage={observation.Stage} hr=0x{unchecked((uint)observation.HResult):X8} size={observation.Width}x{observation.Height} dpi={observation.Dpi} visible={observation.Visible} timers={observation.Timers} other={observation.OtherWindow} requested={observation.RequestedWidth}x{observation.RequestedHeight} buffer={observation.BufferWidth}x{observation.BufferHeight} resizes={observation.Resizes}");
            byte[] bytes = Utf8.GetBytes(line + "\n");
            if (bytes.Length > limitBytes) return;
            lock (gate)
            {
                Directory.CreateDirectory(directory);
                var path = Path.Combine(directory, FileName);
                var previous = path + ".1";
                // Do not follow unexpected links for log rotation or writes.
                if (IsLink(directory) || IsLink(path) || IsLink(previous)) return;
                if (File.Exists(path) && new FileInfo(path).Length + bytes.Length > limitBytes)
                {
                    File.Delete(previous);
                    if (new FileInfo(path).Length <= limitBytes) File.Move(path, previous);
                    else File.Delete(path); // discard an oversized earlier diagnostic file
                }
                using var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read);
                stream.Write(bytes);
            }
        }
        catch (Exception) { /* Diagnostics must never interrupt normal operation. */ }
    }

    private static bool IsLink(string path)
    {
        try { return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0; }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
    }
}

/// <summary>Write state changes and occasional persistent failures, not every capture.</summary>
internal sealed class PreviewDiagnosticRate
{
    private PreviewObservation? last;
    private TimeSpan lastWritten;

    internal bool ShouldWrite(PreviewObservation next, TimeSpan elapsed)
    {
        bool same = last is { } old && old.Status == next.Status && old.Stage == next.Stage &&
            old.HResult == next.HResult && old.OtherWindow == next.OtherWindow &&
            old.Visible == next.Visible && old.Timers == next.Timers;
        if (same && (next.Status == PreviewStatus.Saved || elapsed - lastWritten < TimeSpan.FromMinutes(2)))
            return false;
        last = next;
        lastWritten = elapsed;
        return true;
    }
}
