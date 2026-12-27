using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using VncHarbor.Core;

namespace VncHarbor.App;

// Isolated, programmatically drawn example desktops. No screen or network is used.
internal static class PreviewUiSmoke
{
    public static void Run(MainWindow window, ShellViewModel shell, SmokeScreenshots screenshots)
    {
        var folder = Directory.CreateTempSubdirectory("VncHarbor-preview-ui-");
        var a = new ConnectionProfile(Guid.NewGuid(),"Atlas workstation","atlas.example");
        var b = new ConnectionProfile(Guid.NewGuid(),"Tidepool","tidepool.example");
        var c = new ConnectionProfile(Guid.NewGuid(),"Archive desktop","archive.example");
        var firstTime = DateTimeOffset.UtcNow.AddMinutes(-4);
        var laterTime = DateTimeOffset.UtcNow.AddMinutes(-2);
        var first = new PreviewSnapshot(Png: DrawDesktop(320,240,false),CapturedAt:firstTime);
        var second = new PreviewSnapshot(Png: DrawDesktop(400,180,true),CapturedAt:laterTime);
        var store = new PreviewStore(folder.FullName);

        void Sync()
        {
            window.Dispatcher.Invoke(() => { },DispatcherPriority.ContextIdle);
            window.UpdateLayout();
        }
        ShellViewModel Reload()
        {
            store = new PreviewStore(folder.FullName);
            var view = new ShellViewModel(new JsonConnectionRepository(folder.FullName),previews:store);
            view.SetSort.Execute(ShellViewModel.NameSort);
            window.DataContext = view;
            window.Adapt(window.Shell.ActualWidth);
            Sync();
            return view;
        }
        static ConnectionTile Tile(ShellViewModel model,Guid id) => model.Items.Single(t => t.Profile.Id == id);
        PreviewSurface Surface(ConnectionTile tile)
        {
            var container = window.ConnectionList.ItemContainerGenerator.ContainerFromItem(tile);
            return container is not null && Find<PreviewSurface>(container) is { } surface
                ? surface : throw new InvalidOperationException("Preview card is not realized.");
        }
        void CheckRendered(ConnectionTile tile,int width,int height)
        {
            var surface = Surface(tile);
            Require(tile.PreviewImage is { IsFrozen:true } image && ReferenceEquals(image,surface.Frame) &&
                image.PixelWidth == width && image.PixelHeight == height,"Persisted PNG did not bind to card");
            var fit = PreviewSurface.Fit(width,height,surface.ActualWidth,surface.ActualHeight);
            Require(Math.Abs(fit.Width/fit.Height-(double)width/height) < .0001 &&
                fit.Left >= -.01 && fit.Top >= -.01 && fit.Right <= surface.ActualWidth+.01 &&
                fit.Bottom <= surface.ActualHeight+.01 &&
                (fit.Width < surface.ActualWidth-1 || fit.Height < surface.ActualHeight-1),
                "Non-16:9 desktop preview must preserve aspect ratio inside the card");
        }
        void Shot(string name)
        {
            Sync();
            screenshots.Capture(window.Shell,name+".png");
        }

        try
        {
            var repository = new JsonConnectionRepository(folder.FullName);
            repository.Save(repository.Load().WithConnection(a).WithConnection(b).WithConnection(c));
            shell.Preferences.SetTheme(ShellViewModel.LightTheme);
            window.Width = 1070; window.Height = 680; Sync();
            var model = Reload();
            var tileA = Tile(model,a.Id);
            window.ConnectionList.SelectedItem = tileA;
            Require(model.Items.All(t => t.PreviewImage is null && t.PreviewTime is null),"New connection unexpectedly has a preview");
            Require(store.Save(a,first) == PreviewStatus.Saved && store.Save(b,second) == PreviewStatus.Saved,"Synthetic preview persistence failed");
            Sync();
            Require(ReferenceEquals(model.Selected,tileA) && ReferenceEquals(Tile(model,a.Id),tileA) &&
                    tileA.PreviewTime == firstTime && Tile(model,b.Id).PreviewTime == laterTime &&
                    Tile(model,c.Id).PreviewImage is null,"Preview event changed selection or another connection");
            var original = tileA.PreviewImage;
            Require(store.Save(a,new PreviewSnapshot(Png:[0,1,2,3],CapturedAt:laterTime)) == PreviewStatus.InvalidPng,
                "Malformed preview was accepted");
            Sync();
            Require(ReferenceEquals(tileA.PreviewImage,original) && tileA.PreviewTime == firstTime,
                "Invalid frame replaced the current image");

            model = Reload();
            CheckRendered(Tile(model,a.Id),320,240);
            CheckRendered(Tile(model,b.Id),400,180);
            Require(Tile(model,a.Id).PreviewTime == firstTime && Tile(model,b.Id).PreviewTime == laterTime &&
                Tile(model,b.Id).Details.Contains(laterTime.ToLocalTime().ToString("G")) &&
                Tile(model,c.Id).PreviewImage is null && Surface(Tile(model,c.Id)).Frame is null,
                "Reload did not restore frame timestamps or placeholder");
            Shot("26-previews-light");

            tileA = Tile(model,a.Id);
            window.ConnectionList.SelectedItem = tileA;
            using (var clear = ConnectionMenuSmoke.Open(window, tileA))
            {
                clear.Check(preview: true);
                clear.Capture(screenshots, "menu-preview-en-light.png");
                clear.Invoke("ClearPreviewItem");
            }
            using (var cleared = ConnectionMenuSmoke.Open(window, tileA))
                cleared.Check(preview: false);
            Sync();
            Require(ReferenceEquals(model.Selected,tileA) && tileA.PreviewImage is null && tileA.PreviewTime is null &&
                store.Load(a) is null && Tile(model,b.Id).PreviewTime == laterTime,
                "Clear affected another connection or left a locked frame");
            model = Reload();
            Require(Tile(model,a.Id).PreviewImage is null && Surface(Tile(model,a.Id)).Frame is null &&
                Tile(model,b.Id).PreviewTime == laterTime,"Cleared thumbnail returned after reload");
            shell.Preferences.SetTheme(ShellViewModel.DarkTheme);
            Shot("27-previews-cleared-dark");

            // Reusing a stable ID for a different endpoint must not carry the old desktop.
            var replacement = b with { Host = "replacement.example", Username = "operator" };
            Require(model.SaveConnection(replacement) is null &&
                store.Load(b) is null && store.Load(replacement) is null &&
                Tile(model,b.Id).PreviewImage is null,
                "Editing the endpoint retained its old desktop");
            Require(store.Save(replacement,second) == PreviewStatus.Saved && store.Load(replacement) is not null && store.Load(b) is null,
                "Preview was not bound to the edited endpoint/account");
            Sync();
            Require(Tile(model,b.Id).PreviewImage is not null,"Edited endpoint did not receive its own frame");

            // Actual backup recovery can restore older account metadata after the
            // newer image has been persisted. The shared GUID is not authorization.
            File.Delete(Path.Combine(folder.FullName,"connections.json"));
            model = Reload();
            var recovered = Tile(model,b.Id);
            Require(recovered.Profile.SameAccount(b) && recovered.PreviewImage is null &&
                recovered.PreviewTime is null && Surface(recovered).Frame is null &&
                store.Load(replacement) is not null,
                "Restored catalogue exposed the newer account's preview");
            Require(model.RemoveAsync(recovered.Profile).IsCompletedSuccessfully &&
                store.Load(replacement) is null && model.Items.All(t => t.Profile.Id != b.Id),
                "Deleting a restored connection left its preview behind");
            // A single-row Delete commits the catalogue before discarding its
            // last valid preview. A stale writer must leave both profile and
            // image bytes untouched; the same actual menu can retry.
            Require(store.Save(a,first)==PreviewStatus.Saved && store.Save(c,second)==PreviewStatus.Saved,
                "Deletion regression preview fixtures failed.");
            Sync();
            var primary=Path.Combine(folder.FullName,"connections.json");
            var prior=File.ReadAllBytes(primary);
            File.AppendAllText(primary," ");
            var obstructed=File.ReadAllBytes(primary);
            var priorConfirm=window.ConfirmOverride;
            window.ConfirmOverride=_=>true;
            try
            {
                using(var remove=ConnectionMenuSmoke.Open(window,Tile(model,a.Id)))
                    remove.Invoke("DeleteItem");
                Require(File.ReadAllBytes(primary).SequenceEqual(obstructed) &&
                    model.Items.Any(t=>t.Profile.Id==a.Id) && model.Items.Any(t=>t.Profile.Id==c.Id) &&
                    store.Load(a) is { } savedA && savedA.Png.SequenceEqual(first.Png) &&
                    store.Load(c) is { } savedC && savedC.Png.SequenceEqual(second.Png),
                    "Failed single deletion changed catalogue or valid preview bytes.");
                File.WriteAllBytes(primary,prior);
                using(var retry=ConnectionMenuSmoke.Open(window,Tile(model,a.Id)))
                    retry.Invoke("DeleteItem");
                Require(model.Items.All(t=>t.Profile.Id!=a.Id) && model.Items.Any(t=>t.Profile.Id==c.Id) &&
                    store.Load(a) is null && store.Load(c) is { } unrelated && unrelated.Png.SequenceEqual(second.Png) &&
                    new JsonConnectionRepository(folder.FullName).Load().Connections.All(p=>p.Id!=a.Id),
                    "Retried single deletion failed or touched unrelated preview.");
            }
            finally { window.ConfirmOverride=priorConfirm; }
            Console.WriteLine("Preview UI checks passed: live frame binding, selection, aspect ratio, last valid frame, reload, clear, endpoint edit, backup privacy and deletion.");
        }
        finally
        {
            window.DataContext = shell;
            shell.Preferences.SetTheme(ShellViewModel.LightTheme);
            folder.Delete(recursive:true);
        }
    }

