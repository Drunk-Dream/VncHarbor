using System.ComponentModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using VncHarbor.App.Localization;

namespace VncHarbor.App;

public partial class MainWindow
{
    private ShellViewModel? batchMenuModel, presentedBatchModel;
    private Guid[]? presentedBatchIds;

    // Return true only when the native single-row context menu should open.
    // A checked row uses the one shared batch menu, for mouse and keyboard.
    internal bool PrepareRowContextMenu(ConnectionTile tile, bool keyboard)
    {
        if (Model is not { } model || !model.Items.Contains(tile)) return false;
        if (!model.IsBatchMode || !tile.IsInBatch) return PrepareConnectionMenu(tile);

        pendingMenuTile = presentedMenuTile = null;
        if (ConnectionList.ItemContainerGenerator.ContainerFromItem(tile) is ListBoxItem row)
            OpenBatchMenu(row, keyboard ? PlacementMode.Bottom : PlacementMode.MousePoint);
        return false;
    }

    private void ShowBatchActions(object sender, RoutedEventArgs e)
    {
        if (Model is { IsBatchMode: true, HasBatchSelection: true })
            OpenBatchMenu(BatchActionsButton, PlacementMode.Bottom);
    }

    private void OpenBatchMenu(FrameworkElement target, PlacementMode placement)
    {
        if (BatchMenu.IsOpen) BatchMenu.IsOpen = false;
        presentedBatchModel = null;
        presentedBatchIds = null;
        BatchMenu.PlacementTarget = target;
        BatchMenu.Placement = placement;
        BatchMenu.IsOpen = true;
    }

    private void BatchMenuOpened(object sender, RoutedEventArgs e)
    {
        DetachBatchMenu();
        presentedBatchModel = null;
        presentedBatchIds = null;
        if (Model is not { IsBatchMode: true, HasBatchSelection: true } model)
        {
            BatchMenu.IsOpen = false;
            return;
        }

        var target = BatchMenu.PlacementTarget;
        if (!ReferenceEquals(target, BatchActionsButton) &&
            ConnectionUnder(target, select: false, allowListFocus: false) is not { IsInBatch: true })
        {
            BatchMenu.IsOpen = false;
            return;
        }

        batchMenuModel = presentedBatchModel = model;
        presentedBatchIds = model.BatchIds.ToArray();
        model.PropertyChanged += BatchMenuModelChanged;
        RefreshBatchMenu(buildDestinations: true);
    }

    // WPF may close the leaf popup before delivering its Click. Preserve the
    // snapshot until that click is consumed; the command still rechecks it.
    private void BatchMenuClosed(object sender, RoutedEventArgs e)
    {
        DetachBatchMenu();
        // A subsequent native toolbar context invocation must not inherit
        // the explicit PlacementTarget left by a selected-row popup.
        BatchMenu.ClearValue(ContextMenu.PlacementTargetProperty);
        BatchMenu.ClearValue(ContextMenu.PlacementProperty);
    }

    private void DetachBatchMenu()
    {
        if (batchMenuModel is not null) batchMenuModel.PropertyChanged -= BatchMenuModelChanged;
        batchMenuModel = null;
    }

    private static bool IsCurrentBatch(ShellViewModel model, IReadOnlyCollection<Guid> ids) =>
        model.IsBatchMode && ids.Count != 0 && model.BatchIds.Count == ids.Count &&
        ids.ToHashSet().SetEquals(model.BatchIds);

