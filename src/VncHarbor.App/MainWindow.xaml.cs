using VncHarbor.Core;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace VncHarbor.App;

public partial class MainWindow : Window
{
    private ShellViewModel? Model => DataContext as ShellViewModel;
    internal ManagerLifecycle? Lifecycle { get; set; }
    public MainWindow() => InitializeComponent();

    private void OnWindowSizeChanged(object sender, SizeChangedEventArgs e) => Adapt(Shell.ActualWidth);
    internal void Adapt(double width)
    {
        var compact = width < 920;
        if (Model is { } model) model.IsCompact = compact;
        SidebarWidth.Width = new GridLength(compact ? 184 : 190);

        // Reserve a readable search input before allocating space to the section heading.
        var inset = (Thickness)FindResource("PageInset");
        var available = width - SidebarWidth.Width.Value - inset.Left - inset.Right;
        const double minimumSearch = 132; // includes icon, border and inset
        const double minimumHeading = 100;
        const double headingGap = 14;
        // Sort, segmented view, primary action and appearance, including inter-control margins.
        var fixedCommands = compact ? 199d : 244d;
        var wrap = available < minimumHeading + headingGap + minimumSearch + fixedCommands;

        TitleLane.Width = wrap ? new GridLength(1, GridUnitType.Star) : GridLength.Auto;
        SectionHeading.MaxWidth = wrap
            ? Math.Max(minimumHeading, Math.Min(245, available - 50 - headingGap))
            : Math.Clamp(available - fixedCommands - minimumSearch - headingGap, minimumHeading, compact ? 200 : 245);
        SectionHeading.HorizontalAlignment = HorizontalAlignment.Left;

        // Same controls and bindings in both arrangements; only the primary action moves to row one.
        if (wrap && NewButton.Parent == Commands)
        {
            Commands.Children.Remove(NewButton);
            Header.Children.Add(NewButton);
        }
        else if (!wrap && NewButton.Parent == Header)
        {
            Header.Children.Remove(NewButton);
            // Preserve keyboard traversal and the declared command order.
            Commands.Children.Insert(3,NewButton);
        }
        Grid.SetColumn(NewButton, wrap ? 1 : 3);
        Grid.SetRow(NewButton, 0);
        NewButton.HorizontalAlignment = wrap ? HorizontalAlignment.Right : HorizontalAlignment.Stretch;

        Grid.SetColumn(Commands, wrap ? 0 : 1);
        Grid.SetRow(Commands, wrap ? 1 : 0);
        Grid.SetColumnSpan(Commands, wrap ? 2 : 1);
        Commands.Margin = wrap ? new Thickness(0,10,0,0) : new Thickness(0);
        SearchFrame.Width = wrap ? double.NaN : 290;
        SearchFrame.HorizontalAlignment = wrap ? HorizontalAlignment.Stretch : HorizontalAlignment.Right;
        SearchPlaceholder.Text = compact ? "Search" : "Search connections";
        NewButtonLabel.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        NewButton.Width = compact ? (double)FindResource("ControlHeight") : double.NaN;
        NewButtonIcon.Width = NewButtonIcon.Height = compact ? (double)FindResource("IconSize") : 13;
        if (compact) NewButton.Padding = new Thickness(0);
        else NewButton.ClearValue(Control.PaddingProperty);
        GroupColumnHeader.Visibility = LastColumnHeader.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
    }

    private void OnWindowKey(object sender, KeyEventArgs e)
    {
        if (Keyboard.Modifiers == ModifierKeys.Control)
        {
            if (e.Key == Key.F) { SearchBox.Focus(); SearchBox.SelectAll(); e.Handled = true; }
            else if (e.Key is Key.D1 or Key.D2) { Model?.ChangeView.Execute(e.Key == Key.D1 ? ShellViewModel.CardMode : ShellViewModel.ListMode); e.Handled = true; }
        }
        else if (e.Key == Key.Escape && Model is { } model)
        {
            if (model.HasNotice) model.DismissNotice.Execute(null);
            else if (model.SearchTerm.Length > 0) model.SearchTerm = "";
            else return;
            e.Handled = true;
        }
    }

    private void ShowMenu(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || button.ContextMenu is not ContextMenu menu) return;
        menu.PlacementTarget = button;
        menu.Placement = PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    private void ConfigureApplication(object sender, RoutedEventArgs e)
    {
        if (Lifecycle is not { } lifecycle)
        {
            Model?.ShowNotice("Application settings are disabled in preview mode.");
            return;
        }
        var dialog = new ApplicationDialog(lifecycle) { Owner = this };
        if (dialog.ShowDialog() == true) Model?.ShowNotice("Application settings saved.");
        AppearanceButton.Focus();
    }

    private void ConfigureViewer(object sender, RoutedEventArgs e)
    {
        if (Model?.Installation is not { } installation)
        {
            Model?.ShowNotice("Viewer settings are disabled in preview mode.");
            return;
        }
        var dialog = new ViewerDialog(installation) { Owner = this };
        if (dialog.ShowDialog() == true) Model?.ShowNotice("Viewer settings saved. Open a connection to use it.");
        AppearanceButton.Focus();
    }

    private void ReflectChoices(object sender, RoutedEventArgs e)
    {
        if (sender is not ContextMenu menu || Model is not { } vm) return;
        foreach (var item in menu.Items.OfType<MenuItem>().Where(i => i.IsCheckable))
            item.IsChecked = Equals(item.Tag, vm.Theme) || Equals(item.Tag, vm.Sort);
    }
    private void ChooseTheme(object sender, RoutedEventArgs e) => Model?.SelectTheme.Execute(((MenuItem)sender).Tag);
    private void ChooseSort(object sender, RoutedEventArgs e) => Model?.SetSort.Execute(((MenuItem)sender).Tag);

