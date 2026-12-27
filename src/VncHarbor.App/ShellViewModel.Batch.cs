using VncHarbor.App.Localization;

namespace VncHarbor.App;

internal sealed partial class ShellViewModel
{
    private readonly HashSet<Guid> batchIds = [];
    private Guid? batchAnchor;
    private bool batchMode;

    public bool IsBatchMode => batchMode;
    public int BatchCount => batchIds.Count;
    public bool HasBatchSelection => BatchCount > 0;
    public string BatchCountLabel => Loc.Format("Main_BatchCount", BatchCount);
    public IReadOnlyCollection<Guid> BatchIds => Items.Select(tile => tile.Profile.Id).Where(batchIds.Contains).ToArray();
    public bool CanExportBatch => CanExchange && HasBatchSelection;

    internal void BeginBatch()
    {
        if (batchMode) return;
        batchMode = true;
        batchAnchor = Selected?.Profile.Id;
        RefreshBatchState();
    }

    internal void ExitBatch()
    {
        batchMode = false;
        batchIds.Clear();
        batchAnchor = null;
        RefreshBatchState();
    }

    internal void ClearBatch()
    {
        batchIds.Clear();
        batchAnchor = null;
        RefreshBatchState();
    }

    internal void SelectAllBatch()
    {
        BeginBatch();
        batchIds.UnionWith(Items.Select(tile => tile.Profile.Id));
        RefreshBatchState();
    }

    internal void ToggleBatch(Guid id)
    {
        SetBatchChecked(id, !batchIds.Contains(id));
    }

    private void SetBatchChecked(Guid id, bool value)
    {
        if (!Items.Any(tile => tile.Profile.Id == id)) return;
        BeginBatch();
        if (value) batchIds.Add(id); else batchIds.Remove(id);
        batchAnchor = id;
        RefreshBatchState();
    }

    internal void SelectBatchRange(Guid id, bool extend)
    {
        var visible = Items.Select(tile => tile.Profile.Id).ToArray();
        int end = Array.IndexOf(visible, id);
        if (end < 0) return;
        BeginBatch();
        int start = batchAnchor is Guid anchor ? Array.IndexOf(visible, anchor) : -1;
        if (start < 0) start = end;
        if (!extend) batchIds.Clear();
        batchIds.UnionWith(visible.Skip(Math.Min(start, end)).Take(Math.Abs(start - end) + 1));
        batchAnchor = visible[start];
        RefreshBatchState();
    }

    private void ReconcileBatchSelection()
    {
        var visible = Items.Select(tile => tile.Profile.Id).ToHashSet();
        batchIds.IntersectWith(visible);
        if (batchAnchor is Guid anchor && !visible.Contains(anchor)) batchAnchor = null;
        RefreshBatchState();
    }

    private void RefreshBatchState()
    {
        foreach (var tile in Items) tile.SetBatchSelected(batchIds.Contains(tile.Profile.Id));
        foreach (var property in new[] { nameof(IsBatchMode), nameof(BatchCount), nameof(BatchCountLabel),
            nameof(BatchIds), nameof(HasBatchSelection), nameof(CanExportBatch), nameof(CanExchange) })
            Notify(property);
    }
}