    private void BatchMenuModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (!BatchMenu.IsOpen || !ReferenceEquals(batchMenuModel, Model) ||
            batchMenuModel is not { } model || presentedBatchIds is not { } ids) return;
        if (!IsCurrentBatch(model, ids))
        {
            presentedBatchModel = null;
            presentedBatchIds = null;
            BatchMenu.IsOpen = false;
            return;
        }
        // Session changes or persistence availability can affect an already open menu.
        RefreshBatchMenu(buildDestinations: e.PropertyName is nameof(ShellViewModel.Groups));
    }

    private void RefreshBatchMenu(bool buildDestinations)
    {
        if (presentedBatchModel is not { } model || presentedBatchIds is not { } ids) return;
        BatchExportItem.IsEnabled = model.CanExportBatch;
        BatchMoveItem.IsEnabled = model.CanMoveBatch;
        BatchFavoriteItem.Visibility = model.CanFavoriteBatch ? Visibility.Visible : Visibility.Collapsed;
        BatchUnfavoriteItem.Visibility = model.CanUnfavoriteBatch ? Visibility.Visible : Visibility.Collapsed;
        BatchDeleteItem.IsEnabled = model.CanDeleteBatch;
        // A disabled command has a keyboard-accessible reason as well as hover help.
        var reason = model.BatchDeleteReason;
        BatchDeleteItem.ToolTip = reason;
        AutomationProperties.SetHelpText(BatchDeleteItem, reason ?? "");

        if (!buildDestinations) return;
        BatchMoveItem.Items.Clear();
        var selected = model.Items.Where(t => ids.Contains(t.Profile.Id)).Select(t => t.Profile).ToArray();
        AddDestination(null, Loc.Get("Main_Ungrouped"));
        foreach (var group in model.Groups.OrderBy(g => g.Name, StringComparer.OrdinalIgnoreCase))
            AddDestination(group.Id, group.Name);

        void AddDestination(Guid? id, string label)
        {
            var item = new MenuItem
            {
                Header = label, Tag = id,
                Style = (Style)FindResource("BatchDestinationChoice"),
                IsEnabled = selected.Any(profile => profile.GroupId != id),
                ToolTip = label
            };
            AutomationProperties.SetName(item, label);
            ToolTipService.SetShowOnDisabled(item, true);
            item.Click += MoveBatchToGroup;
            BatchMoveItem.Items.Add(item);
        }
    }

    private bool TakeBatchTarget(out ShellViewModel model, out Guid[] ids)
    {
        var targetModel = presentedBatchModel;
        var targetIds = presentedBatchIds;
        presentedBatchModel = null;
        presentedBatchIds = null;
        model = targetModel!;
        ids = targetIds!;
        if (targetModel is not null && targetIds is not null && ReferenceEquals(Model, targetModel) &&
            IsCurrentBatch(targetModel, targetIds)) return true;
        // Never silently apply a stale menu to a different selection.
        if (Model is { } current) current.ShowNotice(new MainMessage("Main_BatchChanged"));
        return false;
    }

    private void ExportBatch(object sender, RoutedEventArgs e)
    {
        if (TakeBatchTarget(out var model, out var ids) && model.CanExportBatch)
            ExportConnections(ids, requireBatchTarget: true);
    }

    private void MoveBatchToGroup(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem item || item.Tag is not null and not Guid ||
            !TakeBatchTarget(out var model, out var ids)) return;
        var destination = item.Tag is Guid groupId ? groupId : (Guid?)null;
        if (model.MoveBatch(ids, destination) is { } error) model.ShowNotice(error);
        RestoreBatchFocus(model);
    }

    private void FavoriteBatch(object sender, RoutedEventArgs e) => ChangeBatchFavorite(true);
    private void UnfavoriteBatch(object sender, RoutedEventArgs e) => ChangeBatchFavorite(false);

    private void ChangeBatchFavorite(bool favorite)
    {
        if (!TakeBatchTarget(out var model, out var ids)) return;
        if (model.SetBatchFavorite(ids, favorite) is { } error) model.ShowNotice(error);
        RestoreBatchFocus(model);
    }

    private async void DeleteBatch(object sender, RoutedEventArgs e)
    {
        if (!TakeBatchTarget(out var model, out var ids)) return;
        if (model.CheckBatchDelete(ids) is { } blocked) { model.ShowNotice(blocked); return; }
        if (!Confirm(Loc.Format("Main_BatchDeletePrompt", ids.Length))) return;
        if (!ReferenceEquals(Model, model) || !IsCurrentBatch(model, ids))
        {
            model.ShowNotice(new MainMessage("Main_BatchChanged"));
            return;
        }
        if (await model.DeleteBatchAsync(ids) is { } error) model.ShowNotice(error);
        RestoreBatchFocus(model);
    }

    // A command may remove its originating row or disable the Batch actions
    // button by exhausting the selected set. Preserve a usable focus target.
    private void RestoreBatchFocus(ShellViewModel model)
    {
        // Wait for native popup/focus restoration; do not steal focus from a
        // control the user reached while asynchronous preview cleanup ran.
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (!ReferenceEquals(Model, model) || !model.IsBatchMode || BatchMenu.IsOpen || !IsActive) return;
            if (Keyboard.FocusedElement is FrameworkElement current && !ReferenceEquals(current, this) &&
                current.IsVisible && current.IsEnabled && ReferenceEquals(Window.GetWindow(current), this)) return;
            if (BatchActionsButton.IsEnabled) BatchActionsButton.Focus();
            else if (BatchSelectAllButton.IsEnabled) BatchSelectAllButton.Focus();
            else BatchExitButton.Focus();
        }), DispatcherPriority.Input);
    }
}
