using VncHarbor.Core;
using VncHarbor.App.Localization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.ComponentModel;

namespace VncHarbor.App;

public partial class MainWindow : Window
{
    internal string? DataDirectory { get; init; }
    private ShellViewModel? Model => DataContext as ShellViewModel;
    public MainWindow()
    {
        InitializeComponent();
        NativeWindowTheme.Attach(this);
        AttachKeyboardRouting();
        Loc.LanguageChanged += OnLanguageChanged;
        DataContextChanged += (_, _) =>
        {
            if (BatchMenu.IsOpen) BatchMenu.IsOpen = false;
            presentedBatchModel = null;
            presentedBatchIds = null;
            DetachBatchMenu();
        };
        Closed += (_, _) =>
        {
            Loc.LanguageChanged -= OnLanguageChanged;
            pendingMenuTile = presentedMenuTile = null;
            pendingGroupId = presentedGroupId = null;
            DetachMenuTile();
            DetachBatchMenu();
        };
    }

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        Model?.RefreshLanguage();
        if (menuTile is not null) RefreshConnectionMenu(menuTile);
        if (BatchMenu.IsOpen) RefreshBatchMenu(buildDestinations: true);
        Adapt(Shell.ActualWidth);
    }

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
        var fixedCommands = compact ? 239d : 284d;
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
        SearchPlaceholder.Text = Loc.Get(compact ? "Main_Search" : "Main_SearchConnections");
        NewButtonLabel.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        NewButton.Width = compact ? (double)FindResource("ControlHeight") : double.NaN;
        NewButtonIcon.Width = NewButtonIcon.Height = compact ? (double)FindResource("IconSize") : 13;
        if (compact) NewButton.Padding = new Thickness(0);
        else NewButton.ClearValue(Control.PaddingProperty);
        GroupColumnHeader.Visibility = LastColumnHeader.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
    }

    private void ShowMenu(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || button.ContextMenu is not ContextMenu menu) return;
        menu.PlacementTarget = button;
        menu.Placement = PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    private void ConfigureSettings(object sender, RoutedEventArgs e)
    {
        if (Model is not { } model) return;
        var priorWarning = model.Preferences.HasLoadWarning;
        new SettingsWindow(model.Preferences, model.Installation, DataDirectory) { Owner = this }.ShowDialog();
        if (priorWarning && !model.Preferences.HasLoadWarning)
            model.SetPreferenceLoadWarning(false);
        AppearanceButton.Focus();
    }

    private void ReflectChoices(object sender, RoutedEventArgs e)
    {
        if (sender is not ContextMenu menu || Model is not { } vm) return;
        foreach (var item in menu.Items.OfType<MenuItem>().Where(i => i.IsCheckable))
            item.IsChecked = Equals(item.Tag, vm.Sort);
    }
    private void ChooseSort(object sender, RoutedEventArgs e)
    {
        Model?.SetSort.Execute(((MenuItem)sender).Tag);
        // A checkable menu item toggles itself before Click; reflect the actual saved choice.
        if (SortButton.ContextMenu is { } menu) ReflectChoices(menu, e);
    }

    internal bool SelectBatchRow(ConnectionTile tile, ModifierKeys modifiers)
    {
        if (Model is not { } model) return false;
        bool control = modifiers.HasFlag(ModifierKeys.Control), shift = modifiers.HasFlag(ModifierKeys.Shift);
        if (!model.IsBatchMode && !control && !shift) return false;
        if (!model.IsBatchMode && control && !shift && model.Selected is { } prior && prior.Profile.Id != tile.Profile.Id)
            model.ToggleBatch(prior.Profile.Id);
        if (shift) model.SelectBatchRange(tile.Profile.Id, control);
        else model.ToggleBatch(tile.Profile.Id);
        return true;
    }

    private void SelectBatchUnderPointer(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is not DependencyObject hit || ItemsControl.ContainerFromElement(ConnectionList, hit) is not ListBoxItem { DataContext: ConnectionTile tile } row) return;
        // The discoverable checkbox owns its click/automation command. Ordinary
        // rows keep the single focused target independent from checked IDs.
        for (DependencyObject? element = hit; element is not null && !ReferenceEquals(element, row); )
        {
            if (element is CheckBox) return;
            element = element is System.Windows.Media.Visual or System.Windows.Media.Media3D.Visual3D
                ? System.Windows.Media.VisualTreeHelper.GetParent(element)
                : (element as FrameworkContentElement)?.Parent;
        }
        if (e.ClickCount > 1 && Model?.IsBatchMode == true) { e.Handled = true; return; }
        if (!SelectBatchRow(tile, Keyboard.Modifiers)) return;
        row.IsSelected = true;
        row.Focus();
        e.Handled = true;
    }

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
    private ConnectionTile? menuTile, pendingMenuTile, presentedMenuTile;

    private void BeforeConnectionMenu(object sender, ContextMenuEventArgs e)
    {
        pendingMenuTile = presentedMenuTile = null;
        ConnectionTile? tile;
        if (e.CursorLeft >= 0)
        {
            // Opening on a scrollbar or empty background must not expose actions
            // for an unrelated selected row.
            tile = ConnectionUnder(e.OriginalSource as DependencyObject, select: true, allowListFocus: false);
        }
        else
        {
            // The native keyboard context menu belongs to the actual focused row;
            // do not substitute selection belonging to another context.
            tile = composing ? null : ConnectionUnder(Keyboard.FocusedElement as DependencyObject,
                select: true, allowListFocus: true);
        }
        e.Handled = tile is null || !PrepareRowContextMenu(tile, keyboard: e.CursorLeft < 0);
    }

    internal bool PrepareConnectionMenu(ConnectionTile tile)
    {
        if (Model is not { } model || !model.Items.Contains(tile) ||
            !ReferenceEquals(ConnectionList.SelectedItem, tile) || !ReferenceEquals(model.Selected, tile))
            return false;
        pendingMenuTile = tile;
        RefreshConnectionMenu(tile);
        return true;
    }

    private void ConnectionMenuOpened(object sender, RoutedEventArgs e)
    {
        var validated = pendingMenuTile;
        // Explicit placement on a realized row is also valid (e.g. a programmatic
        // open). A bare list or unrelated selection is never a fallback target.
        validated ??= ConnectionUnder(ConnectionMenu.PlacementTarget as DependencyObject,
            select: false, allowListFocus: false);
        pendingMenuTile = presentedMenuTile = null;
        if (validated is null || Model is not { } model || !model.Items.Contains(validated) ||
            !ReferenceEquals(ConnectionList.SelectedItem, validated) || !ReferenceEquals(model.Selected, validated))
        {
            ConnectionMenu.IsOpen = false;
            return;
        }
        DetachMenuTile();
        menuTile = presentedMenuTile = validated;
        validated.PropertyChanged += ConnectionMenuTileChanged;
        RefreshConnectionMenu(validated);
    }

    private void ConnectionMenuClosed(object sender, RoutedEventArgs e) => DetachMenuTile();

    private void DetachMenuTile()
    {
        if (menuTile is not null) menuTile.PropertyChanged -= ConnectionMenuTileChanged;
        menuTile = null;
    }

    private void ConnectionSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        // A refresh can replace the selected tile while a menu is open. Close
        // instead of silently retargeting the user's already-visible actions.
        var selected = ConnectionList.SelectedItem;
        if (!ReferenceEquals(selected, presentedMenuTile)) presentedMenuTile = null;
        if (ConnectionMenu?.IsOpen == true && !ReferenceEquals(selected, menuTile))
            ConnectionMenu.IsOpen = false;
    }

    private void ConnectionMenuTileChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (menuTile is not null && e.PropertyName is nameof(ConnectionTile.State) or nameof(ConnectionTile.PreviewImage))
            RefreshConnectionMenu(menuTile);
    }

    private void RefreshConnectionMenu(ConnectionTile tile)
    {
        OpenItem.Header = Loc.Get(tile.Session switch
        {
            ViewerState.Open => "Main_ActivateWindow",
            ViewerState.Starting => "Main_Starting",
            _ => "Main_Connect"
        });
        OpenItem.IsEnabled = tile.Session != ViewerState.Starting;
        ManualConnectItem.Visibility = tile.Session == ViewerState.Closed && tile.Profile.RememberPassword
            ? Visibility.Visible : Visibility.Collapsed;
        FavoriteItem.Header = Loc.Get(tile.IsFavorite ? "Main_Unfavorite" : "Main_Favorite");
        // The existing catalogue transaction rejects writes while starting.
        FavoriteItem.IsEnabled = tile.Session != ViewerState.Starting;
        ClearPreviewItem.Visibility = Model?.CanClearPreview == true && tile.PreviewImage is not null
            ? Visibility.Visible : Visibility.Collapsed;
        DeleteItem.IsEnabled = tile.Session == ViewerState.Closed;
        DeleteItem.ToolTip = DeleteItem.IsEnabled ? null : Loc.Get("Main_CloseToDelete");
    }

    private ConnectionTile? ActionTarget(object sender)
    {
        if (sender is not MenuItem) return null;
        // WPF may close a leaf popup before delivering its Click. Keep the
        // exact presented tile until the action is consumed, but invalidate
        // it immediately if selection is replaced. Never retarget a click.
        var target = presentedMenuTile;
        presentedMenuTile = null;
        return ReferenceEquals(Model?.Selected, target) ? target : null;
    }

    private void NewConnection(object sender, RoutedEventArgs e)
    {
        if (Model is { IsBatchMode: false } model) new ConnectionDialog(model) { Owner = this }.ShowDialog();
    }

    private void EditSelected(object sender, RoutedEventArgs e) => Edit(false, ActionTarget(sender));
    private void DuplicateSelected(object sender, RoutedEventArgs e) => Edit(true, ActionTarget(sender));
    private void Edit(bool copy, ConnectionTile? tile)
    {
        if (Model is { } model && tile is not null && model.Items.Contains(tile))
            new ConnectionDialog(model, tile.Profile, copy) { Owner = this }.ShowDialog();
    }

    private void ToggleFavorite(object sender, RoutedEventArgs e)
    {
        if (Model is { } model && ActionTarget(sender) is { } tile &&
            model.SaveConnection(tile.Profile with { IsFavorite = !tile.IsFavorite }) is { } error)
            model.ShowNotice(error);
    }

    private void DeleteSelected(object sender, RoutedEventArgs e) => DeleteConnection(ActionTarget(sender));

    private async void DeleteConnection(ConnectionTile? tile)
    {
        if (Model is { } model && tile is not null && model.Items.Contains(tile) &&
            model.CheckDeletionAllowed(tile.Profile) && Confirm(Loc.Format("Main_DeletePrompt", tile.Name)) &&
            ReferenceEquals(Model, model) && model.Items.Contains(tile))
            await model.RemoveAsync(tile.Profile); // RemoveAsync rechecks the live session guard.
    }

    // Isolated diagnostics exercise both outcomes without a blocking desktop prompt.
    internal Func<string, bool>? ConfirmOverride { get; set; }
    private bool Confirm(string question) => ConfirmOverride?.Invoke(question) ?? (MessageBox.Show(this, question, "VncHarbor",
        MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes);

    private void OpenRow(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left && Model is { IsBatchMode: false })
            Connect(ConnectionUnder(e.OriginalSource as DependencyObject, select: false, allowListFocus: false));
    }

    private void OpenSelected(object sender, RoutedEventArgs e) => Connect(ActionTarget(sender));

    private async void Connect(ConnectionTile? tile)
    {
        if (Model is { } model && tile is not null && model.Items.Contains(tile) &&
            tile.Session != ViewerState.Starting)
            await model.OpenAsync(tile.Profile);
    }

    private async void OpenManual(object sender, RoutedEventArgs e)
    {
        if (Model is { } model && ActionTarget(sender) is { } tile && tile.Session == ViewerState.Closed && tile.Profile.RememberPassword)
            await model.OpenAsync(tile.Profile, manual:true);
    }

    private Guid? pendingGroupId, presentedGroupId;

    private void BeforeGroupMenu(object sender, ContextMenuEventArgs e)
    {
        pendingGroupId = presentedGroupId = null;
        var target = e.CursorLeft >= 0 ? e.OriginalSource : composing ? null : Keyboard.FocusedElement;
        var group = GroupUnder(target);
        e.Handled = group is null || !PrepareGroupMenu(group.Id);
    }

    internal bool PrepareGroupMenu(Guid id)
    {
        pendingGroupId = presentedGroupId = null;
        if (!CurrentGroupTarget(id)) return false;
        pendingGroupId = id;
        return true;
    }

    private bool CurrentGroupTarget(Guid id) => Model is { } model &&
        model.GroupNav.Any(nav => nav.GroupId == id) && model.Groups.Any(g => g.Id == id);

    private void GroupMenuOpened(object sender, RoutedEventArgs e)
    {
        var target = pendingGroupId;
        pendingGroupId = presentedGroupId = null;
        if (target is not Guid id || !CurrentGroupTarget(id))
        {
            if (sender is ContextMenu menu) menu.IsOpen = false;
            return;
        }
        presentedGroupId = id;
    }

    private ConnectionGroup? GroupUnder(object? source)
    {
        var container = source is DependencyObject hit
            ? ItemsControl.ContainerFromElement(GroupItems, hit) as FrameworkElement : null;
        return container?.DataContext is NavEntry { GroupId: Guid id } nav && CurrentGroupTarget(id) &&
            ReferenceEquals(GroupItems.ItemContainerGenerator.ItemFromContainer(container), nav)
            ? Model?.Groups.SingleOrDefault(g => g.Id == id) : null;
    }

    private Guid? ConsumeGroupTarget()
    {
        var id = presentedGroupId;
        presentedGroupId = null;
        return id;
    }

    private void NewGroup(object sender, RoutedEventArgs e)
    {
        if (Model is { } model) new GroupDialog(model) { Owner = this }.ShowDialog();
    }

    private void RenameGroup(object sender, RoutedEventArgs e) => RenameGroupById(ConsumeGroupTarget());

    private void RenameGroupById(Guid? id)
    {
        if (Model is { } model && id is Guid key && model.Groups.SingleOrDefault(g => g.Id == key) is { } group)
            new GroupDialog(model, group) { Owner = this }.ShowDialog();
    }

    private void DeleteGroup(object sender, RoutedEventArgs e) => DeleteGroupById(ConsumeGroupTarget());

    private void DeleteGroupById(Guid? id)
    {
        if (Model is { } model && id is Guid key &&
            model.Groups.SingleOrDefault(g => g.Id == key) is { } group &&
            Confirm(Loc.Format("Main_DeleteGroupPrompt", group.Name)) && ReferenceEquals(Model, model) && CurrentGroupTarget(key))
            model.RemoveGroup(key);
    }

    private void ClearSelectedPreview(object sender, RoutedEventArgs e)
    {
        if (Model is { } model && ActionTarget(sender) is { } tile && model.CanClearPreview && tile.PreviewImage is not null)
            model.ClearPreview(tile.Profile);
    }

    // Tests verify the exact synthetic address without touching the desktop clipboard.
    internal Action<string>? CopyAddressOverride { get; set; }

    private void CopyAddress(object sender, RoutedEventArgs e)
    {
        if (ActionTarget(sender) is not { } item || Model is not { } model) return;
        try
        {
            if (CopyAddressOverride is { } copy) copy(item.Address);
            else Clipboard.SetText(item.Address);
            model.ShowNotice(new MainMessage("Main_Copied"));
        }
        catch (System.Runtime.InteropServices.ExternalException) { model.ShowNotice(new MainMessage("Main_ClipboardBusy")); }
    }
}