    private void SelectUnderPointer(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject hit && ItemsControl.ContainerFromElement(ConnectionList,hit) is ListBoxItem item)
        { item.IsSelected = true; item.Focus(); }
    }
    private void OnListScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (e.OriginalSource is ScrollViewer scroll)
            TableHead.Margin = new Thickness(11,0,11 + (scroll.ComputedVerticalScrollBarVisibility == Visibility.Visible ? (scroll.Template?.FindName("PART_VerticalScrollBar",scroll) is ScrollBar bar ? bar.ActualWidth : 14) : 0),6);
    }
    private void BeforeDetailsMenu(object sender, ContextMenuEventArgs e)
    {
        if (Model?.Selected is not { } item || (e.CursorLeft >= 0 &&
            e.OriginalSource is DependencyObject source && ItemsControl.ContainerFromElement(ConnectionList, source) is null))
        {
            e.Handled = true;
            return;
        }
        FavoriteItem.IsChecked = item.IsFavorite;
        ManualConnectItem.IsEnabled = item.Session == ViewerState.Closed;
        ClearPreviewItem.IsEnabled = Model!.CanClearPreview;
    }

    private void NewConnection(object sender, RoutedEventArgs e)
    {
        if (Model is { } model) new ConnectionDialog(model) { Owner = this }.ShowDialog();
    }

    private void EditSelected(object sender, RoutedEventArgs e) => Edit(false);
    private void DuplicateSelected(object sender, RoutedEventArgs e) => Edit(true);
    private void Edit(bool copy)
    {
        if (Model is { Selected: { } tile } model)
            new ConnectionDialog(model, tile.Profile, copy) { Owner = this }.ShowDialog();
    }

    private void ToggleFavorite(object sender, RoutedEventArgs e)
    {
        if (Model is { Selected: { } tile } model &&
            model.SaveConnection(tile.Profile with { IsFavorite = !tile.IsFavorite }) is { } error)
            model.ShowNotice(error);
    }

    private async void DeleteSelected(object sender, RoutedEventArgs e)
    {
        if (Model is { Selected: { } tile } model && model.CheckDeletionAllowed(tile.Profile) &&
            Confirm($"Delete ‘{tile.Name}’ and its local credential and preview?"))
            await model.RemoveAsync(tile.Profile);
    }

    private bool Confirm(string question) => MessageBox.Show(this, question, "VncHarbor",
        MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;

    private async void OpenRow(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left && Model is { } model && e.OriginalSource is DependencyObject hit &&
            ItemsControl.ContainerFromElement(ConnectionList, hit) is ListBoxItem { DataContext: ConnectionTile tile })
            await model.OpenAsync(tile.Profile);
    }

    private async void OpenSelected(object sender, RoutedEventArgs e)
    {
        if (Model is { Selected: { } tile } model) await model.OpenAsync(tile.Profile);
    }

    private async void OpenManual(object sender, RoutedEventArgs e)
    {
        if (Model is { Selected: { } tile } model) await model.OpenAsync(tile.Profile, manual:true);
    }

    private void RowKey(object sender, KeyEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.None || Model?.Selected is null) return;
        switch (e.Key)
        {
            case Key.Enter: OpenSelected(sender, e); break;
            case Key.F2: Edit(false); break;
            case Key.Delete: DeleteSelected(sender, e); break;
            default: return;
        }
        e.Handled = true;
    }

    private ConnectionGroup? menuGroup;

    private void BeforeGroupMenu(object sender, ContextMenuEventArgs e)
    {
        menuGroup = GroupUnder(e.OriginalSource);
        e.Handled = menuGroup is null;
    }

    private ConnectionGroup? GroupUnder(object source)
    {
        var container = source is DependencyObject hit
            ? ItemsControl.ContainerFromElement(GroupItems, hit) as FrameworkElement : null;
        return container?.DataContext is NavEntry nav ? Model?.Groups.SingleOrDefault(g => g.Id == nav.GroupId) : null;
    }

    private void GroupKey(object sender, KeyEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.None || e.Key is not (Key.F2 or Key.Delete) ||
            GroupUnder(e.OriginalSource) is not { } group) return;
        menuGroup = group;
        if (e.Key == Key.F2) RenameGroup(sender,e);
        else DeleteGroup(sender,e);
        e.Handled = true;
    }

    private void NewGroup(object sender, RoutedEventArgs e)
    {
        if (Model is { } model) new GroupDialog(model) { Owner = this }.ShowDialog();
    }

    private void RenameGroup(object sender, RoutedEventArgs e)
    {
        if (Model is { } model && menuGroup is not null)
            new GroupDialog(model, menuGroup) { Owner = this }.ShowDialog();
    }

    private void DeleteGroup(object sender, RoutedEventArgs e)
    {
        if (menuGroup is { } group && Confirm($"Delete group ‘{group.Name}’? Its connections will become ungrouped."))
            Model?.RemoveGroup(group.Id);
    }

    private void ClearSelectedPreview(object sender, RoutedEventArgs e)
    {
        if (Model is { Selected: { } tile } model) model.ClearPreview(tile.Profile);
    }

    private void ShowDetails(object sender, RoutedEventArgs e)
    {
        if (Model?.Selected is { } item) Model.ShowNotice(item.Details);
    }
    private void CopyAddress(object sender, RoutedEventArgs e)
    {
        if (Model?.Selected is not { } item) return;
        try { Clipboard.SetText(item.Address); Model.ShowNotice("Address copied."); }
        catch (System.Runtime.InteropServices.ExternalException) { Model.ShowNotice("Clipboard is busy. Try again."); }
    }
}
