using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text;
using System.Text.RegularExpressions;

namespace VncHarbor.App;

internal sealed record ManagedViewerRelease(Version Version, Uri DownloadUrl, string? Digest, string? Algorithm, string? VerificationSource)
{
    public bool CanInstall => ManagedViewer.ValidDigest(Algorithm,Digest) && VerificationSource != null;
}

internal sealed class ManagedViewerInUseException()
    : InvalidOperationException("Close all managed TigerVNC Viewer windows before removing.") { }

// Only an explicit operation reaches the network. Managed binaries occupy a
// separate portable directory; manual/PATH/Scoop files are never modified.
internal sealed class ManagedViewer(string directory, HttpClient? transport = null, LocalDiagnostics? diagnostics = null)
{
    private static readonly string UserAgent = "VncHarbor/" + typeof(ManagedViewer).Assembly.GetName().Version!.ToString(3);
    private static readonly HttpClient official = new(new HttpClientHandler { AllowAutoRedirect = false })
    {
        Timeout = TimeSpan.FromMinutes(5)
    };
    private static readonly Uri Latest = new("https://api.github.com/repos/TigerVNC/tigervnc/releases/latest");
    private static readonly Uri ScoopManifest = new("https://raw.githubusercontent.com/ScoopInstaller/Extras/master/bucket/tigervnc-viewer.json");
    private readonly Dictionary<ManagedViewerRelease,string> stagedHashes = [];
    private volatile ManagedViewerRelease? observed;
    private ManagedViewerRelease Observe(ManagedViewerRelease release) { observed = release; return release; }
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
    private static Uri SourceForgeDirectory(Version version) => new($"https://sourceforge.net/projects/tigervnc/files/stable/{version}/");
    private static Uri GitHubAsset(Version version) => new($"https://github.com/TigerVNC/tigervnc/releases/download/v{version}/{AssetName(version)}");
    private static bool StableVersion(string? value, out Version version)
    {
        if (Version.TryParse(value, out var parsed) && parsed.Build >= 0 && parsed.Revision < 0 &&
            parsed.ToString() == value) { version = parsed; return true; }
        version = new Version();
        return false;
    }

