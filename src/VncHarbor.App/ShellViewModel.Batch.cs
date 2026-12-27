using VncHarbor.App.Localization;
using VncHarbor.Core;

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
    private bool CanChangeBatch => CheckBatchTarget(BatchIds) is null;
    public bool CanMoveBatch => CanChangeBatch && Groups.Count > 0;
    public bool CanFavoriteBatch => CanChangeBatch && Items.Any(t => batchIds.Contains(t.Profile.Id) && !t.IsFavorite);
    public bool CanUnfavoriteBatch => CanChangeBatch && Items.Any(t => batchIds.Contains(t.Profile.Id) && t.IsFavorite);
    public bool CanDeleteBatch => CheckBatchDelete(BatchIds) is null;
    public string? BatchDeleteReason => HasBatchSelection ? CheckBatchDelete(BatchIds)?.Render() : null;

    // Commands retain the visible stable-ID snapshot from menu opening and
    // confirmation. Never silently substitute the current selection.
    private MainMessage? CheckBatchTarget(IReadOnlyCollection<Guid> ids)
    {
        if (readOnly) return new MainMessage("Main_ReadOnly");
        var intended = ids.ToHashSet();
        if (!batchMode || intended.Count == 0 || intended.Count != ids.Count ||
            !batchIds.SetEquals(intended) || !intended.SetEquals(BatchIds) ||
            !intended.IsSubsetOf(catalogue.Connections.Select(c => c.Id)))
            return new MainMessage("Main_BatchChanged");
        if (intended.Overlaps(deleting)) return new MainMessage("Main_Deleting");
        return null;
    }

    internal MainMessage? MoveBatch(IReadOnlyCollection<Guid> ids, Guid? groupId)
    {
        if (CheckBatchTarget(ids) is { } error) return error;
        if (groupId is Guid group && !Groups.Any(g => g.Id == group))
            return new MainMessage("Main_BatchGroupUnavailable");
        var intended = ids.ToHashSet();
        if (!catalogue.Connections.Any(c => intended.Contains(c.Id) && c.GroupId != groupId)) return null;
        var next = catalogue with { Connections = catalogue.Connections
            .Select(c => intended.Contains(c.Id) ? c with { GroupId = groupId } : c).ToArray() };
        return Commit(next);
    }

    internal MainMessage? SetBatchFavorite(IReadOnlyCollection<Guid> ids, bool favorite)
    {
        if (CheckBatchTarget(ids) is { } error) return error;
        var intended = ids.ToHashSet();
        if (!catalogue.Connections.Any(c => intended.Contains(c.Id) && c.IsFavorite != favorite)) return null;
        var next = catalogue with { Connections = catalogue.Connections
            .Select(c => intended.Contains(c.Id) ? c with { IsFavorite = favorite } : c).ToArray() };
        return Commit(next);
    }

    internal MainMessage? CheckBatchDelete(IReadOnlyCollection<Guid> ids)
    {
        if (CheckBatchTarget(ids) is { } error) return error;
        return ids.Any(id => viewer?.State(id) is ViewerState.Starting or ViewerState.Open)
            ? new MainMessage("Main_BatchCloseToDelete") : null;
    }

    internal async Task<MainMessage?> DeleteBatchAsync(IReadOnlyCollection<Guid> ids)
    {
        if (CheckBatchDelete(ids) is { } error) return error;
        var intended = ids.ToHashSet();
        var removed = catalogue.Connections.Where(c => intended.Contains(c.Id)).ToArray();

        // No await or UI pump between final guard and entire catalogue commit.
        // Reserve every ID before persisting to block competing local opens/edits.
        deleting.UnionWith(intended);
        try
        {
            var next = catalogue with { Connections = catalogue.Connections.Where(c => !intended.Contains(c.Id)).ToArray() };
            if (Commit(next, removed: intended) is { } failure) return failure;

            // A failed publication must leave the original previews intact.
            // Only after successful publication, clear precisely the deleted IDs.
            bool previewFailed = false;
            foreach (var profile in removed)
            {
                try
                {
                    if (previews is not null) await previews.DeletePreviewAsync(profile.Id);
                    else if (profile.ThumbnailTime.HasValue) throw new InvalidOperationException();
                }
                catch (Exception) { previewFailed = true; }
            }
            if (previewFailed) AppendNotice(new MainMessage("Main_BatchPreviewCleanupFailed"));
            return null;
        }
        finally
        {
            deleting.ExceptWith(intended);
            RefreshBatchState();
        }
    }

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
            nameof(BatchIds), nameof(HasBatchSelection), nameof(CanExportBatch), nameof(CanExchange),
            nameof(CanMoveBatch), nameof(CanFavoriteBatch), nameof(CanUnfavoriteBatch),
            nameof(CanDeleteBatch), nameof(BatchDeleteReason) })
            Notify(property);
    }
}
