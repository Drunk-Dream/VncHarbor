using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace VncHarbor.App;

/// <summary>Last valid desktop thumbnail in a fixed 16:9 card, with fixture art only in preview mode.</summary>
public sealed class PreviewSurface : FrameworkElement
{
    public static readonly DependencyProperty VariantProperty = DependencyProperty.Register(nameof(Variant), typeof(int),
        typeof(PreviewSurface), new FrameworkPropertyMetadata(-1, FrameworkPropertyMetadataOptions.AffectsRender));
    public int Variant { get => (int)GetValue(VariantProperty); set => SetValue(VariantProperty, value); }
    public static readonly DependencyProperty FrameProperty = DependencyProperty.Register(nameof(Frame), typeof(BitmapSource),
        typeof(PreviewSurface), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
    public BitmapSource? Frame { get => (BitmapSource?)GetValue(FrameProperty); set => SetValue(FrameProperty,value); }
    // Design coordinates use a 16:9 frame so all grid widths retain the image proportions.
    protected override Size MeasureOverride(Size available)
    {
        var width = double.IsFinite(available.Width) ? available.Width : 230;
        return new Size(width, width * 9 / 16);
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        var w = ActualWidth; var h = ActualHeight;
        if (w < 1 || h < 1) return;
        var radius = (TryFindResource("CardRadius") as CornerRadius?)?.TopLeft ?? 10;
        var clip = new StreamGeometry();
        using (var g = clip.Open())
        {
            g.BeginFigure(new Point(0, h), true, true);
            g.LineTo(new Point(0, radius), true, false);
            g.QuadraticBezierTo(new Point(0, 0), new Point(radius, 0), true, false);
            g.LineTo(new Point(w - radius, 0), true, false);
            g.QuadraticBezierTo(new Point(w, 0), new Point(w, radius), true, false);
            g.LineTo(new Point(w, h), true, false);
        }
        dc.PushClip(clip);
        if (Frame is { PixelWidth: > 0, PixelHeight: > 0 } image)
        {
            // Uniform fit, not cover-and-crop: every part of the remote frame stays visible.
            dc.DrawRectangle((Brush)FindResource("SubtleSurface"),null,new Rect(0,0,w,h));
            dc.DrawImage(image,Fit(image.PixelWidth,image.PixelHeight,w,h));
        }
        else if (Variant < 0)
        {
            var bg = (Brush)FindResource("SubtleSurface");
            var line = new Pen((Brush)FindResource("MutedText"), 1.5);
            dc.DrawRectangle(bg, null, new Rect(0, 0, w, h));
            var x = w / 2; var y = h / 2 - 2;
            dc.PushOpacity(.65);
            dc.DrawRoundedRectangle(null, line, new Rect(x-13,y-9,26,17),2,2);
            dc.DrawLine(line,new Point(x,y+8),new Point(x,y+12));
            dc.DrawLine(line,new Point(x-6,y+12),new Point(x+6,y+12));
            dc.Pop();
        }
        else
        {
            var scale = Math.Max(w / 320d, h / 180d);
            dc.PushTransform(new TranslateTransform((w-320*scale)/2,(h-180*scale)/2));
            dc.PushTransform(new ScaleTransform(scale,scale));
            dc.DrawDrawing(Artwork[Variant % Artwork.Length]);
            dc.Pop(); dc.Pop();
        }
        dc.Pop();
    }

    internal static Rect Fit(double sourceWidth,double sourceHeight,double width,double height)
    {
        var scale = Math.Min(width/sourceWidth,height/sourceHeight);
        var fittedWidth = sourceWidth*scale;
        var fittedHeight = sourceHeight*scale;
        return new Rect((width-fittedWidth)/2,(height-fittedHeight)/2,fittedWidth,fittedHeight);
    }

    private static readonly DrawingGroup[] Artwork = [
        Scene("#899AC4","#D7C6CA", "#F4DFC1", 238,48,19,
              "#8796AE","M0,90 L30,83 68,94 109,76 161,86 203,60 251,84 281,70 320,84",
              "#526D8D","M0,109 L42,91 93,101 135,93 185,104 229,88 277,91 320,68",
              "#314D68","M0,145 C67,119 91,128 151,114 S240,100 320,120",
              "#233E55","M0,168 C91,132 161,140 222,131 S290,129 320,119"),
        Scene("#82B8BD","#D2E4D4", "#F5E9BC", 74,44,16,
              "#83B5A9","M0,86 C40,74 81,52 133,76 S211,79 245,65 S296,54 320,64",
              "#4A9189","M0,110 C43,112 57,78 107,79 S187,103 237,81 S285,68 320,76",
              "#33756D","M0,149 C40,114 84,95 130,105 S202,115 253,99 S298,98 320,103",
              "#205D58","M0,171 C77,127 104,118 157,136 S253,136 320,111"),
        Scene("#DDAC8F","#F4DAB8", "#FFF0CB", 248,40,22,
              "#DDAD87","M0,101 C64,85 91,68 142,73 S253,83 320,58",
              "#C68C6E","M0,116 C62,91 100,88 153,98 S257,82 320,72",
              "#AA6957","M0,130 C53,102 104,102 159,111 S252,119 320,88",
              "#834E50","M0,165 C79,126 119,123 177,133 S275,127 320,112"),
        Scene("#596C98","#A6A9CA", "#F4E1C8", 91,39,15,
              "#8992B1","M0,107 L36,83 64,89 102,62 142,96 187,66 224,88 257,52 294,84 320,65",
              "#65799A","M0,127 L53,97 87,106 130,80 182,112 224,92 269,98 320,73",
              "#465E7E","M0,138 L63,113 114,124 166,106 228,125 276,108 320,102",
              "#324861","M0,173 C49,146 100,149 152,130 S255,123 320,135"),
        Scene("#B4C6AB","#E3DCC1", "#FAECC8", 221,39,17,
              "#9FBAA1","M0,97 C48,78 96,73 126,78 S185,83 224,65 S285,62 320,70",
              "#789E87","M0,111 C59,94 91,82 132,92 S219,88 254,81 S304,83 320,79",
              "#557E70","M0,140 C55,115 100,99 147,110 S221,118 269,101 S302,95 320,94",
              "#3A625A","M0,162 C58,145 96,121 152,133 S235,147 279,124 S303,113 320,109"),
        Scene("#BEA3C1","#EACCC4", "#FBE4BC", 70,37,19,
              "#B59AAF","M0,110 L44,84 84,93 133,68 168,82 215,56 269,84 320,66",
              "#997B96","M0,131 L57,99 98,109 143,91 184,104 241,82 290,89 320,78",
              "#805F7F","M0,139 C50,124 114,101 160,113 S243,113 320,90",
              "#694B68","M0,164 C66,134 108,131 163,136 S252,126 320,113")
    ];

    private static DrawingGroup Scene(string skyTop,string skyBase,string sun,double sx,double sy,double sr,
        string far,string ridge,string middle,string hills,string front,string bank,string near,string shore)
    {
        var group = new DrawingGroup();
        using (var dc = group.Open())
        {
            dc.DrawRectangle(new LinearGradientBrush(ColorOf(skyTop),ColorOf(skyBase),90),null,new Rect(0,0,320,180));
            dc.DrawEllipse(new SolidColorBrush(ColorOf(sun)),null,new Point(sx,sy),sr,sr);
            Layer(far,ridge); Layer(middle,hills); Layer(front,bank); Layer(near,shore);
            // Contours follow the last bank rather than adding a generic texture to every scene.
            var pen = new Pen(new SolidColorBrush(Color.FromArgb(26,255,255,255)),.7);
            foreach (var shift in new[] { 6, 13, 21 })
            {
                dc.PushTransform(new TranslateTransform(0,shift));
                dc.DrawGeometry(null,pen,Geometry.Parse(shore)); dc.Pop();
            }
            void Layer(string color,string shape) => dc.DrawGeometry(new SolidColorBrush(ColorOf(color)),null,
                Geometry.Parse(shape+" L320,181 L0,181 Z"));
        }
        group.Freeze(); return group;
    }
    private static Color ColorOf(string hex) => (Color)ColorConverter.ConvertFromString(hex)!;
}
