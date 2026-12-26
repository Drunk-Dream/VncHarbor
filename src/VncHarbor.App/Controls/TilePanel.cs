using System.Windows;
using System.Windows.Controls;

namespace VncHarbor.App;

/// <summary>Finite-width tiles with a fixed gutter, a left-aligned final row and no horizontal overflow.</summary>
public sealed class TilePanel : Panel
{
    public static readonly DependencyProperty MinimumTileWidthProperty = DependencyProperty.Register(nameof(MinimumTileWidth),
        typeof(double), typeof(TilePanel), new FrameworkPropertyMetadata(212d, FrameworkPropertyMetadataOptions.AffectsMeasure));
    public static readonly DependencyProperty GapProperty = DependencyProperty.Register(nameof(Gap),
        typeof(double), typeof(TilePanel), new FrameworkPropertyMetadata(14d, FrameworkPropertyMetadataOptions.AffectsMeasure));
    public double MinimumTileWidth { get => (double)GetValue(MinimumTileWidthProperty); set => SetValue(MinimumTileWidthProperty, value); }
    public double Gap { get => (double)GetValue(GapProperty); set => SetValue(GapProperty, value); }

    protected override Size MeasureOverride(Size available)
    {
        var width = double.IsFinite(available.Width) ? available.Width : MinimumTileWidth;
        var (columns, cell) = Metrics(width);
        double height = 0, rowHeight = 0;
        for (int i = 0; i < InternalChildren.Count; ++i)
        {
            var child = InternalChildren[i];
            child.Measure(new Size(cell, double.PositiveInfinity));
            rowHeight = Math.Max(rowHeight, child.DesiredSize.Height);
            if ((i + 1) % columns == 0 || i + 1 == InternalChildren.Count)
            {
                height += rowHeight + (i + 1 < InternalChildren.Count ? Gap : 0);
                rowHeight = 0;
            }
        }
        return new Size(width, height);
    }

    protected override Size ArrangeOverride(Size final)
    {
        var (columns, cell) = Metrics(final.Width);
        double y = 0;
        for (int start = 0; start < InternalChildren.Count; start += columns)
        {
            int count = Math.Min(columns, InternalChildren.Count - start);
            double height = 0;
            for (int j = 0; j < count; ++j) height = Math.Max(height, InternalChildren[start+j].DesiredSize.Height);
            for (int j = 0; j < count; ++j)
                InternalChildren[start+j].Arrange(new Rect(j*(cell+Gap),y,cell,height));
            y += height + Gap;
        }
        return final;
    }

    private (int columns, double cell) Metrics(double width)
    {
        var columns = Math.Max(1, (int)Math.Floor((width + Gap)/(MinimumTileWidth + Gap)));
        return (columns, Math.Max(0, (width-(columns-1)*Gap)/columns));
    }
}
