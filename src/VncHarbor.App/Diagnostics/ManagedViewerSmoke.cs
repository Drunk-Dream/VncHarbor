using System.IO;
using System.Net;
using System.Net.Http;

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
                release.DownloadUrl.Host == "downloads.sourceforge.net","official version and digest");
            handler.Tag = "1.16.3";
            var unknown = await manager.CheckAsync();
            Check(!unknown.CanInstall && unknown.Version > release.Version,"unverified newer release not installable");
            handler.AssetsJson = """[{"name":"vncviewer64-1.16.3.exe","browser_download_url":"https://github.com/TigerVNC/tigervnc/releases/download/v1.16.3/vncviewer64-1.16.3.exe","digest":"sha256:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"}]""";
            var future = await manager.CheckAsync();
            Check(future.CanInstall && future.DownloadUrl.Host == "github.com","future official asset SHA-256");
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
            var path = await manager.InstallAsync(release);
            Check(manager.HasFiles && manager.InstalledPath == null && File.Exists(path),
                "download staged without switching");
            manager.Activate(release);
            installation.Save(ViewerInstallation.ManagedSelection);
            using (var selected = installation.Resolve(installation.ManualPath()))
                Check(selected?.FileName == path && selected.Source == "Managed","managed explicit selection");
            var restarted = new ViewerInstallation(root,client);
            Check(restarted.Managed.InstalledPath == path,"managed selection restart");
            handler.Bytes = [1,2,3];
            await Reject(() => manager.InstallAsync(release),"bad replacement");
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
                bool blocked = false;
                try { manager.Remove(); }
                catch (IOException) { blocked = true; }
                Check(blocked && File.Exists(path),"locked executable cannot be removed");
            }
            manager.Remove();
            Check(!manager.HasFiles && manager.InstalledPath == null && File.Exists(unrelated),
                "remove only managed copy");
            Console.WriteLine("Managed Viewer smoke: genuine fixture staged, activated, recovered and removed.");
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root,true); }
    }
}
