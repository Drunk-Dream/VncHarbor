using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using VncHarbor.Core;

namespace VncHarbor.App;

/// <summary>Opt-in Windows UI smoke coverage. All catalogue data and pictures are synthetic.</summary>
internal static class ShellSmoke
{
    public static void Run(MainWindow window, ShellViewModel model, string? single, string? directory)
    {
        Require(window.IsVisible && window.ActualWidth > 0 && window.ActualHeight > 0, "Window not rendered");
        Require(Path.IsPathFullyQualified(AppPaths.DataDirectory), "Invalid data directory");
        var fixtures = PreviewFixtures.Create();
        var root = window.Shell;

        double requestedWidth = 1070, requestedHeight = 680;
        void Sync()
        {
            root.UpdateLayout();
            window.Dispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
            root.UpdateLayout();
        }
        void Size(double width,double height)
        {
            requestedWidth = width; requestedHeight = height;
            window.Width = width; window.Height = height; Sync();
            window.Adapt(root.ActualWidth); Sync();
            var controls = new FrameworkElement[]{window.SearchFrame,window.SortButton,window.CardsButton,window.ListButton,window.NewButton,window.AppearanceButton};
            double end = -1;
            foreach (var element in controls)
            {
                var p = element.TranslatePoint(new Point(), root);
                Require(element.IsVisible && element.ActualWidth >= 22 && p.X >= end-.7 && p.X+element.ActualWidth <= root.ActualWidth+1,
                    $"Command overlap or clipping: {element.Name} at {p.X} in {root.ActualWidth}");
                end = p.X + element.ActualWidth;
            }
            Require(window.NewButton.ActualHeight >= 34 && window.SearchBox.ActualWidth > 80, "Commands too small");
            CheckNewButton(window, model.IsCompact);
            Console.WriteLine($"Window: requested {width}x{height} DIP; client {root.ActualWidth:F0}x{root.ActualHeight:F0}.");
        }
        void Capture(string name)
        {
            if (directory is null) return;
            var path = Path.Combine(directory,name);
            if (Math.Abs(window.ActualWidth-requestedWidth) > 8 || Math.Abs(window.ActualHeight-requestedHeight) > 8)
            {
                Console.WriteLine("Desktop caps window size; rendering the requested layout on an independent WPF root.");
                SaveDetached(model,path,requestedWidth-16,requestedHeight-39,VisualTreeHelper.GetDpi(root));
            }
            else Save(root,path);
        }
        void ClickChoice(Button button,string tag)
        {
            var option = button.ContextMenu!.Items.OfType<MenuItem>().Single(i => Equals(i.Tag,tag));
            option.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent,option)); Sync();
        }
        void Query(string term)
        {
            window.SearchBox.SetCurrentValue(TextBox.TextProperty,term);
            window.SearchBox.GetBindingExpression(TextBox.TextProperty)!.UpdateSource();
            Sync();
        }
        void CheckRealized(string view)
        {
            var box = window.ConnectionList;
            Require(box.Items.Count == model.Items.Count && box.Items.Count > 0 && box.IsVisible, $"No visible {view} records");
            var item = box.ItemContainerGenerator.ContainerFromIndex(0) as ListBoxItem;
            Require(item is { ActualWidth: > 0, ActualHeight: > 0 } && AutomationProperties.GetName(item).Contains(model.Items[0].Name),
                $"No accessible {view} item was realized");
        }

        // Operate through binding targets where possible so a broken XAML binding is visible.
        model.SetConnections(fixtures); Sync();
        Size(1070,680);
        Require(window.SearchBox.Focusable && window.CardsButton.Focusable && window.ListButton.Focusable &&
                !string.IsNullOrWhiteSpace(AutomationProperties.GetName(window.AppearanceButton)), "Missing keyboard/accessibility targets");
        model.Navigate.Execute(ShellViewModel.Favorites); Sync();
        Require(model.Items.Count == fixtures.Count(c => c.IsFavorite), "Favorites filter");
        model.Navigate.Execute("Studio"); Sync();
        Require(model.Items.All(c => c.Group == "Studio") && model.Items.Count > 0,"Group filter");
        Query("tidepool.lab");
        Require(model.Items.Count == 1 && model.Items[0].Name == "Tidepool","Global host search");
        Query("");
        model.Navigate.Execute(ShellViewModel.All);
        ClickChoice(window.SortButton,ShellViewModel.NameSort);
        Require(model.Items.SequenceEqual(fixtures.OrderBy(c => c.Name,StringComparer.OrdinalIgnoreCase)), "Name sort");
        ClickChoice(window.SortButton,ShellViewModel.RecentSort);
        Require(model.Items.Count == 12 && model.Items[0].MinutesAgo == fixtures.Min(c => c.MinutesAgo),"Most recent sort");
        ClickChoice(window.AppearanceButton,ShellViewModel.LightTheme);
        CheckRealized("cards");
        var viewer = FindVisual<ScrollViewer>(window.ConnectionList);
        Require(viewer is not null && viewer.ScrollableHeight > 0, "Card catalogue must scroll");
        var scrollbar = viewer!.Template.FindName("PART_VerticalScrollBar",viewer) as System.Windows.Controls.Primitives.ScrollBar;
        Require(scrollbar is {Width:14} && scrollbar.Template.FindName("PART_Track",scrollbar) is System.Windows.Controls.Primitives.Track,
            "Vertical scrollbar template has no WPF track");
        viewer.PageDown(); Sync();
        Require(viewer.VerticalOffset > 0, "Card catalogue page scrolling");
        viewer.ScrollToTop(); Sync();
        Capture("01-light-cards.png");
        if (single is not null) Save(root,single);

        ClickChoice(window.AppearanceButton,ShellViewModel.DarkTheme);
        Require(Equals(Application.Current.Resources["ThemeName"],ShellViewModel.DarkTheme), "Dark theme");
        Capture("02-dark-cards.png");
        ClickChoice(window.AppearanceButton,ShellViewModel.LightTheme);
        window.ConnectionList.SelectedIndex = 1;
        var selection = model.Selected;
        window.ListButton.Command.Execute(window.ListButton.CommandParameter); Sync();
        Require(model.IsListView && selection is not null && model.Selected == selection,"List selection lost");
        CheckRealized("list");
        if (window.ConnectionList.ItemContainerGenerator.ContainerFromIndex(1) is ListBoxItem row)
        {
            window.Activate();
            bool focused = row.Focus(); Sync();
            Console.WriteLine($"List item focus requested: {focused}; keyboard focus within: {row.IsKeyboardFocusWithin}.");
        }
        Capture("03-list.png");
        window.CardsButton.Command.Execute(window.CardsButton.CommandParameter);
        window.ConnectionList.SelectedItem = null;
        Size(800,570);
        Require(model.IsCompact && Grid.GetRow(window.Commands) == 1,"Compact toolbar");
        CheckRealized("compact cards"); Capture("04-compact.png");
        Size(1440,900);
        Require(!model.IsCompact && Grid.GetRow(window.Commands) == 0,"Wide toolbar");
        CheckRealized("wide cards"); Capture("05-wide.png");

        Size(1070,680);
        model.SetConnections([]); Sync();
        Require(model.IsEmpty && !window.ConnectionList.IsVisible,"Empty state");
        Capture("06-empty.png");
        model.SetConnections(fixtures); Sync();
        if (directory is not null)
        {
            SaveDetached(model,Path.Combine(directory,"07-high-dpi.png"),1054,641,new DpiScale(1.5,1.5));
            Console.WriteLine("Offscreen WPF layout and rasterization verified at 150%; physical monitor switching not exercised.");
        }
        Query("no-such-desktop");
        Require(model.IsEmpty && model.EmptyTitle == "No matching connections" && !window.ConnectionList.IsVisible,"Search empty state");
        Capture("08-no-results.png");
        Query(""); model.SelectTheme.Execute(ShellViewModel.SystemTheme); Sync();
        Require(Equals(Application.Current.Resources["ThemeName"],ThemePalette.SystemPrefersDark() ? ShellViewModel.DarkTheme : ShellViewModel.LightTheme),"System theme");
        Console.WriteLine("VncHarbor WPF shell smoke check passed.");
    }

    private static void SaveDetached(ShellViewModel model,string path,double width,double height,DpiScale dpi)
    {
        // Use a separate root: changing DPI on a live HWND's visual is not supported.
        var shell = new MainWindow { DataContext = model };
        shell.Adapt(width);
        var root = shell.Shell;
        shell.Content = null;
        root.DataContext = model;
        root.SetValue(TextElement.FontFamilyProperty,shell.FontFamily);
        root.SetValue(TextElement.FontSizeProperty,shell.FontSize);
        root.SetResourceReference(TextElement.ForegroundProperty,"PrimaryText");
        root.UseLayoutRounding = true;
        VisualTreeHelper.SetRootDpi(root,dpi);
        root.Measure(new Size(width,height));
        root.Arrange(new Rect(0,0,width,height));
        root.UpdateLayout();
        Require(Math.Abs(VisualTreeHelper.GetDpi(root).DpiScaleX-dpi.DpiScaleX) < .001 && Math.Abs(root.ActualWidth-width) < 1, "Independent WPF layout");
        Require(shell.SearchBox.ActualWidth > 80 && shell.NewButton.ActualHeight >= 34, "Detached command dimensions");
        CheckNewButton(shell, width < 920);
        Save(root,path);
        shell.Close();
    }

    private static void CheckNewButton(MainWindow window, bool compact)
    {
        Require(window.NewButtonLabel.Text == "New" &&
                window.NewButtonLabel.Visibility == (compact ? Visibility.Collapsed : Visibility.Visible) &&
                window.NewButtonIcon.Visibility == Visibility.Visible &&
                AutomationProperties.GetName(window.NewButton) == "New connection" &&
                Equals(window.NewButton.ToolTip,"New connection") && window.NewButton.Focusable &&
                (!compact || Math.Abs(window.NewButton.ActualWidth - window.NewButton.ActualHeight) < 1),
                "Responsive new connection command");
    }

    private static void Save(FrameworkElement root,string path)
    {
        var dpi = VisualTreeHelper.GetDpi(root);
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(root.ActualWidth*dpi.DpiScaleX),
            (int)Math.Ceiling(root.ActualHeight*dpi.DpiScaleY),dpi.PixelsPerInchX,dpi.PixelsPerInchY,PixelFormats.Pbgra32);
        bitmap.Render(root);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        var absolute = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(absolute)!);
        using var output = File.Create(absolute);
        encoder.Save(output);
    }
    private static T? FindVisual<T>(DependencyObject root) where T : DependencyObject
    {
        if (root is T item) return item;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            if (FindVisual<T>(VisualTreeHelper.GetChild(root,i)) is { } child) return child;
        return null;
    }
    private static void Require(bool condition,string error)
    {
        if (!condition) throw new InvalidOperationException(error);
    }
}