    private static T? Find<T>(DependencyObject visual) where T : DependencyObject
    {
        if (visual is T found) return found;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(visual); ++i)
            if (Find<T>(VisualTreeHelper.GetChild(visual,i)) is { } child) return child;
        return null;
    }

    private static byte[] DrawDesktop(int width,int height,bool light)
    {
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            Brush Paint(string hex) => new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex)!);
            void Box(string hex,double x,double y,double w,double h,double radius=0)
            {
                var rect = new Rect(x,y,Math.Max(0,w),Math.Max(0,h));
                if (radius > 0) dc.DrawRoundedRectangle(Paint(hex),null,rect,radius,radius);
                else dc.DrawRectangle(Paint(hex),null,rect);
            }
            var background = light ? "#91B3BF" : "#354B69";
            var outer = light ? "#EDF1F5" : "#202938";
            var header = light ? "#DCE4EB" : "#2C3B4E";
            var panel = light ? "#FFFFFF" : "#182333";
            var ink = light ? "#64778B" : "#90A9C4";
            var accent = light ? "#366DAC" : "#78B7E0";
            Box(background,0,0,width,height);
            Box(light ? "#CEDCE4" : "#465B7D",0,0,width,14);
            Box(light ? "#7E9CAF" : "#132338",0,height-19,width,19);
            for(int i=0;i<5;i++) Box(i==1?accent:header,width/2-42+i*18,height-14,10,10,2);
            double left=14, top=26, w=width-28,h=height-57;
            Box(outer,left,top,w,h,5); Box(header,left,top,w,18,5);
            foreach(var index in Enumerable.Range(0,3)) Box(ink,left+7+index*9,top+6,4,4,2);
            Box(ink,left+40,top+7,42,3,1);
            Box(panel,left+7,top+25,57,h-31,3);
            for(int i=0;i<5;i++) Box(i==1?accent:ink,left+14,top+36+i*14,22+(i%3)*5,3,1);
            var mainX=left+72; var mainY=top+25; var mainW=w-79; var bodyH=h-31;
            Box(panel,mainX,mainY,mainW,bodyH,3);
            if (light)
            {
                Box(ink,mainX+12,mainY+11,48,4,1);
                var peakY=mainY+bodyH-13;
                for(int i=0;i<7;i++)
                {
                    var bar=(8+(i*17)%38);
                    Box(i%2==0?accent:"#77A9A3",mainX+15+i*(mainW-30)/7,peakY-bar,
                        (mainW-30)/7-7,bar,2);
                }
            }
            else
            {
                for(int i=0;i<Math.Min(11,(int)((bodyH-15)/11));i++)
                {
                    Box("#435970",mainX+9,mainY+9+i*11,6,3,1);
                    Box(i%3==0?"#D0A97B":i%3==1?accent:"#84BEAD",mainX+24+(i%3)*9,
                        mainY+9+i*11,Math.Min(mainW-55,36+(i*19)%75),3,1);
                }
            }
        }
        var bitmap = new RenderTargetBitmap(width,height,96,96,PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }
    private static void Require(bool condition,string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
