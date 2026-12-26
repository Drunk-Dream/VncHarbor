using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace VncHarbor.App;

// Only exact Windows x64 release images. A filename, PE version or shim is not proof.
internal sealed class ViewerImage : IDisposable
{
    // SourceForge stable/1.16.2: standalone (also Scoop), then vncviewer.exe
    // extracted from the WinGet-hash-checked tigervnc64-1.16.2.exe.
    private const string Portable = "58396D99556026DA6B906C9ED51AD6CB5C840CC3FB65E53653C52CA5A80BFAD9";
    private const string Installed = "53A6C2A37709DACB82CE88FBF7CF3BBB5B38554ABB16976293CD7F5DC80B0AFB";

    private readonly FileStream file;
    private ViewerImage(FileStream file, string source)
    {
        this.file = file;
        Source = source;
    }

    public string FileName => file.Name;
    public string Source { get; }
    public void Dispose() => file.Dispose();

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
                if (file.Length is 24072224 or 24052044 &&
                    Convert.ToHexString(SHA256.HashData(file)) is Portable or Installed)
                    return new ViewerImage(file, source);
            }
            catch { file.Dispose(); throw; }
            file.Dispose();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { }
        return null;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint GetFinalPathNameByHandleW(SafeFileHandle handle, StringBuilder path, int length, int flags);
}

internal sealed class ViewerInstallation(string directory)
{
    private string Preference => Path.Combine(directory, "viewer.txt");

    public string ManualPath()
    {
        try { return File.ReadAllText(Preference); }
        catch (FileNotFoundException) { return ""; }
        catch (DirectoryNotFoundException) { return ""; }
    }

    public void Save(string path)
    {
        Directory.CreateDirectory(directory);
        if (path.Length == 0) { File.Delete(Preference); return; }
        var temporary = Preference + "." + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllText(temporary, path);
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
