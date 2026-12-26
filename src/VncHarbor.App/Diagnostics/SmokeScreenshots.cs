using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Media;

namespace VncHarbor.App;

/// <summary>Records the layout of every smoke scene; rasterizes only explicitly requested exports.</summary>
internal sealed class SmokeScreenshots
{
    internal enum Kind { Shell, Editor, Settings }
    private readonly string? directory;
    private readonly HashSet<string>? selected; // null = all available scenes (when directory supplied)
    private readonly Dictionary<string, (int Width, int Height)> scenes = new(StringComparer.Ordinal);
    private readonly HashSet<string> written = new(StringComparer.Ordinal);

    public SmokeScreenshots(string? directory, string? selection)
    {
        if (directory is null && selection is not null)
            throw new ArgumentException("--screenshot-select requires --screenshot-dir.");
        this.directory = directory is null ? null : Path.GetFullPath(directory);
        if (selection is null || selection == "all") return;
        selected = new HashSet<string>(StringComparer.Ordinal);
        if (selection == "none") return;
        foreach (var name in selection.Split(',', StringSplitOptions.TrimEntries))
        {
            if (!ValidName(name) || !selected.Add(name))
                throw new ArgumentException("Screenshot selection must contain unique PNG basenames separated by commas, or all/none.");
        }
    }

    private static bool ValidName(string name) =>
        Regex.IsMatch(name, @"\A[a-z0-9][a-z0-9-]*\.png\z", RegexOptions.CultureInvariant);

    public void Capture(FrameworkElement root, string name, Kind kind = Kind.Shell)
    {
        if (!ValidName(name)) throw new InvalidOperationException("Invalid smoke screenshot name.");
        var dpi = VisualTreeHelper.GetDpi(root);
        int width = (int)Math.Ceiling(root.ActualWidth * dpi.DpiScaleX);
        int height = (int)Math.Ceiling(root.ActualHeight * dpi.DpiScaleY);
        int minimumWidth = kind is Kind.Editor or Kind.Settings ? 520 : 600;
        int minimumHeight = kind == Kind.Settings ? 180 : kind == Kind.Editor ? 350 : 400;
        if (width < minimumWidth || height < minimumHeight)
            throw new InvalidOperationException($"Smoke scene is too small: {name}, {width}x{height} px.");
        if (!scenes.TryAdd(name, (width, height)))
            throw new InvalidOperationException($"Duplicate smoke scene: {name}.");
        if (directory is null || (selected != null && !selected.Contains(name))) return;
        ShellSmoke.Save(root, Path.Combine(directory, name));
        written.Add(name);
    }

    public void Complete()
    {
        // Geometry remains mandatory even on PRs with no screenshot output.
        var compact = scenes["04-compact.png"];
        var standard = scenes["01-light-cards.png"];
        var wide = scenes["05-wide.png"];
        if (!(compact.Width < standard.Width && standard.Width < wide.Width &&
              compact.Height < standard.Height && standard.Height < wide.Height))
            throw new InvalidOperationException("Compact, default and wide layouts must have ascending dimensions.");
        if (selected is not null && !selected.IsSubsetOf(scenes.Keys))
            throw new InvalidOperationException("Unavailable or unknown screenshot(s): " +
                string.Join(", ", selected.Except(scenes.Keys).OrderBy(n => n, StringComparer.Ordinal)));
        IEnumerable<string> expected = directory is null ? Enumerable.Empty<string>() : selected is null ? scenes.Keys : selected;
        if (!written.SetEquals(expected))
            throw new InvalidOperationException("Screenshot export selection did not match the rendered scenes.");
        Console.WriteLine("Smoke screenshot choices: " + string.Join(",", scenes.Keys.OrderBy(n => n, StringComparer.Ordinal)));
        Console.WriteLine("Smoke screenshot exports: " + (written.Count == 0 ? "none" : string.Join(",", written.OrderBy(n => n, StringComparer.Ordinal))));
    }
}
