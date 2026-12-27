using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;

namespace VncHarbor.App;

// Test-only command-line output is deliberately limited to fresh, ordinary
// subdirectories of the OS temporary directory; never use the portable data
// directory or follow a reparse point supplied by an argument.
internal static class SmokePaths
{
    private static readonly StringComparer Paths = StringComparer.OrdinalIgnoreCase;
    private const string Screenshots = "VncHarbor-screenshots-";
    private const string Fixtures = "VncHarbor-fixtures-";

    internal static bool IsDirectory(string? path, string prefix)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path)) return false;
            string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
            if (!Paths.Equals(full, Path.TrimEndingDirectorySeparator(path))) return false;
            var name = Path.GetFileName(full);
            return Paths.Equals(Path.GetDirectoryName(full),
                Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath()))) &&
                name.StartsWith(prefix, StringComparison.Ordinal) && name.Length > prefix.Length &&
                Directory.Exists(full) && (File.GetAttributes(full) & FileAttributes.ReparsePoint) == 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        { return false; }
    }

    private static bool EmptyDirectory(string? path)
    {
        try { return IsDirectory(path, Screenshots) && !Directory.EnumerateFileSystemEntries(path!).Any(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    private static bool NewPng(string path)
    {
        try
        {
            if (!Path.IsPathFullyQualified(path) || !Paths.Equals(Path.GetFullPath(path), path) ||
                !System.Text.RegularExpressions.Regex.IsMatch(Path.GetFileName(path),
                    @"\A[a-z0-9][a-z0-9-]*\.png\z", System.Text.RegularExpressions.RegexOptions.CultureInvariant)) return false;
            return EmptyDirectory(Path.GetDirectoryName(path)) && !File.Exists(path) && !Directory.Exists(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        { return false; }
    }

    internal static bool TryScreenshotOptions(string[] args, out string? single, out string? directory, out string? selection)
    {
        single = directory = selection = null;
        var used = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 1; i < args.Length; i += 2)
        {
            if (i + 1 >= args.Length || !used.Add(args[i])) return false;
            string value = args[i + 1];
            if (args[i] == "--screenshot" && NewPng(value)) single = value;
            else if (args[i] == "--screenshot-dir" && EmptyDirectory(value)) directory = value;
            else if (args[i] == "--screenshot-select") selection = value;
            else return false;
        }
        return selection == null || directory != null;
    }

    // The fixture allowlist exists only for the integration harness, not for
    // user-installed Viewer discovery or application downloads.
    // Script-driven smoke runs wait until the supervising process has placed
    // the manager in an owned Windows Job Object. Direct developer invocation
    // without a supervisor is still allowed on isolated test data.
    internal static bool WaitForJobGate()
    {
        string? name = Environment.GetEnvironmentVariable("VNCHARBOR_SMOKE_JOB_GATE");
        if (string.IsNullOrEmpty(name)) return true;
        const string prefix = @"Local\VncHarbor.SmokeJob.";
        if (!name.StartsWith(prefix, StringComparison.Ordinal) ||
            !Guid.TryParseExact(name[prefix.Length..], "N", out _)) return false;
        try
        {
            using var gate = EventWaitHandle.OpenExisting(name);
            return gate.WaitOne(TimeSpan.FromSeconds(15));
        }
        catch (Exception ex) when (ex is WaitHandleCannotBeOpenedException or UnauthorizedAccessException)
        { return false; }
    }

    internal static bool FixturesValid()
    {
        const string primary = "VNCHARBOR_TEST_VIEWER", legacy = "VNCHARBOR_TEST_LEGACY_VIEWER";
        string? primaryPath = Environment.GetEnvironmentVariable(primary);
        string? legacyPath = Environment.GetEnvironmentVariable(legacy);
        if (string.IsNullOrEmpty(primaryPath) && !string.IsNullOrEmpty(legacyPath)) return false;
        return ValidateFixture(primaryPath, "1.16.2", "58396D99556026DA6B906C9ED51AD6CB5C840CC3FB65E53653C52CA5A80BFAD9") &&
            ValidateFixture(legacyPath, "1.13.1", "BBF0D86FAF66CBCBCE36D6B71D97EBCB7F357E7F54068D3AD5CCB7952B742F89");
    }

    private static bool ValidateFixture(string? path, string version, string hash)
    {
        if (string.IsNullOrEmpty(path)) return true;
        try
        {
            if (!Path.IsPathFullyQualified(path) || !Paths.Equals(Path.GetFullPath(path), path) ||
                !Paths.Equals(Path.GetFileName(path), $"vncviewer64-{version}.exe") ||
                !IsDirectory(Path.GetDirectoryName(path), Fixtures) || !File.Exists(path) ||
                (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) return false;
            using var stream = File.OpenRead(path);
            return stream.Length is > 2 and <= 64 * 1024 * 1024 && stream.ReadByte() == 'M' && stream.ReadByte() == 'Z' &&
                HashMatches(stream, hash);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        { return false; }

        static bool HashMatches(Stream stream, string hash)
        {
            stream.Position = 0;
            return string.Equals(Convert.ToHexString(SHA256.HashData(stream)), hash, StringComparison.OrdinalIgnoreCase);
        }
    }

    internal static void Run()
    {
        var root = Directory.CreateTempSubdirectory("VncHarbor-rejected-");
        try
        {
            string marker = Path.Combine(root.FullName, "keep.txt");
            File.WriteAllText(marker, "untouched");
            if (IsDirectory(root.FullName, Screenshots) || IsDirectory(root.FullName, "VncHarbor-lifecycle-"))
                throw new InvalidOperationException("An unrelated temp directory was accepted for smoke output.");
            void Reject(string[] args, string? unverifiedViewer = null)
            {
                var info = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false, CreateNoWindow = true };
                foreach (string arg in args) info.ArgumentList.Add(arg);
                if (unverifiedViewer != null)
                {
                    info.Environment["VNCHARBOR_TEST_VIEWER"] = unverifiedViewer;
                    info.Environment.Remove("VNCHARBOR_TEST_LEGACY_VIEWER");
                    info.Environment.Remove("VNCHARBOR_TEST_RFB_PORTS");
                }
                using var child = Process.Start(info) ?? throw new InvalidOperationException("Smoke path test child unavailable.");
                try
                {
                    if (!child.WaitForExit(10000) || child.ExitCode != 2)
                        throw new InvalidOperationException("Invalid test-only command did not reject unsafe paths, options or fixture bytes.");
                }
                finally
                {
                    if (!child.HasExited) { child.Kill(entireProcessTree: true); child.WaitForExit(5000); }
                }
            }
            foreach (string[] args in new string[][]
            {
                ["--smoke-instance", root.FullName],
                ["--smoke-lifecycle", root.FullName],
                ["--smoke-test", "--screenshot-dir", root.FullName],
                ["--smoke-test", "--screenshot", Path.Combine(root.FullName, "rejected.png")],
                ["--smoke-test", "--screenshot-dir"],
                ["--smoke-test", "--screenshot-select", "all"],
                ["--preview-data", "--screenshot", Path.Combine(root.FullName, "rejected.png")]
            }) Reject(args);
            var fixtureRoot = Directory.CreateTempSubdirectory(Fixtures);
            try
            {
                string fake = Path.Combine(fixtureRoot.FullName, "vncviewer64-1.16.2.exe");
                byte[] wrongDigest = [(byte)'M', (byte)'Z', 0, 1, 2];
                File.WriteAllBytes(fake, wrongDigest);
                Reject(["--smoke-test"], fake);
                if (!File.ReadAllBytes(fake).SequenceEqual(wrongDigest))
                    throw new InvalidOperationException("Rejecting an invalid fixture altered its bytes.");
            }
            finally { fixtureRoot.Delete(true); }
            if (Directory.GetFileSystemEntries(root.FullName).Length != 1 || File.ReadAllText(marker) != "untouched")
                throw new InvalidOperationException("Rejected test paths changed unrelated files.");
            Console.WriteLine("Smoke paths: actual test-only entry points rejected unrelated temporary paths, malformed options and wrong fixture digest.");
        }
        finally { root.Delete(true); }
    }
}
