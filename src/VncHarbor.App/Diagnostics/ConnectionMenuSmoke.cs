using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using VncHarbor.App.Localization;

namespace VncHarbor.App;

/// <summary>Exercises the shared production ContextMenu in its actual WPF popup, using only synthetic catalogue rows.</summary>
internal sealed class ConnectionMenuSmoke : IDisposable
{
    private readonly MainWindow window;
    private readonly ContextMenu menu;
    private readonly ConnectionTile tile;

    private ConnectionMenuSmoke(MainWindow window, ConnectionTile tile, bool rightClick)
    {
        this.window = window;
        this.tile = tile;
        var list = window.ConnectionList;
        window.Activate();
        list.ScrollIntoView(tile);
        Sync();
        var row = list.ItemContainerGenerator.ContainerFromItem(tile) as ListBoxItem
            ?? throw new InvalidOperationException("Context menu target is not realized.");
        if (rightClick)
        {
            // Send the same routed right-button preview event as the catalogue receives.
            // This checks selection identity rather than relying on screen coordinates.
            list.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Right)
                { RoutedEvent = UIElement.PreviewMouseRightButtonDownEvent, Source = row });
        }
        else list.SelectedItem = tile;
        Sync();
        Require(ReferenceEquals(list.SelectedItem, tile), "Context menu targeted a different connection.");
        menu = list.ContextMenu ?? throw new InvalidOperationException("Connection menu missing.");
        Require(!menu.IsOpen, "Previous connection menu was not closed.");
        menu.PlacementTarget = row;
        menu.Placement = PlacementMode.Bottom;
        menu.IsOpen = true;
        Sync();
        Require(menu.IsOpen && menu.IsVisible && PresentationSource.FromVisual(menu) is HwndSource popup &&
            popup.Handle != 0 && !ReferenceEquals(popup, PresentationSource.FromVisual(window)),
            "Connection menu did not open in a separate native WPF popup.");
    }

    public static ConnectionMenuSmoke Open(MainWindow window, ConnectionTile tile, bool rightClick = false) =>
        new(window, tile, rightClick);

    public MenuItem Item(string tag) => menu.Items.OfType<MenuItem>()
        .Single(i => Equals(i.Tag, tag));

    public void Check(bool preview)
    {
        var closed = tile.Session == ViewerState.Closed;
        var starting = tile.Session == ViewerState.Starting;
        var primary = Item("OpenItem");
        Require(Equals(primary.Header, Loc.Get(closed ? "Main_Connect" : starting ? "Main_Starting" : "Main_ActivateWindow")) &&
            primary.IsEnabled == !starting, "Primary connection command did not reflect session state.");
        Require(Item("ManualConnectItem").Visibility == (closed && tile.Profile.RememberPassword ? Visibility.Visible : Visibility.Collapsed),
            "Manual connection visibility does not respect the saved credential and session state.");
        Require(Item("ClearPreviewItem").Visibility == (preview ? Visibility.Visible : Visibility.Collapsed),
            "Clear preview visibility does not reflect available preview data.");
        Require(Item("DeleteItem").IsEnabled == closed, "Delete command did not protect an active connection.");
        Require(Equals(Item("FavoriteItem").Header, Loc.Get(tile.IsFavorite ? "Main_Unfavorite" : "Main_Favorite")) &&
            !Item("FavoriteItem").IsCheckable && Item("FavoriteItem").IsEnabled == !starting,
            "Favorite action did not reflect current state or launch-time mutation protection.");
        string[] expected = ["OpenItem", "ManualConnectItem", "|", "EditItem", "FavoriteItem", "CopyAddressItem",
            "DuplicateItem", "|", "ClearPreviewItem", "DeleteItem"];
        Require(menu.Items.Cast<object>().Select(i => i is MenuItem item ? item.Tag as string : i is Separator ? "|" : null)
            .SequenceEqual(expected), "Connection menu order, grouping or supported commands changed.");
        Require(menu.Items.OfType<MenuItem>().All(i => !i.IsCheckable), "Check marks replaced explicit action labels.");
        var gestureItems = menu.Items.OfType<MenuItem>().Where(i => !string.IsNullOrWhiteSpace(i.InputGestureText)).ToArray();
        Require(gestureItems.Select(i => (i.Tag as string ?? "", i.InputGestureText)).SequenceEqual(new[]
            { ("OpenItem", "Enter"), ("EditItem", "F2"), ("DeleteItem", "Delete") }),
            "Menu advertises unsupported keyboard shortcuts or omits supported shortcuts.");
        var visible = menu.Items.OfType<MenuItem>().Where(i => i.Visibility == Visibility.Visible).ToArray();
        Require(visible.All(i => i.IsVisible && i.ActualHeight >= 30 && i.ActualWidth >= 140 &&
            i.Icon is System.Windows.Shapes.Path { ActualWidth: > 0, ActualHeight: > 0 }), "Menu items clipped or missing line icons.");
        foreach (var item in visible.Where(i => i.IsEnabled))
        {
            var peer = new MenuItemAutomationPeer(item);
            Require(item.Focusable && !string.IsNullOrWhiteSpace(peer.GetName()) &&
                peer.GetPattern(PatternInterface.Invoke) is IInvokeProvider,
                "Enabled menu action is not keyboard/accessibility reachable.");
        }
        var positions = visible.Select(i => new Rect(i.TranslatePoint(new Point(), menu), i.RenderSize)).ToArray();
        Require(positions.All(p => p.Left >= -.5 && p.Right <= menu.ActualWidth + .5 && p.Top >= -.5 &&
            p.Bottom <= menu.ActualHeight + .5) &&
            positions.Zip(positions.Skip(1), (a,b) => a.Bottom <= b.Top + .5).All(v => v),
            "Context menu actions overlap or extend outside the popup.");
    }

    public static void CheckDetachedDpi(ShellViewModel model, ConnectionTile tile)
    {
        // Independent root only: do not change the DPI of any live HWND or claim a native popup at 150%.
        var detached = new MainWindow { DataContext = model };
        var box = detached.ConnectionList;
        var context = box.ContextMenu ?? throw new InvalidOperationException("Detached menu missing.");
        try
        {
            // This is a never-shown root: explicitly resolve the catalogue binding
            // before selecting a row. The live shell may already select the same
            // profile, which alone does not prove this list has realized its items.
            box.SetCurrentValue(FrameworkElement.DataContextProperty, model);
            box.GetBindingExpression(ItemsControl.ItemsSourceProperty)?.UpdateTarget();
            box.SetCurrentValue(ItemsControl.ItemsSourceProperty, model.Items);
            box.SetCurrentValue(Selector.SelectedItemProperty, tile);
            box.GetBindingExpression(Selector.SelectedItemProperty)?.UpdateSource();
            Require(ReferenceEquals(box.SelectedItem, tile) && ReferenceEquals(model.Selected, tile),
                "Detached menu target selection failed.");
            Require(detached.PrepareConnectionMenu(tile), "Detached menu target preparation failed.");
            context.RaiseEvent(new RoutedEventArgs(ContextMenu.OpenedEvent, context));
            box.ContextMenu = null;
            context.PlacementTarget = null;
            context.Language = detached.Language;
            context.UseLayoutRounding = true;
            VisualTreeHelper.SetRootDpi(context, new DpiScale(1.5, 1.5));
            context.ApplyTemplate();
            context.Measure(new Size(360, 800));
            context.Arrange(new Rect(new Point(), context.DesiredSize));
            context.UpdateLayout();
            Require(Math.Abs(VisualTreeHelper.GetDpi(context).DpiScaleX - 1.5) < .001 &&
                context.ActualWidth >= 160 && context.ActualWidth <= 360 && context.ActualHeight < 800,
                "Independent context menu DPI/layout invalid.");
            var visible = context.Items.OfType<MenuItem>().Where(i => i.Visibility == Visibility.Visible).ToArray();
            Require(visible.Length >= 6 && visible.All(i => i.ActualHeight >= 30 && i.ActualWidth >= 140 &&
                i.Icon is System.Windows.Shapes.Path { ActualWidth: > 0, ActualHeight: > 0 }),
                "150% context menu template clipped or missing readable commands/icons.");
            var bounds = visible.Select(i => new Rect(i.TranslatePoint(new Point(), context), i.RenderSize)).ToArray();
            Require(bounds.All(p => p.Right <= context.ActualWidth + .5 && p.Bottom <= context.ActualHeight + .5) &&
                bounds.Zip(bounds.Skip(1), (a,b) => a.Bottom <= b.Top + .5).All(v => v),
                "150% context menu rows overlap or exceed the independent root.");
            Console.WriteLine("Detached context menu geometry verified at 150%; physical monitor switching not exercised.");
        }
        finally
        {
            context.RaiseEvent(new RoutedEventArgs(ContextMenu.ClosedEvent, context));
            detached.Close();
        }
    }

    public void Capture(SmokeScreenshots screenshots, string name)
    {
        Sync();
        screenshots.Capture(menu, name, SmokeScreenshots.Kind.Menu);
    }

    public void CaptureCompositedIfAvailable(SmokeScreenshots screenshots, string name)
    {
        // Inspect the actual composited popup once; CaptureNative only encodes
        // a PNG for an explicit screenshot request.
        var root = window.Shell;
        try
        {
            var menuTop = menu.PointToScreen(new Point());
            var menuBottom = menu.PointToScreen(new Point(menu.ActualWidth, menu.ActualHeight));
            var shellTop = root.PointToScreen(new Point());
            var shellBottom = root.PointToScreen(new Point(root.ActualWidth, root.ActualHeight));
            if (!new Rect(shellTop, shellBottom).Contains(new Rect(menuTop, menuBottom)))
            {
                Console.WriteLine("Native context menu screenshot unavailable: popup extends outside the owner client.");
                return;
            }
            using var frame = NativeWindowPixels.TryCapture(window, out string reason);
            if (frame is not null)
            {
                screenshots.CaptureNative(frame.Bitmap, name, SmokeScreenshots.Kind.Shell);
                Console.WriteLine("Captured composited synthetic catalogue and native popup.");
            }
            else Console.WriteLine("Native context menu screenshot unavailable: " + reason);
        }
        catch (InvalidOperationException)
        {
            Console.WriteLine("Native context menu screenshot unavailable: popup visual no longer connected.");
        }
    }

    public void Invoke(string tag)
    {
        var item = Item(tag);
        Require(item.Visibility == Visibility.Visible && item.IsEnabled, "Test attempted to invoke an unavailable menu action.");
        // Close as a normal leaf command would before calling the routed production handler.
        menu.IsOpen = false;
        item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, item));
        Sync();
    }

    public bool IsOpen => menu.IsOpen;
    public void Sync()
    {
        window.Dispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
        window.UpdateLayout();
        if (menu is not null && menu.IsOpen) menu.UpdateLayout();
    }

    public void Dispose()
    {
        menu.IsOpen = false;
        Sync();
    }

    private static void Require(bool condition, string reason)
    {
        if (!condition) throw new InvalidOperationException(reason);
    }
}
