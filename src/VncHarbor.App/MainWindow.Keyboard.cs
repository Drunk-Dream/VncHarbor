using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;

namespace VncHarbor.App;

public partial class MainWindow
{
    private bool composing;

    private void AttachKeyboardRouting()
    {
        // IME-enabled is not the same as an ongoing composition. Observe the
        // actual WPF composition lifecycle and let the IME receive its keys.
        AddHandler(TextCompositionManager.PreviewTextInputStartEvent, new TextCompositionEventHandler((_, e) =>
        {
            if (e.TextComposition.AutoComplete == TextCompositionAutoComplete.Off) composing = true;
        }), handledEventsToo: true);
        AddHandler(TextCompositionManager.PreviewTextInputUpdateEvent,
            new TextCompositionEventHandler((_, _) => composing = true), handledEventsToo: true);
        AddHandler(TextCompositionManager.PreviewTextInputEvent,
            new TextCompositionEventHandler((_, _) => composing = false), handledEventsToo: true);
        AddHandler(Keyboard.PreviewLostKeyboardFocusEvent,
            new KeyboardFocusChangedEventHandler((_, _) => composing = false), handledEventsToo: true);
        Deactivated += (_, _) => composing = false;
        if (GroupItems.ContextMenu is { } groupMenu)
            groupMenu.Opened += GroupMenuOpened;
    }

    private void OnWindowKey(object sender, KeyEventArgs e)
    {
        if (e.Handled) return;
        var focus = e.OriginalSource as IInputElement ?? Keyboard.FocusedElement;
        if (ReferenceEquals(focus, this) && Keyboard.FocusedElement is { } actual)
            focus = actual;
        if (RouteShortcut(e.Key, Keyboard.Modifiers, focus, e.IsRepeat))
            e.Handled = true;
    }

