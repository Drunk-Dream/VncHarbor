using System.IO;

namespace VncHarbor.App;

internal static class LocalDiagnosticsSmoke
{
    public static void Run()
    {
        var rate = new PreviewDiagnosticRate();
        var blocked = new PreviewObservation(PreviewStatus.AmbiguousWindows, PreviewStage.Window,
            Visible: 2, Timers: 1, OtherWindow: PreviewStatus.CaptionMismatch);
        Require(rate.ShouldWrite(blocked, TimeSpan.Zero), "First rejection must be recorded.");
        Require(!rate.ShouldWrite(blocked, TimeSpan.FromSeconds(3)), "Persistent failure must be throttled.");
        Require(rate.ShouldWrite(blocked, TimeSpan.FromMinutes(2)), "Persistent failure needs an occasional update.");
        var success = new PreviewObservation(PreviewStatus.Saved, PreviewStage.Save, Width: 1280, Height: 720);
        Require(rate.ShouldWrite(success, TimeSpan.FromMinutes(2.1)), "Recovery must be recorded immediately.");
        Require(!rate.ShouldWrite(success, TimeSpan.FromMinutes(10)), "Healthy previews must not spam the log.");
        Require(rate.ShouldWrite(blocked, TimeSpan.FromMinutes(11)), "New failure after recovery must be recorded.");

        var temp = Directory.CreateTempSubdirectory("VncHarbor-diagnostics-");
        try
        {
            const int limit = 1024;
            var log = new LocalDiagnostics(temp.FullName, limit);
            int session = log.NewSession();
            Require(session > 0 && log.NewSession() != session, "Anonymous session IDs must be distinct.");
            log.Write(DiagnosticLevel.Info, DiagnosticEvent.ApplicationStarted);
            log.Write(DiagnosticLevel.Info, DiagnosticEvent.ViewerOpened, session, viewer: new Version(1, 16, 2));
            for (int i = 0; i < 30; i++)
                log.Write(DiagnosticLevel.Warning, DiagnosticEvent.Preview, session, blocked);
            log.Write(DiagnosticLevel.Info, DiagnosticEvent.Preview, session, success);
            var logs = Path.Combine(temp.FullName, "logs");
            var files = Directory.GetFiles(logs);
            Require(files.Length == 2 && files.All(file => new FileInfo(file).Length <= limit),
                "Diagnostic rotation must bound files and total capacity.");
            var lines = File.ReadAllLines(Path.Combine(logs, LocalDiagnostics.FileName));
            Require(lines.Length > 0 && lines[^1].Contains("status=Saved") &&
                lines[^1].Contains("size=1280x720") &&
                lines.All(line => line.Contains($"session={session}")),
                "Diagnostic state and safe numeric context missing after rotation.");

            // If the local diagnostics path is blocked, it must never affect
            // normal app behavior or overwrite an unrelated file.
            var blockedRoot = Directory.CreateDirectory(Path.Combine(temp.FullName, "blocked"));
            var blockedPath = Path.Combine(blockedRoot.FullName, "logs");
            File.WriteAllText(blockedPath, "keep");
            new LocalDiagnostics(blockedRoot.FullName).Write(DiagnosticLevel.Info, DiagnosticEvent.ApplicationStarted);
            Require(File.ReadAllText(blockedPath) == "keep", "Unwritable diagnostic path changed existing data.");
        }
        finally { temp.Delete(true); }
        Console.WriteLine("Local diagnostics smoke: state-based throttling, recovery, bounded rotation and unwritable path isolation passed.");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
