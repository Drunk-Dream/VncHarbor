using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Runtime.InteropServices;
using System.Diagnostics;
using System.Reflection.PortableExecutable;
using VncHarbor.Core;
using System.Text;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace VncHarbor.App;

// Detect a real Windows x64 TigerVNC Viewer without running candidate files.
// Metadata identifies the intended product; it is not a signature or sandbox.
// As with any desktop program, the user must trust the selected installation.
internal sealed class ViewerImage : IDisposable
{
    private readonly FileStream file;
    private ViewerImage(FileStream file, string source, FileVersionInfo metadata)
    {
        this.file = file;
        Source = source;
        Version = string.IsNullOrWhiteSpace(metadata.ProductVersion) ? "Unknown" : metadata.ProductVersion;
        if (System.Version.TryParse(metadata.ProductVersion, out var version)) ParsedVersion = version;
    }

    public string FileName => file.Name;
    public string Source { get; }
    public string Version { get; }
    public System.Version? ParsedVersion { get; }
    public bool SupportsAutomaticPassword => TigerVncArguments.SupportsAutomaticPassword(ParsedVersion);
    public void Dispose() => file.Dispose();

    internal bool MatchesSha256(string expected)
    {
        if (file.Length is <= 0 or > 64*1024*1024) return false;
        file.Position = 0;
        return StringComparer.OrdinalIgnoreCase.Equals(Convert.ToHexString(SHA256.HashData(file)), expected);
    }

    public static bool Local(string path) => Path.IsPathFullyQualified(path) && path.Length > 3 &&
        char.IsAsciiLetter(path[0]) && path[1] == ':' && !path.AsSpan(2).Contains(':') &&
        new DriveInfo(path[..3]).DriveType is DriveType.Fixed or DriveType.Removable;

    public static ViewerImage? Verify(string path, string source)
    {
        try
        {
            if (!Local(path) || !path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || !File.Exists(path))
                return null;

            // Resolve Scoop's "current" junction. Reopen the actual path and keep it
            // locked against writes/deletion through CreateProcess, including manual mode.
            using var candidate = File.OpenRead(path);
            var buffer = new StringBuilder(32768);
            var length = GetFinalPathNameByHandleW(candidate.SafeFileHandle, buffer, buffer.Capacity, 0);
            if (length <= 4 || length >= buffer.Capacity) return null;
            var actual = buffer.ToString()[4..];
            if (!Local(actual) || !actual.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return null;
            var file = File.OpenRead(actual);
            try
            {
                using var pe = new PEReader(file, PEStreamOptions.LeaveOpen);
                if (pe.PEHeaders.CoffHeader.Machine == Machine.Amd64 &&
                    pe.PEHeaders.PEHeader?.Magic == PEMagic.PE32Plus &&
                    (pe.PEHeaders.CoffHeader.Characteristics & Characteristics.ExecutableImage) != 0 &&
                    (pe.PEHeaders.CoffHeader.Characteristics & Characteristics.Dll) == 0)
                {
                    // The official viewer RC resources include all three fields in
                    // both older "TigerVNC Client" and newer "TigerVNC" builds.
                    var metadata = FileVersionInfo.GetVersionInfo(actual);
                    if ((metadata.ProductName ?? "").StartsWith("TigerVNC", StringComparison.OrdinalIgnoreCase) &&
                        string.Equals(metadata.InternalName, "vncviewer", StringComparison.OrdinalIgnoreCase) &&
                        string.Equals(metadata.OriginalFilename, "vncviewer.exe", StringComparison.OrdinalIgnoreCase))
                        return new ViewerImage(file, source, metadata);
                }
            }
            catch { file.Dispose(); throw; }
            file.Dispose();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or BadImageFormatException) { }
        return null;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint GetFinalPathNameByHandleW(SafeFileHandle handle, StringBuilder path, int length, int flags);
}

internal sealed class ViewerInstallation(string directory, HttpClient? transport = null, LocalDiagnostics? diagnostics = null)
{
    public const string ManagedSelection = "@managed";
    public ManagedViewer Managed { get; } = new(directory,transport,diagnostics);

    public ViewerImage? Resolve(string choice)
    {
        try
        {
            var image = ResolveCore(choice);
            diagnostics?.WriteOutcome(image is null ? DiagnosticLevel.Warning : DiagnosticLevel.Info,
                DiagnosticEvent.ViewerDiscovery, image is null ? DiagnosticStatus.NotFound : DiagnosticStatus.Succeeded,
                viewer: image?.ParsedVersion, recurring: true);
            return image;
        }
        catch (Exception ex)
        {
            diagnostics?.WriteOutcome(DiagnosticLevel.Warning, DiagnosticEvent.ViewerDiscovery, DiagnosticStatus.Failed, ex, recurring: true);
            throw;
        }
    }

    private ViewerImage? ResolveCore(string choice)
    {
        if (choice == ManagedSelection) return Managed.Resolve();
        if (choice.Length != 0 && Managed.OwnsPath(choice)) return null;
        var image = Find(choice);
        if (image == null || !Managed.OwnsPath(image.FileName)) return image;
        image.Dispose();
        return null;
    }
    private string Preference => Path.Combine(directory, "viewer.txt");

    public string ManualPath()
    {
        try { return File.ReadAllText(Preference); }
        catch (FileNotFoundException) { return ""; }
        catch (DirectoryNotFoundException) { return ""; }
        catch (Exception ex)
        {
            diagnostics?.WriteOutcome(DiagnosticLevel.Warning, DiagnosticEvent.ViewerSelection, DiagnosticStatus.Failed, ex);
            throw;
        }
    }

    public void Save(string path)
    {
        try
        {
            SaveCore(path);
            diagnostics?.WriteOutcome(DiagnosticLevel.Info, DiagnosticEvent.ViewerSelection, DiagnosticStatus.Succeeded);
        }
        catch (Exception ex)
        {
            diagnostics?.WriteOutcome(DiagnosticLevel.Warning, DiagnosticEvent.ViewerSelection, DiagnosticStatus.Failed, ex);
            throw;
        }
    }

    private void SaveCore(string path)
    {
        Directory.CreateDirectory(directory);
        if (path.Length == 0) { File.Delete(Preference); return; }
        var temporary = Preference + "." + Guid.NewGuid().ToString("N");
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(Encoding.UTF8.GetBytes(path));
                stream.Flush(true);
            }
            File.Move(temporary, Preference, true);
        }
        finally { File.Delete(temporary); }
    }