    /// <summary>The same dispatcher handles actual Window PreviewKeyDown and isolated routed smoke inputs.</summary>
    internal bool RouteShortcut(Key key, ModifierKeys modifiers, IInputElement? focus, bool isRepeat = false)
    {
        if (!IsActive || !IsEnabled || Model is not { } model || composing ||
            key is Key.ImeProcessed or Key.DeadCharProcessed or Key.System)
            return false;

        // Native Shift+F10/Apps is intentionally unhandled: WPF raises
        // ContextMenuOpening on the focus target and positions the popup.
        if (KeyboardShortcuts.ContextMenu.Matches(key, modifiers) || key == Key.Apps) return false;

        var target = focus as DependencyObject ?? this;
        if (!ReferenceEquals(target, this) && !ReferenceEquals(Window.GetWindow(target), this))
            return false;
        if (ConnectionMenu.IsOpen || BatchMenu.IsOpen || GroupItems.ContextMenu?.IsOpen == true ||
            SortButton.ContextMenu?.IsOpen == true || MoreButton.ContextMenu?.IsOpen == true ||
            Ancestor<MenuItem>(target) is not null || Ancestor<ContextMenu>(target) is not null ||
            Ancestor<ComboBox>(target) is { IsDropDownOpen: true })
            return false;

        bool Matches(KeyboardShortcuts.Chord chord) => chord.Matches(key, modifiers);
        bool textEditor = Ancestor<TextBoxBase>(target) is not null || Ancestor<PasswordBox>(target) is not null ||
            Ancestor<ComboBox>(target) is { IsEditable: true };

        // App-wide controls use their existing mouse entry points / commands.
        // Ctrl+A belongs to a text editor even while batch mode is active.
        if (Matches(KeyboardShortcuts.Search))
        {
            if (SearchBox.IsEnabled && SearchBox.IsVisible && !isRepeat)
            {
                SearchBox.Focus();
                SearchBox.SelectAll();
            }
            return true;
        }
        if (Matches(KeyboardShortcuts.New))
        {
            if (!isRepeat && !model.IsBatchMode && NewButton.IsEnabled && NewButton.IsVisible)
                NewConnection(NewButton, new RoutedEventArgs());
            return true;
        }
        if (Matches(KeyboardShortcuts.Cards) || Matches(KeyboardShortcuts.List))
        {
            var button = Matches(KeyboardShortcuts.Cards) ? CardsButton : ListButton;
            if (!isRepeat && button.IsEnabled && button.IsVisible && button.Command is { } command &&
                command.CanExecute(button.CommandParameter))
                command.Execute(button.CommandParameter);
            return true;
        }
        if (Matches(KeyboardShortcuts.Settings))
        {
            if (!isRepeat && AppearanceButton.IsEnabled && AppearanceButton.IsVisible)
                ConfigureSettings(AppearanceButton, new RoutedEventArgs());
            return true;
        }

        if (Matches(KeyboardShortcuts.ExitBatch))
        {
            if (model.IsBatchMode)
            {
                if (!isRepeat)
                {
                    bool wasToolbar = BatchBar.IsKeyboardFocusWithin;
                    model.ExitBatch();
                    if (wasToolbar) MoreButton.Focus();
                }
                return true;
            }
            if (model.HasNotice || model.SearchTerm.Length > 0)
            {
                if (!isRepeat)
                {
                    if (model.HasNotice) model.DismissNotice.Execute(null);
                    else model.SearchTerm = "";
                }
                return true;
            }
            return false;
        }

        if (textEditor) return false;
        if (Matches(KeyboardShortcuts.SelectAll) && model.IsBatchMode)
        {
            if (!isRepeat && BatchSelectAllButton.IsEnabled) model.SelectAllBatch();
            return true;
        }

        bool toggle = Matches(KeyboardShortcuts.ToggleBatch) && model.IsBatchMode;
        bool connect = Matches(KeyboardShortcuts.Connect);
        bool edit = Matches(KeyboardShortcuts.Edit), delete = Matches(KeyboardShortcuts.Delete);
        if (!toggle && !connect && !edit && !delete) return false;

        // A focused checkbox has native Space semantics. Other focused rows
        // toggle their own stable ID, not the entire selected set.
        if (toggle && Ancestor<CheckBox>(target) is not null) return false;
        if (ConnectionUnder(target, select: false, allowListFocus: true) is { } tile)
        {
            if (isRepeat) return true;
            if (!ReferenceEquals(ConnectionUnder(target, select: true, allowListFocus: true), tile)) return true;
            if (toggle) model.ToggleBatch(tile.Profile.Id);
            else if (connect) Connect(tile);
            else if (edit) Edit(false, tile);
            else DeleteConnection(tile);
            return true;
        }

        if ((edit || delete) && GroupUnder(target) is { } group)
        {
            if (!isRepeat)
            {
                if (edit) RenameGroupById(group.Id);
                else DeleteGroupById(group.Id);
            }
            return true;
        }
        return false;
    }

    // Resolve a currently realized row, never a stale selection retained by
    // another control. The ListBox itself may legitimately own keyboard focus.
    private ConnectionTile? ConnectionUnder(DependencyObject? target, bool select, bool allowListFocus)
    {
        if (target is null || Model is not { } model) return null;
        var row = ItemsControl.ContainerFromElement(ConnectionList, target) as ListBoxItem;
        var tile = row?.DataContext as ConnectionTile;
        if (tile is null && allowListFocus && ReferenceEquals(target, ConnectionList))
            tile = ConnectionList.SelectedItem as ConnectionTile;
        if (tile is null || !model.Items.Contains(tile)) return null;
        if (row is not null && !ReferenceEquals(ConnectionList.ItemContainerGenerator.ItemFromContainer(row), tile))
            return null;
        if (select)
        {
            ConnectionList.SelectedItem = tile;
            if (row is not null && !row.IsKeyboardFocusWithin) row.Focus();
            if (!ReferenceEquals(ConnectionList.SelectedItem, tile) || !ReferenceEquals(model.Selected, tile))
                return null;
        }
        return tile;
    }

    private static T? Ancestor<T>(DependencyObject? target) where T : DependencyObject
    {
        while (target is not null)
        {
            if (target is T match) return match;
            DependencyObject? visualParent = target is Visual or Visual3D ? VisualTreeHelper.GetParent(target) : null;
            target = visualParent ?? (target as FrameworkElement)?.Parent ??
                (target as FrameworkContentElement)?.Parent ??
                (target is ContentElement content ? ContentOperations.GetParent(content) : null);
        }
        return null;
    }
}
