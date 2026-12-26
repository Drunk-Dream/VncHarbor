using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;

namespace VncHarbor.App;

internal sealed record ManagedViewerRelease(Version Version, Uri DownloadUrl, string? Sha256)
{
    public bool CanInstall => ManagedViewer.IsSha256(Sha256);
}

// Only an explicit operation reaches the network. Managed binaries occupy a
// separate per-user directory; manual/PATH/Scoop files are never modified.
internal sealed class ManagedViewer(string directory, HttpClient? transport = null)
{
    private static readonly HttpClient official = new(new HttpClientHandler { AllowAutoRedirect = false })
    {
        Timeout = TimeSpan.FromMinutes(5)
    };
    private static readonly Uri Latest = new("https://api.github.com/repos/TigerVNC/tigervnc/releases/latest");
    // Independent SHA-256 of the official 1.16.2 standalone x64 release (also used
    // by Windows CI). SourceForge publishes SHA1/MD5 only. No runtime binary pin.
    private static readonly Dictionary<string,string> VerifiedSourceForge = new()
    {
        ["1.16.2"] = "58396D99556026DA6B906C9ED51AD6CB5C840CC3FB65E53653C52CA5A80BFAD9"
    };
    private readonly SemaphoreSlim gate = new(1,1);
    private HttpClient Client => transport ?? official;
    private string Root => Path.Combine(directory, "viewer-managed");
    private string Current => Path.Combine(Root, "current.txt");
    public bool OwnsPath(string path)
    {
        try { return Path.GetFullPath(path).StartsWith(Path.TrimEndingDirectorySeparator(Path.GetFullPath(Root)) + Path.DirectorySeparatorChar,
            StringComparison.OrdinalIgnoreCase); }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or IOException) { return false; }
    }
    private static string AssetName(Version version) => $"vncviewer64-{version}.exe";
    private static Uri SourceForge(Version version) => new($"https://downloads.sourceforge.net/project/tigervnc/stable/{version}/{AssetName(version)}");
    private static Uri GitHubAsset(Version version) => new($"https://github.com/TigerVNC/tigervnc/releases/download/v{version}/{AssetName(version)}");
    private static bool StableVersion(string? value, out Version version)
    {
        if (Version.TryParse(value, out var parsed) && parsed.Build >= 0 && parsed.Revision < 0 &&
            parsed.ToString() == value) { version = parsed; return true; }
        version = new Version();
        return false;
    }

    internal static bool IsSha256(string? value) => value is { Length: 64 } && value.All(Uri.IsHexDigit);

    private IEnumerable<string> PendingDownloads() => Directory.EnumerateFiles(Root, ".download-*.exe")
        .Where(f => Guid.TryParseExact(Path.GetFileNameWithoutExtension(f)[10..], "N", out _));

    public bool HasFiles => Directory.Exists(Root) && (File.Exists(Current) ||
        Directory.EnumerateDirectories(Root).Any(d => StableVersion(Path.GetFileName(d), out _) &&
            File.Exists(Path.Combine(d,"vncviewer.exe"))) || PendingDownloads().Any());

    private (Version Version, string Sha256)? Installed()
    {
        if (!Directory.Exists(Root)) return null;
        RequireOrdinary(Root);
        if (!File.Exists(Current)) return null;
        RequireOrdinary(Current);
        if (new FileInfo(Current).Length > 200) return null;
        var lines = File.ReadAllLines(Current);
        return lines.Length == 2 && StableVersion(lines[0], out var version) && IsSha256(lines[1])
            ? (version, lines[1]) : null;
    }

    public Version? InstalledVersion => Installed()?.Version;
    private string PathFor(Version version) => Path.Combine(Root,version.ToString(),"vncviewer.exe");
    private string? ExistingPath(Version version)
    {
        var path = PathFor(version);
        if (!File.Exists(path)) return null;
        RequireOrdinary(Path.GetDirectoryName(path)!);
        RequireOrdinary(path);
        return path;
    }
    public string? InstalledPath => Installed() is { } current ? ExistingPath(current.Version) : null;

    // Only app-downloaded installations retain their release digest. Verify on
    // the same locked file handle that remains held through process creation.
    public ViewerImage? Resolve()
    {
        if (Installed() is not { } current || ExistingPath(current.Version) is not { } path) return null;
        var image = ViewerImage.Verify(path,"Managed");
        if (image == null) return null;
        try
        {
            if (image.ParsedVersion == current.Version && image.MatchesSha256(current.Sha256)) return image;
        }
        catch (Exception) { }
        image.Dispose();
        return null;
    }

    private static void RequireOrdinary(string path)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidOperationException("Managed Viewer location is a link. Check the local managed directory.");
    }
    private static void EnsureDirectory(string path)
    {
        Directory.CreateDirectory(path);
        RequireOrdinary(path);
    }

    public async Task<ManagedViewerRelease> CheckAsync(CancellationToken token = default)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        token = timeout.Token;
        using var request = new HttpRequestMessage(HttpMethod.Get, Latest);
        request.Headers.UserAgent.ParseAdd("VncHarbor/0.1");
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        using var response = await Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength > 1024*1024)
            throw new InvalidDataException("Unexpected release metadata size.");
        using var content = await response.Content.ReadAsStreamAsync(token);
        using var bytes = new MemoryStream();
        var buffer = new byte[8192];
        int count;
        while ((count = await content.ReadAsync(buffer, token)) != 0)
        {
            if (bytes.Length + count > 1024*1024) throw new InvalidDataException("Unexpected release metadata size.");
            bytes.Write(buffer, 0, count);
        }
        using var json = JsonDocument.Parse(bytes.ToArray());
        var release = json.RootElement;
        if (release.GetProperty("draft").GetBoolean() || release.GetProperty("prerelease").GetBoolean() ||
            release.GetProperty("tag_name").GetString() is not { } tag || !tag.StartsWith('v') ||
            !StableVersion(tag[1..], out var version))
            throw new InvalidDataException("No supported stable TigerVNC release was found.");

        // If upstream publishes the exact standalone asset and official SHA-256
        // through its release API, future versions work without a catalogue update.
        if (release.TryGetProperty("assets", out var assets))
        foreach (var asset in assets.EnumerateArray())
        {
            if (asset.GetProperty("name").GetString() != AssetName(version) ||
                asset.GetProperty("browser_download_url").GetString() != GitHubAsset(version).AbsoluteUri ||
                !asset.TryGetProperty("digest", out var value) || value.ValueKind != JsonValueKind.String) continue;
            var digest = value.GetString();
            if (digest is { Length: 71 } && digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase) &&
                IsSha256(digest[7..])) return new(version, GitHubAsset(version), digest[7..]);
        }
        return new(version, SourceForge(version), VerifiedSourceForge.GetValueOrDefault(version.ToString()));
    }

    private static Version ValidateRelease(ManagedViewerRelease release)
    {
        if (!release.CanInstall || !StableVersion(release.Version.ToString(), out var version) ||
            (release.DownloadUrl != GitHubAsset(version) &&
             (release.DownloadUrl != SourceForge(version) ||
              !StringComparer.OrdinalIgnoreCase.Equals(release.Sha256, VerifiedSourceForge.GetValueOrDefault(version.ToString())))))
            throw new InvalidOperationException("No trusted SHA-256 is available for this release.");
        return version;
    }

    public async Task<string> InstallAsync(ManagedViewerRelease release, IProgress<double>? progress = null, CancellationToken token = default)
    {
        var version = ValidateRelease(release);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromMinutes(5));
        token = timeout.Token;
        await gate.WaitAsync(token);
        string? temporary = null;
        try
        {
            EnsureDirectory(Root);
            if (InstalledVersion is { } installed && installed > version)
                throw new InvalidOperationException("The installed managed Viewer is newer than this release.");
            if (File.Exists(Current)) RequireOrdinary(Current);
            var destination = PathFor(version);
            temporary = Path.Combine(Root, ".download-" + Guid.NewGuid().ToString("N") + ".exe");
            using (var response = await Download(release.DownloadUrl, token))
            {
                const int limit = 64*1024*1024;
                var length = response.Content.Headers.ContentLength;
                if (length is <= 0 or > limit) throw new InvalidDataException("Unexpected Viewer download size.");
                using var input = await response.Content.ReadAsStreamAsync(token);
                using var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true);
                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                byte[] buffer = new byte[65536];
                long total = 0;
                int read;
                while ((read = await input.ReadAsync(buffer, token)) != 0)
                {
                    total += read;
                    if (total > limit) throw new InvalidDataException("Viewer download exceeds the size limit.");
                    hash.AppendData(buffer,0,read);
                    await output.WriteAsync(buffer.AsMemory(0,read), token);
                    if (length > 0) progress?.Report(Math.Min(0.99, (double)total / length.Value));
                }
                output.Flush(true);
                if (length.HasValue && length != total || total == 0 ||
                    !StringComparer.OrdinalIgnoreCase.Equals(Convert.ToHexString(hash.GetHashAndReset()), release.Sha256))
                    throw new InvalidDataException("Viewer download failed its SHA-256 integrity check.");
            }
            using (var recognized = ViewerImage.Verify(temporary, "Managed"))
            {
                if (recognized?.ParsedVersion != version)
                    throw new InvalidDataException("The download is not the expected TigerVNC Viewer x64 version.");
            }
            token.ThrowIfCancellationRequested();
            EnsureDirectory(Path.GetDirectoryName(destination)!);
            if (File.Exists(destination))
            {
                RequireOrdinary(destination);
                using var existing = File.OpenRead(destination);
                if (!StringComparer.OrdinalIgnoreCase.Equals(Convert.ToHexString(SHA256.HashData(existing)), release.Sha256))
                    throw new InvalidOperationException("A different file occupies the managed version. Remove it before reinstalling.");
            }
            else File.Move(temporary, destination);
            progress?.Report(1);
            return destination;
        }
        finally
        {
            try { if (temporary != null) File.Delete(temporary); }
            finally { gate.Release(); }
        }
    }

    // Called only after the user confirms the verified download. The previous
    // pointer is unchanged on failure or canceled confirmation.
    public void Activate(ManagedViewerRelease release)
    {
        var version = ValidateRelease(release);
        if (!gate.Wait(0)) throw new InvalidOperationException("Wait for the Viewer download to finish.");
        try
        {
            if (InstalledVersion is { } installed && installed > version)
                throw new InvalidOperationException("The installed managed Viewer is newer than this release.");
            var path = PathFor(version);
            RequireOrdinary(Root);
            RequireOrdinary(Path.GetDirectoryName(path)!);
            RequireOrdinary(path);
            if (File.Exists(Current)) RequireOrdinary(Current);
            using var image = ViewerImage.Verify(path, "Managed");
            if (image is null || image.ParsedVersion != version || !image.MatchesSha256(release.Sha256!))
                throw new InvalidDataException("The managed Viewer no longer matches the verified download.");
            var marker = Current + "." + Guid.NewGuid().ToString("N");
            try
            {
                File.WriteAllLines(marker,new[] { version.ToString(),release.Sha256! });
                File.Move(marker, Current,true);
            }
            finally { File.Delete(marker); }
        }
        finally { gate.Release(); }
    }

    private async Task<HttpResponseMessage> Download(Uri uri, CancellationToken token)
    {
        bool github = uri.Host == "github.com";
        for (int redirect = 0; redirect < 8; redirect++)
        {
            if (uri.Scheme != "https" || !uri.IsDefaultPort || uri.UserInfo.Length != 0 ||
                !(github ? uri.Host is "github.com" or "release-assets.githubusercontent.com" or "objects.githubusercontent.com" :
                    uri.Host is "sourceforge.net" or "downloads.sourceforge.net" ||
                    uri.Host.EndsWith(".dl.sourceforge.net", StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException("Viewer download redirected outside the official distribution.");
            using var request = new HttpRequestMessage(HttpMethod.Get,uri);
            request.Headers.UserAgent.ParseAdd("VncHarbor/0.1");
            var response = await Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead,token);
            if ((int)response.StatusCode is >=300 and <400)
            {
                var next = response.Headers.Location;
                response.Dispose();
                if (next == null) throw new InvalidDataException("Invalid Viewer download redirect.");
                uri = next.IsAbsoluteUri ? next : new Uri(uri,next);
                continue;
            }
            try { response.EnsureSuccessStatusCode(); return response; }
            catch { response.Dispose(); throw; }
        }
        throw new InvalidDataException("Too many Viewer download redirects.");
    }

    public void Remove()
    {
        if (!gate.Wait(0)) throw new InvalidOperationException("Wait for the download to finish before removing Viewer.");
        try
        {
            if (!Directory.Exists(Root)) return;
            RequireOrdinary(Root);
            if (File.Exists(Current)) RequireOrdinary(Current);
            var files = Directory.EnumerateDirectories(Root)
                .Where(d => StableVersion(Path.GetFileName(d), out _))
                .Select(d => { RequireOrdinary(d); return Path.Combine(d,"vncviewer.exe"); })
                .Where(File.Exists).ToArray();
            var pending = PendingDownloads().ToArray();
            foreach (var file in files.Concat(pending)) RequireOrdinary(file);
            // Check every managed version first. No partial removal while a known
            // Viewer process still uses any managed image.
            foreach (var process in Process.GetProcessesByName("vncviewer"))
            using (process)
            {
                string? image;
                try { image = process.MainModule?.FileName; }
                catch (Exception) { continue; }
                if (files.Any(f => StringComparer.OrdinalIgnoreCase.Equals(f,image)))
                    throw new InvalidOperationException("Close all managed TigerVNC Viewer windows before removing.");
            }
            // Check ordinary file-sharing locks before any deletion as well.
            foreach (var file in files.Concat(pending))
                using (File.Open(file,FileMode.Open,FileAccess.Read,FileShare.None)) { }
            // OS image mappings also prevent deleting a running executable.
            // Delete only the exact managed executable; never recurse into folders.
            foreach (var file in files.OrderBy(f => StringComparer.OrdinalIgnoreCase.Equals(f, InstalledPath)))
                File.Delete(file);
            foreach (var file in pending) File.Delete(file);
            File.Delete(Current);
            foreach (var file in files)
            {
                var folder = Path.GetDirectoryName(file)!;
                if (!Directory.EnumerateFileSystemEntries(folder).Any()) Directory.Delete(folder);
            }
        }
        finally { gate.Release(); }
    }
}