    // Never silently substitute another installation for a broken explicit choice.
    public static ViewerImage? Find(string manual)
    {
        if (manual.Length != 0) return ViewerImage.Verify(manual, "Manual");
        return Detect(Candidates());
    }

    internal static ViewerImage? Detect(IEnumerable<(string Path, string Source)> candidates)
    {
        foreach (var (path, source) in candidates.Distinct())
        {
            if (ViewerImage.Verify(path, source) is { } image) return image;
            // Scoop's executable shim is a launcher. Read only the target, never its arguments.
            try
            {
                if (!ViewerImage.Local(path)) continue;
                var shim = new FileInfo(Path.ChangeExtension(path, ".shim"));
                if (!shim.Exists || shim.Length > 8192) continue;
                var line = File.ReadLines(shim.FullName).FirstOrDefault(l => l.StartsWith("path =", StringComparison.OrdinalIgnoreCase));
                if (line != null && ViewerImage.Verify(line[6..].Trim().Trim('"'), "Scoop") is { } target)
                    return target;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { }
        }
        return null;
    }

    private static IEnumerable<(string, string)> Candidates()
    {
        const string exe = "vncviewer.exe";
        foreach (var root in new[] { Environment.GetEnvironmentVariable("SCOOP"),
            Environment.GetEnvironmentVariable("SCOOP_GLOBAL"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "scoop"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "scoop") })
        {
            if (string.IsNullOrWhiteSpace(root)) continue;
            yield return (Path.Combine(root, "apps", "tigervnc-viewer", "current", exe), "Scoop");
            yield return (Path.Combine(root, "shims", exe), "Scoop");
        }

        yield return (Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "TigerVNC", exe), "Program Files");
        foreach (var hive in new[] { Registry.LocalMachine, Registry.CurrentUser })
        {
            string? install = null;
            try
            {
                using var key = hive.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall\TigerVNC_is1");
                install = key?.GetValue("InstallLocation") as string;
            }
            catch (Exception e) when (e is IOException or System.Security.SecurityException or UnauthorizedAccessException) { }
            if (!string.IsNullOrWhiteSpace(install)) yield return (Path.Combine(install, exe), "Installed");
        }
        foreach (var folder in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';'))
            yield return (Path.Combine(folder.Trim().Trim('"'), exe), "PATH");
    }
}