    internal static bool ValidDigest(string? algorithm,string? digest) =>
        digest != null && digest.Length == (algorithm == "SHA256" ? 64 : algorithm == "SHA1" ? 40 : 0) &&
        digest.Length != 0 && digest.All(Uri.IsHexDigit);
    private static bool IsSha256(string? value) => ValidDigest("SHA256",value);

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
        diagnostics?.WriteOutcome(DiagnosticLevel.Info, DiagnosticEvent.ManagedReleaseCheck, DiagnosticStatus.Started);
        try
        {
            var release = await CheckCoreAsync(token);
            diagnostics?.WriteOutcome(release.CanInstall ? DiagnosticLevel.Info : DiagnosticLevel.Warning,
                DiagnosticEvent.ManagedReleaseCheck, release.CanInstall ? DiagnosticStatus.Succeeded : DiagnosticStatus.Unavailable,
                viewer: release.Version);
            return release;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            diagnostics?.WriteOutcome(DiagnosticLevel.Info, DiagnosticEvent.ManagedReleaseCheck, DiagnosticStatus.Canceled);
            throw;
        }
        catch (Exception ex)
        {
            diagnostics?.WriteOutcome(DiagnosticLevel.Warning, DiagnosticEvent.ManagedReleaseCheck, DiagnosticStatus.Failed, ex);
            throw;
        }
    }

    private async Task<ManagedViewerRelease> CheckCoreAsync(CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        token = timeout.Token;
        using var json = JsonDocument.Parse(await Metadata(Latest,token),new JsonDocumentOptions { AllowDuplicateProperties = false });
        var release = json.RootElement;
        if (release.GetProperty("draft").GetBoolean() || release.GetProperty("prerelease").GetBoolean() ||
            release.GetProperty("tag_name").GetString() is not { } tag || !tag.StartsWith('v') ||
            !StableVersion(tag[1..], out var version))
            throw new InvalidDataException("No supported stable TigerVNC release was found.");

        // If upstream publishes the exact standalone asset and official SHA-256
        // through its release API, future versions work without a catalogue update.
        string? githubDigest = null;
        if (release.TryGetProperty("assets", out var assets))
        foreach (var asset in assets.EnumerateArray())
        {
            if (asset.GetProperty("name").GetString() != AssetName(version) ||
                asset.GetProperty("browser_download_url").GetString() != GitHubAsset(version).AbsoluteUri) continue;
            if (!asset.TryGetProperty("digest", out var value) || value.ValueKind == JsonValueKind.Null) continue;
            var digest = value.ValueKind == JsonValueKind.String ? value.GetString() : null;
            if (digest is not { Length: 71 } || !digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase) ||
                !IsSha256(digest[7..]))
                throw new InvalidDataException("Invalid official GitHub Viewer checksum.");
            if (githubDigest != null && !StringComparer.OrdinalIgnoreCase.Equals(githubDigest,digest[7..]))
                throw new InvalidDataException("Conflicting official GitHub Viewer checksums.");
            githubDigest = digest[7..];
        }
        if (githubDigest != null) return Observe(new(version,GitHubAsset(version),githubDigest,"SHA256","Official GitHub release asset"));
        // SourceForge's directory embeds file metadata keyed by exact filename.
        // Prefer the official directory, and only consult the independently
        // maintained Scoop entry if the official metadata cannot be obtained.
        string? html = null;
        using (var sourceTimeout = CancellationTokenSource.CreateLinkedTokenSource(token))
        {
            sourceTimeout.CancelAfter(TimeSpan.FromSeconds(12));
            try { html = Encoding.UTF8.GetString(await Metadata(SourceForgeDirectory(version),sourceTimeout.Token)); }
            catch (Exception e) when (e is HttpRequestException or IOException ||
                e is OperationCanceledException && !token.IsCancellationRequested) { }
        }
        if (html != null && SourceForgeChecksum(html,AssetName(version)) is { } officialHash)
            return Observe(new(version,SourceForge(version),officialHash.Digest,officialHash.Algorithm,"Official SourceForge file metadata"));
        byte[]? manifest = null;
        try { manifest = await Metadata(ScoopManifest,token); }
        catch (Exception e) when (e is HttpRequestException or IOException) { }
        if (manifest != null && ScoopChecksum(manifest,version) is { } scoop)
            return Observe(new(version,SourceForge(version),scoop.Digest,scoop.Algorithm,"Scoop Extras x64 manifest"));
        return Observe(new(version,SourceForge(version),null,null,null));
    }

    private async Task<byte[]> Metadata(Uri uri,CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get,uri);
        request.Headers.UserAgent.ParseAdd(UserAgent);
        if (uri == Latest) request.Headers.Accept.ParseAdd("application/vnd.github+json");
        using var response = await Client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,token);
        response.EnsureSuccessStatusCode();
        const int limit = 4*1024*1024;
        if (response.Content.Headers.ContentLength > limit) throw new InvalidDataException("Unexpected release metadata size.");
        using var content = await response.Content.ReadAsStreamAsync(token);
        using var bytes = new MemoryStream();
        var buffer = new byte[8192];
        int count;
        while ((count = await content.ReadAsync(buffer,token)) != 0)
        {
            if (bytes.Length + count > limit) throw new InvalidDataException("Unexpected release metadata size.");
            bytes.Write(buffer,0,count);
        }
        return bytes.ToArray();
    }

    internal static (string Algorithm,string Digest)? SourceForgeChecksum(string html,string filename)
    {
        // Scoop's SourceForge mode also reads the embedded filename-keyed data.
        // Parse only that JSON object; a hash belonging to the next file cannot match.
        var key = new Regex(Regex.Escape(JsonSerializer.Serialize(filename)) + @"\s*:\s*(?=\{)",
            RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
        (string Algorithm,string Digest)? found = null;
        int matches = 0;
        foreach (Match match in key.Matches(html))
        {
            if (++matches > 8) throw new InvalidDataException("Ambiguous official Viewer metadata.");
            var bytes = Encoding.UTF8.GetBytes(html[(match.Index+match.Length)..]);
            var reader = new Utf8JsonReader(bytes);
            using var file = JsonDocument.ParseValue(ref reader);
            var obj = file.RootElement;
            var fields = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in obj.EnumerateObject())
                if (!fields.Add(property.Name)) throw new InvalidDataException("Duplicate official Viewer file metadata field.");
            foreach (var field in new[] { ("sha256","SHA256"),("sha1","SHA1") })
            {
                if (!obj.TryGetProperty(field.Item1,out var value) || value.ValueKind == JsonValueKind.Null) continue;
                if (value.ValueKind != JsonValueKind.String || !ValidDigest(field.Item2,value.GetString()))
                    throw new InvalidDataException("Invalid official Viewer checksum.");
                var candidate = (Algorithm:field.Item2,Digest:value.GetString()!.ToUpperInvariant());
                if (found != null && found != candidate) throw new InvalidDataException("Conflicting official Viewer checksum metadata.");
                found = candidate;
                break;
            }
        }
        return found;
    }

    private static (string Algorithm,string Digest)? ScoopChecksum(byte[] bytes,Version version)
    {
        using var json = JsonDocument.Parse(bytes,new JsonDocumentOptions { AllowDuplicateProperties = false });
        var manifest = json.RootElement;
        if (manifest.GetProperty("version").GetString() != version.ToString()) return null;
        var arch = manifest.GetProperty("architecture").GetProperty("64bit");
        string? url = arch.GetProperty("url").GetString();
        if (url?.EndsWith("#/vncviewer.exe",StringComparison.Ordinal) == true) url = url[..^"#/vncviewer.exe".Length];
        if (url != SourceForge(version).AbsoluteUri &&
            url != SourceForgeDirectory(version).AbsoluteUri + AssetName(version)) return null;
        string? hash = arch.GetProperty("hash").GetString();
        if (IsSha256(hash)) return ("SHA256",hash!);
        if (hash?.StartsWith("sha256:",StringComparison.OrdinalIgnoreCase) == true && IsSha256(hash[7..]))
            return ("SHA256",hash[7..]);
        if (hash?.StartsWith("sha1:",StringComparison.OrdinalIgnoreCase) == true && ValidDigest("SHA1",hash[5..]))
            return ("SHA1",hash[5..]);
        return null;
    }

    private Version ValidateRelease(ManagedViewerRelease release)
    {
        if (observed is { } latest && latest.Version == release.Version && latest != release)
            throw new InvalidOperationException("The official Viewer release information has changed. Check and download again.");
        if (!release.CanInstall || !StableVersion(release.Version.ToString(), out var version) ||
            !(release.DownloadUrl == GitHubAsset(version) && release.Algorithm == "SHA256" &&
              release.VerificationSource == "Official GitHub release asset" ||
              release.DownloadUrl == SourceForge(version) &&
              release.VerificationSource is "Official SourceForge file metadata" or "Scoop Extras x64 manifest"))
            throw new InvalidOperationException("No trusted checksum is available for this release.");
        return version;
    }

    public async Task<string> InstallAsync(ManagedViewerRelease release, IProgress<double>? progress = null, CancellationToken token = default)
    {
        diagnostics?.WriteOutcome(DiagnosticLevel.Info, DiagnosticEvent.ManagedDownload, DiagnosticStatus.Started, viewer: release.Version);
        try
        {
            var path = await InstallCoreAsync(release, progress, token);
            diagnostics?.WriteOutcome(DiagnosticLevel.Info, DiagnosticEvent.ManagedDownload, DiagnosticStatus.Succeeded, viewer: release.Version);
            return path;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            diagnostics?.WriteOutcome(DiagnosticLevel.Info, DiagnosticEvent.ManagedDownload, DiagnosticStatus.Canceled, viewer: release.Version);
            throw;
        }
        catch (Exception ex)
        {
            diagnostics?.WriteOutcome(DiagnosticLevel.Warning, DiagnosticEvent.ManagedDownload, DiagnosticStatus.Failed, ex, viewer: release.Version);
            throw;
        }
    }

    private async Task<string> InstallCoreAsync(ManagedViewerRelease release, IProgress<double>? progress, CancellationToken token)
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
            string localSha256;
            using (var response = await Download(release.DownloadUrl, token))
            {
                const int limit = 64*1024*1024;
                var length = response.Content.Headers.ContentLength;
                if (length is <= 0 or > limit) throw new InvalidDataException("Unexpected Viewer download size.");
                using var input = await response.Content.ReadAsStreamAsync(token);
                using var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true);
                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                using var sha1 = release.Algorithm == "SHA1" ? IncrementalHash.CreateHash(HashAlgorithmName.SHA1) : null;
                byte[] buffer = new byte[65536];
                long total = 0;
                int read, reported = -1;
                while ((read = await input.ReadAsync(buffer, token)) != 0)
                {
                    total += read;
                    if (total > limit) throw new InvalidDataException("Viewer download exceeds the size limit.");
                    hash.AppendData(buffer,0,read);
                    sha1?.AppendData(buffer,0,read);
                    await output.WriteAsync(buffer.AsMemory(0,read), token);
                    if (length > 0)
                    {
                        int percent = Math.Min(99, (int)(100.0 * total / length.Value));
                        if (percent != reported) { reported = percent; progress?.Report(percent / 100.0); }
                    }
                }
                output.Flush(true);
                localSha256 = Convert.ToHexString(hash.GetHashAndReset());
                var expectedResult = sha1 == null ? localSha256 : Convert.ToHexString(sha1.GetHashAndReset());
                if (length.HasValue && length != total || total == 0 ||
                    !StringComparer.OrdinalIgnoreCase.Equals(expectedResult, release.Digest))
                    throw new InvalidDataException("Viewer download failed its expected checksum integrity check.");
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
                if (!StringComparer.OrdinalIgnoreCase.Equals(Convert.ToHexString(SHA256.HashData(existing)), localSha256))
                    throw new InvalidOperationException("A different file occupies the managed version. Remove it before reinstalling.");
            }
            else File.Move(temporary, destination);
            stagedHashes[release] = localSha256;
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
        try
        {
            ActivateCore(release);
            diagnostics?.WriteOutcome(DiagnosticLevel.Info, DiagnosticEvent.ManagedActivation, DiagnosticStatus.Succeeded, viewer: release.Version);
        }
        catch (Exception ex)
        {
            diagnostics?.WriteOutcome(DiagnosticLevel.Warning, DiagnosticEvent.ManagedActivation, DiagnosticStatus.Failed, ex, viewer: release.Version);
            throw;
        }
    }

    private void ActivateCore(ManagedViewerRelease release)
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
            if (!stagedHashes.TryGetValue(release,out var localSha256) || image is null ||
                image.ParsedVersion != version || !image.MatchesSha256(localSha256))
                throw new InvalidDataException("The managed Viewer no longer matches the verified download.");
            var marker = Current + "." + Guid.NewGuid().ToString("N");
            try
            {
                using (var stream = new FileStream(marker, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    stream.Write(Encoding.UTF8.GetBytes(version + Environment.NewLine + localSha256 + Environment.NewLine));
                    stream.Flush(true);
                }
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
            request.Headers.UserAgent.ParseAdd(UserAgent);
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

    public void Remove(Action? beforeDelete = null)
    {
        try
        {
            RemoveCore(beforeDelete);
            diagnostics?.WriteOutcome(DiagnosticLevel.Info, DiagnosticEvent.ManagedRemoval, DiagnosticStatus.Succeeded);
        }
        catch (Exception ex)
        {
            diagnostics?.WriteOutcome(DiagnosticLevel.Warning, DiagnosticEvent.ManagedRemoval,
                ex is InvalidOperationException ? DiagnosticStatus.Blocked : DiagnosticStatus.Failed, ex);
            throw;
        }
    }

    private void RemoveCore(Action? beforeDelete)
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
                    throw new ManagedViewerInUseException();
            }
            // Check ordinary file-sharing locks before any deletion as well.
            foreach (var file in files.Concat(pending))
                using (File.Open(file,FileMode.Open,FileAccess.Read,FileShare.None)) { }
            beforeDelete?.Invoke();
            // OS image mappings also prevent deleting a running executable.
            // Delete only the exact managed executable; never recurse into folders.
            foreach (var file in files.OrderBy(f => StringComparer.OrdinalIgnoreCase.Equals(f, InstalledPath)))
                File.Delete(file);
            foreach (var file in pending) File.Delete(file);
            File.Delete(Current);
            stagedHashes.Clear();
            foreach (var file in files)
            {
                var folder = Path.GetDirectoryName(file)!;
                if (!Directory.EnumerateFileSystemEntries(folder).Any()) Directory.Delete(folder);
            }
        }
        finally { gate.Release(); }
    }
}
