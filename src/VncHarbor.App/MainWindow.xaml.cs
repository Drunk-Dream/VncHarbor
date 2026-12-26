using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace VncHarbor.App;

public partial class MainWindow : Window
{
    private ShellViewModel? Model => DataContext as ShellViewModel;
    public MainWindow() => InitializeComponent();

    private void OnWindowSizeChanged(object sender, SizeChangedEventArgs e) => Adapt(Shell.ActualWidth);
    internal void Adapt(double width)
    {
        var compact = width < 920;
        if (Model is { } model) model.IsCompact = compact;
        SidebarWidth.Width = new GridLength(compact ? 184 : 190);
        TitleLane.Width = compact ? new GridLength(1, GridUnitType.Star) : GridLength.Auto;
        Grid.SetColumnSpan(SectionHeading, compact ? 2 : 1);
        SectionHeading.HorizontalAlignment = HorizontalAlignment.Left;
        Grid.SetColumn(Commands, compact ? 0 : 1);
        Grid.SetRow(Commands, compact ? 1 : 0);
        Grid.SetColumnSpan(Commands, compact ? 2 : 1);
        Commands.Margin = compact ? new Thickness(0,10,0,0) : new Thickness(0);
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

    private void ReflectChoices(object sender, RoutedEventArgs e)
    {
        if (sender is not ContextMenu menu || Model is not { } vm) return;
        foreach (var item in menu.Items.OfType<MenuItem>())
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
    private void BeforeDetailsMenu(object sender, ContextMenuEventArgs e) { if (Model?.Selected is null) e.Handled = true; }
    private void ShowDetails(object sender, RoutedEventArgs e)
    {
        if (Model?.Selected is { } item) Model.ShowNotice($"{item.Name} · {item.Address} · {item.Group} · {item.State}");
    }
    private void CopyAddress(object sender, RoutedEventArgs e)
    {
        if (Model?.Selected is not { } item) return;
        try { Clipboard.SetText(item.Address); Model.ShowNotice("Address copied."); }
        catch (System.Runtime.InteropServices.ExternalException) { Model.ShowNotice("Clipboard is busy. Try again."); }
    }
}
