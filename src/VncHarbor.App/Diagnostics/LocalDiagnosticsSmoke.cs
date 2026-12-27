using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;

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

        var genericRate = new OutcomeDiagnosticRate();
        bool Recurring(DiagnosticEvent kind, int session, DiagnosticStatus status, TimeSpan elapsed) =>
            genericRate.ShouldWrite(kind, session, DiagnosticLevel.Warning, status,
                status == DiagnosticStatus.Failed ? new SafeError(DiagnosticError.Io, 123) : default, elapsed);
        Require(Recurring(DiagnosticEvent.SettingsWrite, 0, DiagnosticStatus.Failed, TimeSpan.Zero) &&
            !Recurring(DiagnosticEvent.SettingsWrite, 0, DiagnosticStatus.Failed, TimeSpan.FromSeconds(5)),
            "First recurring failure must be recorded, identical failure throttled.");
        Require(Recurring(DiagnosticEvent.ConnectionWrite, 0, DiagnosticStatus.Failed, TimeSpan.FromSeconds(5)) &&
            Recurring(DiagnosticEvent.SettingsWrite, 1, DiagnosticStatus.Failed, TimeSpan.FromSeconds(5)),
            "Different event/subsystem and session keys must remain independent.");
        Require(Recurring(DiagnosticEvent.SettingsWrite, 0, DiagnosticStatus.Failed, TimeSpan.FromMinutes(2)) &&
            Recurring(DiagnosticEvent.SettingsWrite, 0, DiagnosticStatus.Succeeded, TimeSpan.FromMinutes(2.1)) &&
            !Recurring(DiagnosticEvent.SettingsWrite, 0, DiagnosticStatus.Succeeded, TimeSpan.FromMinutes(5)) &&
            Recurring(DiagnosticEvent.SettingsWrite, 0, DiagnosticStatus.Failed, TimeSpan.FromMinutes(6)),
            "Recurring storage failures, recovery, and later failure must remain observable.");

        var temp = Directory.CreateTempSubdirectory("VncHarbor-diagnostics-");
        try
        {
            VerifySafeRecords(Path.Combine(temp.FullName, "records"));
            VerifyConcurrentWrites(Path.Combine(temp.FullName, "concurrent"));
            VerifyRotation(Path.Combine(temp.FullName, "rotation"), blocked, success);

            // If the local diagnostics path is blocked, it must never affect
            // normal app behavior or overwrite an unrelated file.
            var blockedRoot = Directory.CreateDirectory(Path.Combine(temp.FullName, "blocked"));
            var blockedPath = Path.Combine(blockedRoot.FullName, "logs");
            File.WriteAllText(blockedPath, "keep");
            var blockedLog = new LocalDiagnostics(blockedRoot.FullName);
            blockedLog.Write(DiagnosticLevel.Info, DiagnosticEvent.ApplicationStarted);
            blockedLog.WriteOutcome(DiagnosticLevel.Error, DiagnosticEvent.SettingsWrite, DiagnosticStatus.Failed,
                new IOException("fixture private path"));
            Require(File.ReadAllText(blockedPath) == "keep", "Unwritable diagnostic path changed existing data.");
        }
        finally { temp.Delete(true); }
        Console.WriteLine("Local diagnostics smoke: typed privacy, run/session correlation, concurrency, state-based throttling, recovery, bounded rotation and unwritable path isolation passed.");
    }

    private sealed class FixtureSecretException : Exception
    {
        internal FixtureSecretException(string message) : base(message) { HResult = unchecked((int)0x80004005); }
    }

    private static void VerifySafeRecords(string root)
    {
        var log = new LocalDiagnostics(root);
        int session = log.NewSession();
        Require(session > 0 && log.NewSession() != session, "Anonymous session IDs must be distinct.");
        log.Write(DiagnosticLevel.Info, DiagnosticEvent.ApplicationStarted);
        log.Write(DiagnosticLevel.Info, DiagnosticEvent.ViewerOpened, session, viewer: new Version(1, 16, 2));

        // Simulate sensitive exception content, including a custom type and Data
        // entry. Only fixed categories/codes may be emitted, never exception text.
        const string secret = "fixture-private-token server.example:5900 C:\\Users\\private\\Viewer.exe";
        var failure = new FixtureSecretException(secret);
        failure.Data["fixture-private-user"] = "fixture-private-title";
        log.WriteOutcome(DiagnosticLevel.Error, DiagnosticEvent.CredentialRead, DiagnosticStatus.Failed,
            failure, session, recurring: true);
        log.WriteOutcome(DiagnosticLevel.Error, DiagnosticEvent.CredentialRead, DiagnosticStatus.Failed,
            failure, session, recurring: true);
        log.WriteOutcome(DiagnosticLevel.Info, DiagnosticEvent.CredentialRead, DiagnosticStatus.Succeeded,
            session: session, recurring: true);
        log.WriteOutcome(DiagnosticLevel.Info, DiagnosticEvent.CredentialRead, DiagnosticStatus.Succeeded,
            session: session, recurring: true);
        // An explicit operation is a meaningful attempt even if two calls have
        // identical outcomes.
        for (int i = 0; i < 2; i++)
            log.WriteOutcome(DiagnosticLevel.Warning, DiagnosticEvent.SettingsWrite, DiagnosticStatus.Failed,
                new IOException(secret));

        log.WriteOutcome(DiagnosticLevel.Error, DiagnosticEvent.ViewerLaunch, DiagnosticStatus.Failed,
            new Win32Exception(5, secret), session);
        log.WriteOutcome(DiagnosticLevel.Warning, DiagnosticEvent.ManagedDownload, DiagnosticStatus.Failed,
            new HttpRequestException(secret, null, HttpStatusCode.ServiceUnavailable));
        var path = Path.Combine(log.LogDirectory, LocalDiagnostics.FileName);
        var lines = File.ReadAllLines(path);
        Require(lines.Length == 8, "Writer must throttle recurring outcomes but keep explicit operation attempts.");
        Require(lines[0].Contains("subsystem=Application") && lines[0].Contains("app=") &&
            lines[1].Contains("ViewerOpened") && lines[1].Contains("viewer=1.16.2") &&
            lines[2].Contains("subsystem=Credentials") && lines[2].Contains("status=Failed") &&
            lines[2].Contains("error=Other") && lines[2].Contains("hr=0x80004005") &&
            lines[3].Contains("status=Succeeded") && lines[4].Contains("error=Io") &&
            lines[6].Contains("error=Win32") && lines[6].Contains("code=5") &&
            lines[7].Contains("error=Network") && lines[7].Contains("code=503"),
            "Typed lifecycle, failure and recovery records lack stable context.");
        string text = string.Join("\n", lines);
        Require(!text.Contains("fixture-private", StringComparison.OrdinalIgnoreCase) &&
            !text.Contains("server.example") && !text.Contains("C:\\Users") &&
            !text.Contains(nameof(FixtureSecretException)),
            "Diagnostic text leaked exception content or a custom type name.");

        var run = RunOf(lines[0]);
        Require(lines.All(line => RunOf(line) == run), "Records from one writer must share a per-run correlation ID.");
        var nextRun = new LocalDiagnostics(root);
        nextRun.Write(DiagnosticLevel.Info, DiagnosticEvent.ApplicationStarted);
        Require(RunOf(File.ReadAllLines(path)[^1]) != run, "Run correlation must be freshly anonymous after restart.");
    }

    private static void VerifyConcurrentWrites(string root)
    {
        // A capacity large enough to avoid rotation here permits an exact count
        // and detects interleaved/partial records independently of retention.
        const int total = 120;
        var log = new LocalDiagnostics(root);
        Parallel.For(0, total, _ => log.WriteOutcome(DiagnosticLevel.Info, DiagnosticEvent.ViewerLaunch,
            DiagnosticStatus.Succeeded, session: log.NewSession()));
        var lines = File.ReadAllLines(Path.Combine(log.LogDirectory, LocalDiagnostics.FileName));
        Require(lines.Length == total && lines.All(line => line.Contains("ViewerLaunch") &&
            line.Contains("subsystem=Viewer") && line.Contains("status=Succeeded") &&
            DateTimeOffset.TryParseExact(line.Split(' ')[0], "O", CultureInfo.InvariantCulture, DateTimeStyles.None, out _)),
            "Concurrent records were missing, fragmented, or malformed.");
        Require(lines.Select(line => Field(line, "session=")).Distinct().Count() == total &&
            lines.Select(RunOf).Distinct().Count() == 1,
            "Concurrent records lost unique session or shared run correlation.");

        int recurringSession = log.NewSession();
        Parallel.For(0, total, _ => log.WriteOutcome(DiagnosticLevel.Warning, DiagnosticEvent.ViewerDiscovery,
            DiagnosticStatus.Unavailable, session: recurringSession, recurring: true));
        var recurring = File.ReadAllLines(Path.Combine(log.LogDirectory, LocalDiagnostics.FileName));
        Require(recurring.Length == total + 1 && recurring[^1].Contains("status=Unavailable"),
            "Concurrent repeated failure was recorded more than once.");
    }

    private static void VerifyRotation(string root, PreviewObservation blocked, PreviewObservation success)
    {
        const int limit = 1024;
        var log = new LocalDiagnostics(root, limit);
        int session = log.NewSession();
        log.Write(DiagnosticLevel.Info, DiagnosticEvent.ApplicationStarted);
        log.Write(DiagnosticLevel.Info, DiagnosticEvent.ViewerOpened, session, viewer: new Version(1, 16, 2));
        // Rotation itself happens while writers contend for the same lock.
        Parallel.For(0, 120, _ => log.Write(DiagnosticLevel.Warning, DiagnosticEvent.Preview, session, blocked));
        log.Write(DiagnosticLevel.Info, DiagnosticEvent.Preview, session, success);
        var files = Directory.GetFiles(log.LogDirectory);
        Require(files.Select(Path.GetFileName).OrderBy(name => name).SequenceEqual(
            new[] { LocalDiagnostics.FileName, LocalDiagnostics.FileName + ".1", LocalDiagnostics.FileName + ".2" }.OrderBy(name => name)) &&
            files.All(file => new FileInfo(file).Length <= limit) &&
            files.Sum(file => new FileInfo(file).Length) <= limit * 3,
            "Diagnostic rotation must bound exact files and total capacity.");
        var lines = File.ReadAllLines(Path.Combine(log.LogDirectory, LocalDiagnostics.FileName));
        Require(lines.Length > 0 && lines[^1].Contains("status=Saved") &&
            lines[^1].Contains("size=1280x720") &&
            lines.All(line => line.Contains($"session={session}")) &&
            files.SelectMany(File.ReadAllLines).All(line => line.Contains("subsystem=Preview") &&
                line.Contains("resizes=") && Guid.TryParseExact(RunOf(line), "N", out _)),
            "Diagnostic state and safe numeric context missing after rotation.");
        // An oversized previous file left by another release must not survive
        // the next successful write. Unknown files are outside this writer's ownership.
        var oversized = Path.Combine(log.LogDirectory, LocalDiagnostics.FileName + ".2");
        File.WriteAllBytes(oversized, new byte[limit + 1]);
        string unrelated = Path.Combine(log.LogDirectory, "fixture-keep.txt");
        File.WriteAllText(unrelated, "keep");
        log.WriteOutcome(DiagnosticLevel.Info, DiagnosticEvent.ApplicationStopped, DiagnosticStatus.Succeeded);
        Require(Directory.GetFiles(log.LogDirectory).Where(file => file != unrelated)
            .All(file => new FileInfo(file).Length <= limit) && File.ReadAllText(unrelated) == "keep",
            "Oversized legacy rotation or unrelated file handling violated retention.");
    }

    private static string Field(string line, string prefix) =>
        line.Split(' ', StringSplitOptions.RemoveEmptyEntries).Single(value => value.StartsWith(prefix, StringComparison.Ordinal))[prefix.Length..];

    private static string RunOf(string line) => Field(line, "run=");

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
