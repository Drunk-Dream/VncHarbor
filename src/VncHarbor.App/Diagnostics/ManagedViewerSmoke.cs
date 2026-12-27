using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;

namespace VncHarbor.App;

internal static class ManagedViewerSmoke
{
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException("Managed Viewer smoke: " + message);
    }

    internal sealed class SyntheticHttp : HttpMessageHandler
    {
        public string Tag = "1.16.2", AssetsJson = "[]";
        public string DirectoryHtml = """<script>var files={"vncviewer64-1.16.2.exe":{"sha1":"43173c3cfd18e9007cb367c7404a3d69dc70c4d9"}};</script>""";
        public string ScoopJson = """{"version":"0.0.0"}""";
        public byte[] Bytes = [1,2,3];
        public bool Fail, RedirectOutside;
        public int Requests;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Requests++;
            var uri = request.RequestUri!;
            if (uri.Host == "api.github.com")
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent($$"""{"tag_name":"v{{Tag}}","draft":false,"prerelease":false,"assets":{{AssetsJson}} }""")
                });
            if (uri.Host == "sourceforge.net")
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(DirectoryHtml) });
            if (uri.Host == "raw.githubusercontent.com")
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(ScoopJson) });
            if (RedirectOutside)
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Redirect)
                { Headers = { Location = new Uri("https://outside.example/viewer.exe") } });
            return Task.FromResult(new HttpResponseMessage(Fail ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.OK)
            { Content = new ByteArrayContent(Bytes) });
        }
    }

    public static void Run()
    {
        // Run asynchronous transfer checks off the dispatcher; no real network
        // requests are issued by this controlled test transport.
        Task.Run(RunAsync).GetAwaiter().GetResult();
        Console.WriteLine("Managed Viewer smoke: explicit discovery, integrity and rollback checks passed.");
    }

    private static async Task RunAsync()
    {
        var root = Path.Combine(Path.GetTempPath(),"VncHarbor-managed-" + Guid.NewGuid().ToString("N"));
        var unrelated = Path.Combine(root,"external.exe");
        using var handler = new SyntheticHttp();
        using var client = new HttpClient(handler);
        var installation = new ViewerInstallation(root,client);
        var manager = installation.Managed;
        try
        {
            Check(!manager.HasFiles && manager.InstalledPath == null && handler.Requests == 0,
                "fresh startup must not contact the network");
            var release = await manager.CheckAsync();
            Check(release.Version == new Version(1,16,2) && release.CanInstall &&
                release.DownloadUrl.Host == "downloads.sourceforge.net" && release.Algorithm == "SHA1" &&
                release.VerificationSource == "Official SourceForge file metadata","official version and digest");
            handler.Tag = "1.16.3";
            var unknown = await manager.CheckAsync();
            Check(!unknown.CanInstall && unknown.Version > release.Version,"unverified newer release not installable");
            var priorDirectory = handler.DirectoryHtml;
            handler.DirectoryHtml = """<script>var files={"vncviewer64-1.16.3.exe":{"sha1":"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"},"vncviewer-1.16.3.exe":{"sha256":"bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb"}};</script>""";
            var futureSf = await manager.CheckAsync();
            Check(futureSf.CanInstall && futureSf.Algorithm == "SHA1" && futureSf.Digest == new string('A',40),
                "future SourceForge exact x64 checksum");
            handler.DirectoryHtml = """<script>var files={"vncviewer64-1.16.3.exe":{"sha1":"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa","sha256":"bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb"}};</script>""";
            Check((await manager.CheckAsync()).Algorithm == "SHA256","official SHA256 preferred over SHA1");
            handler.DirectoryHtml = """<script>var files={"vncviewer64-1.16.3.exe":{},"vncviewer-1.16.3.exe":{"sha1":"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"}};</script>""";
            Check(!(await manager.CheckAsync()).CanInstall,"must not take sibling 32bit checksum");
            handler.ScoopJson = """{"version":"1.16.3","architecture":{"64bit":{"url":"https://sourceforge.net/projects/tigervnc/files/stable/1.16.3/vncviewer64-1.16.3.exe#/vncviewer.exe","hash":"sha1:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"}}}""";
            Check((await manager.CheckAsync()).VerificationSource == "Scoop Extras x64 manifest","exact Scoop fallback");
            handler.DirectoryHtml = """<script>var files={"vncviewer64-1.16.3.exe":{"sha1":"INVALID"}};</script>""";
            bool rejectedMalformed = false;
            try { await manager.CheckAsync(); }
            catch (InvalidDataException) { rejectedMalformed = true; }
            Check(rejectedMalformed,"malformed official hash blocks weaker fallback");
            handler.DirectoryHtml = """<script>var files={"vncviewer64-1.16.3.exe":{"sha256":"INVALID","sha256":null,"sha1":"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"}};</script>""";
            bool rejectedDuplicate = false;
            try { await manager.CheckAsync(); }
            catch (InvalidDataException) { rejectedDuplicate = true; }
            Check(rejectedDuplicate,"duplicate official hash keys cannot downgrade trust");
            handler.DirectoryHtml = """<script>var files={"vncviewer64-1.16.3.exe":{} };</script>""";
            handler.ScoopJson = handler.ScoopJson.Replace("vncviewer64-1.16.3.exe","vncviewer-1.16.3.exe");
            Check(!(await manager.CheckAsync()).CanInstall,"wrong manifest filename rejected");
            handler.ScoopJson = """{"version":"0.0.0","version":"1.16.3"}""";
            bool rejectedDuplicateManifest = false;
            try { await manager.CheckAsync(); }
            catch (JsonException) { rejectedDuplicateManifest = true; }
            Check(rejectedDuplicateManifest,"duplicate manifest version rejected");
            handler.ScoopJson = """{"version":"0.0.0"}""";
            handler.DirectoryHtml = priorDirectory;
            handler.AssetsJson = """[{"name":"vncviewer64-1.16.3.exe","browser_download_url":"https://github.com/TigerVNC/tigervnc/releases/download/v1.16.3/vncviewer64-1.16.3.exe","digest":"sha256:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"}]""";
            var future = await manager.CheckAsync();
            Check(future.CanInstall && future.DownloadUrl.Host == "github.com","future official asset SHA-256");
            handler.AssetsJson = handler.AssetsJson.Replace("sha256:","sha256:bad");
            bool rejectedGithub = false;
            try { await manager.CheckAsync(); }
            catch (InvalidDataException) { rejectedGithub = true; }
            Check(rejectedGithub,"malformed exact GitHub asset checksum must not downgrade");
            handler.AssetsJson = "[]";
            handler.Tag = release.Version.ToString();
            async Task Reject(Func<Task> act, string label)
            {
                bool failed = false;
                try { await act(); }
                catch (Exception e) when (e is InvalidOperationException or InvalidDataException or HttpRequestException or OperationCanceledException)
                { failed = true; }
                Check(failed,label);
            }
            await Reject(() => manager.InstallAsync(unknown),"must reject missing digest");
            await Reject(() => manager.InstallAsync(release),"must reject wrong bytes");
            Check(manager.InstalledPath == null && !manager.HasFiles,"failed install published nothing");
            handler.RedirectOutside = true;
            await Reject(() => manager.InstallAsync(release),"must reject arbitrary redirect");
            handler.RedirectOutside = false;
            handler.Fail = true;
            await Reject(() => manager.InstallAsync(release),"HTTP failure");
            handler.Fail = false;
            using (var cancel = new CancellationTokenSource())
            {
                cancel.Cancel();
                await Reject(() => manager.InstallAsync(release,token:cancel.Token),"canceled install");
            }
            var fixture = Environment.GetEnvironmentVariable("VNCHARBOR_TEST_VIEWER");
            if (string.IsNullOrWhiteSpace(fixture) || !File.Exists(fixture))
            {
                Console.WriteLine("Managed Viewer smoke: genuine verified fixture unavailable; successful install/remove not exercised.");
                return;
            }
            handler.Bytes = File.ReadAllBytes(fixture);
            Check(Convert.ToHexString(SHA1.HashData(handler.Bytes)).Equals(release.Digest,StringComparison.OrdinalIgnoreCase),
                "independent old CI fixture matches published SHA-1");
            var path = await manager.InstallAsync(release);
            Check(manager.HasFiles && manager.InstalledPath == null && File.Exists(path),
                "download staged without switching");
            // A newly checked, conflicting digest invalidates even a verified staged copy.
            handler.DirectoryHtml = priorDirectory.Replace("43173c3cfd18e9007cb367c7404a3d69dc70c4d9", new string('a', 40));
            var changedRelease = await manager.CheckAsync();
            Check(changedRelease != release, "fixture changed release metadata");
            bool staleRejected = false;
            try { manager.Activate(release); }
            catch (InvalidOperationException) { staleRejected = true; }
            Check(staleRejected && manager.InstalledPath == null, "stale staged digest cannot be activated after release changes");
            handler.DirectoryHtml = priorDirectory;
            Check(await manager.CheckAsync() == release, "restore verified release");
            manager.Activate(release);
            installation.Save(ViewerInstallation.ManagedSelection);
            using (var selected = installation.Resolve(installation.ManualPath()))
                Check(selected?.FileName == path && selected.Source == "Managed","managed explicit selection");
            Check(File.ReadAllLines(Path.Combine(root,"viewer-managed","current.txt"))[1] ==
                Convert.ToHexString(SHA256.HashData(handler.Bytes)),"local marker retains SHA256 not upstream SHA1");
            handler.Tag = "1.16.1";
            handler.DirectoryHtml = """<script>var files={"vncviewer64-1.16.1.exe":{"sha1":"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"}};</script>""";
            var downgrade = await manager.CheckAsync();
            await Reject(() => manager.InstallAsync(downgrade),"managed downgrade must be rejected");
            handler.Tag = release.Version.ToString();
            handler.DirectoryHtml = priorDirectory;
            var restarted = new ViewerInstallation(root,client);
            Check(restarted.Managed.InstalledPath == path,"managed selection restart");
            handler.Bytes = [1,2,3];
            await Reject(() => manager.InstallAsync(release),"bad replacement");
            await Reject(() => manager.InstallAsync(futureSf),"future update checksum failure retains old copy");
            Check(manager.InstalledPath == path && File.Exists(path),"old version retained");
            // An appended byte leaves normal PE metadata recognizable but changes
            // the exact managed download. The local manual choice stays flexible.
            using (var altered = new FileStream(path,FileMode.Append,FileAccess.Write,FileShare.None))
                altered.WriteByte(0x5a);
            using (var managedAsManual = installation.Resolve(path))
                Check(managedAsManual == null,"managed path cannot bypass digest via Browse");
            File.Copy(path,unrelated);
            using (var manual = installation.Resolve(unrelated))
                Check(manual != null,"external manual Viewer recognition remains version-flexible");
            using (var selected = installation.Resolve(ViewerInstallation.ManagedSelection))
                Check(selected == null,"tampered managed image must not be launched");
            using (var locked = File.OpenRead(path))
            {
                bool blocked = false, fallbackCalled = false;
                try { manager.Remove(() => fallbackCalled = true); }
                catch (IOException) { blocked = true; }
                Check(blocked && File.Exists(path) && !fallbackCalled,
                    "locked executable prevents removal before committing fallback");
            }
            bool fallbackFailed = false;
            try { manager.Remove(() => throw new IOException("fixture persistence failure")); }
            catch (IOException) { fallbackFailed = true; }
            Check(fallbackFailed && File.Exists(path) && manager.InstalledPath == path,
                "failed fallback prevents any managed deletion");
            manager.Remove();
            Check(!manager.HasFiles && manager.InstalledPath == null && File.Exists(unrelated),
                "remove only managed copy");
            Console.WriteLine("Managed Viewer smoke: genuine fixture staged, activated, recovered and removed.");
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root,true); }
    }
}
