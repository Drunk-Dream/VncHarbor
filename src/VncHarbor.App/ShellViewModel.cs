using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Security;
using System.Windows;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using VncHarbor.Core;
using System.Runtime.CompilerServices;
using System.Windows.Input;

namespace VncHarbor.App;

internal sealed class ShellViewModel : INotifyPropertyChanged
{
    public const string All = Catalogue.All, Favorites = Catalogue.Favorites;
    public const string CardMode = "Cards", ListMode = "List";
    public const string SystemTheme = ApplicationPreferences.System, LightTheme = ApplicationPreferences.Light, DarkTheme = ApplicationPreferences.Dark;
    public const string RecentSort = "Recently used", NameSort = "Name";

    private IReadOnlyList<ConnectionTile> connections = [];
    private string section = All, view = CardMode, sort = RecentSort, query = "";
    private string notice = "";
    private ConnectionTile? selected;
    private bool compact;

    private readonly IConnectionRepository? repository;
    private readonly LocalDiagnostics? diagnostics;
    private readonly ViewerSessions? viewer;
    private readonly IPreviewCleanup? previews;
    private readonly PreviewStore? previewStore;
    private readonly Dictionary<Guid, ConnectionTile> artwork = [];
    private Catalogue catalogue = Catalogue.Empty;
    private bool readOnly;
    private readonly HashSet<Guid> deleting = [];

    public ShellViewModel(IConnectionRepository? repository = null, ViewerSessions? viewer = null,
        IPreviewCleanup? previews = null, ViewerInstallation? installation = null, ApplicationPreferenceState? preferences = null,
        LocalDiagnostics? diagnostics = null)
    {
        this.repository = repository;
        this.diagnostics = diagnostics;
        this.viewer = viewer;
        Installation = installation;
        Preferences = preferences ?? new ApplicationPreferenceState();
        if (viewer != null) viewer.Changed += ViewerChanged;
        this.previews = previews;
        previewStore = previews as PreviewStore;
        Navigate = new ActionCommand(p =>
        {
            if (p is not string s || !PrimaryNav.Concat(GroupNav).Any(n => n.Name == s)) return;
            section = s;
            query = "";
            Notify(nameof(SearchTerm));
            Refresh();
        });
        ChangeView = new ActionCommand(p =>
        {
            if (p is not string mode || mode is not (CardMode or ListMode)) return;
            if (Set(ref view, mode, nameof(View))) Notify(nameof(IsListView));
        });
        SetSort = new ActionCommand(p =>
        {
            if (p is string value && value is NameSort or RecentSort && Set(ref sort, value, nameof(Sort))) Refresh();
        });
        DismissNotice = new ActionCommand(_ => ShowNotice(""));
        if (repository is not null)
        {
            try
            {
                catalogue = repository.Load();
                if (repository is JsonConnectionRepository json)
                {
                    if (json.RecoveryNotice is { } warning) ShowNotice(warning);
                    if (json.CleanupPending) ShowNotice((Notice + " " + CleanupWarning).Trim());
                }
                diagnostics?.WriteOutcome(DiagnosticLevel.Info, DiagnosticEvent.ConnectionRead,
                    repository is JsonConnectionRepository { RecoveryNotice: not null } ? DiagnosticStatus.Recovered : DiagnosticStatus.Succeeded);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or InvalidDataException)
            {
                diagnostics?.WriteOutcome(DiagnosticLevel.Error, DiagnosticEvent.ConnectionRead, DiagnosticStatus.Failed, ex);
                readOnly = true;
                ShowNotice("Cannot read the catalogue. Check permissions and file version, then restart. Saving is disabled.");
            }
        }
        Rebuild();
        if (previewStore is not null) previewStore.Changed += PreviewChanged;
    }

    public ViewerInstallation? Installation { get; }
    public ICommand Navigate { get; }
    public ICommand ChangeView { get; }
    public ICommand SetSort { get; }
    public ICommand DismissNotice { get; }
    private ObservableCollection<ConnectionTile> items = [];
    public IReadOnlyList<ConnectionTile> Items => items;
    public IReadOnlyList<NavEntry> PrimaryNav { get; } = [
        new(All, Icons.Collection), new(Favorites, Icons.Star)
    ];
    public IReadOnlyList<NavEntry> GroupNav { get; private set; } = [];
    public string ActiveSection => section;
    public string Heading => query.Trim().Length > 0 ? "Search results" : section;
    public string CountLabel => Items.Count.ToString();
    public string Sort => sort;
    public ApplicationPreferenceState Preferences { get; }
    public string View => view;
    public bool IsListView => view == ListMode;
    public bool IsEmpty => Items.Count == 0;
    public bool HasItems => !IsEmpty;
    public string EmptyTitle => query.Trim().Length != 0 ? "No matching connections"
        : section == Favorites ? "No favorites yet" : "No connections yet";
    public string EmptyHint => query.Trim().Length != 0 ? "Try another name, address or group."
        : section == Favorites ? "Favorite connections will appear here." : "Use New connection to add your first desktop.";
    public bool IsCompact { get => compact; set => Set(ref compact, value); }
    public ConnectionTile? Selected { get => selected; set => Set(ref selected, value); }
    public string SearchTerm { get => query; set { if (Set(ref query, value ?? "")) Refresh(); } }
    public string Notice => notice;
    public bool HasNotice => notice.Length > 0;
    public void ShowNotice(string message) { if (Set(ref notice, message, nameof(Notice))) Notify(nameof(HasNotice)); }

    public IReadOnlyList<ConnectionGroup> Groups => catalogue.Groups;
    public Guid? CurrentGroup => Groups.FirstOrDefault(g => g.Name == section)?.Id;

    public void SetPreview(IEnumerable<ConnectionTile> rows)
    {
        if (repository is not null) throw new InvalidOperationException("Preview requires an isolated catalogue.");
        artwork.Clear();
        foreach (var tile in rows) artwork.Add(tile.Profile.Id, tile);
        catalogue = Catalogue.Empty with
        {
            Groups = artwork.Values.Select(t => new ConnectionGroup(t.Profile.GroupId!.Value, t.Group)).Distinct().ToArray(),
            Connections = artwork.Values.Select(t => t.Profile).ToArray()
        };
        Rebuild();
    }

    public bool CanRemember => repository is not null && !readOnly;
    internal bool NameInUse(string name, Guid except) => catalogue.Connections.Any(c => c.Id != except &&
        StringComparer.OrdinalIgnoreCase.Equals(c.Name, name));

    public string? SaveConnection(ConnectionProfile entry, SecureString? password = null)
    {
        if (readOnly) return "Saving disabled. Check the catalogue and restart.";
        if (deleting.Contains(entry.Id)) return "Deletion is in progress.";
        var previous = catalogue.Connections.SingleOrDefault(c => c.Id == entry.Id);
        if (viewer?.State(entry.Id) == ViewerState.Starting) return "Wait for the Viewer to open before editing.";
        if (previous != null && !previous.SameAccount(entry) && viewer?.State(entry.Id) == ViewerState.Open)
            return "Close the Viewer before changing the address or username.";
        if (previous != null) entry = entry with { LastConnected = previous.LastConnected };
        if (entry.RememberPassword)
        {
            if (!CanRemember) return "Password storage is unavailable.";
            if (password is { Length: > 0 }) entry = entry with { CredentialId = Guid.NewGuid() };
            else if (previous?.RememberPassword == true && previous.SameAccount(entry))
                entry = entry with { CredentialId = previous.CredentialId };
            else return "Enter a password or uncheck Save password.";
        }
        else entry = entry with { CredentialId = null };

        var next = catalogue.WithConnection(entry);
        if (next.ValidationError() is { } invalid) return invalid;
        // A closed connection may be edited to target another desktop. Clear its
        // earlier image before committing so no stale preview can cross accounts.
        bool cleared = false;
        if (previous is not null && !previous.SameAccount(entry) && previewStore is not null)
        {
            try
            {
                cleared = connections.Any(t => t.Profile.Id == entry.Id && t.PreviewImage is not null);
                previewStore.Delete(entry.Id);
            }
            catch (Exception) { return "Could not clear the previous desktop preview. Connection unchanged. Retry saving."; }
        }

        var result = Commit(next,
            replacement: entry.RememberPassword && password is { Length: > 0 } ? password : null);
        return cleared && result is not null ? result + " The previous preview was cleared." : result;
    }

    public string? SaveGroup(ConnectionGroup group)
    {
        var current = CurrentGroup;
        var next = catalogue with { Groups = Groups.Where(g => g.Id != group.Id).Append(group).ToArray() };
        return Commit(next, current == group.Id ? group.Name : section);
    }

    public void RemoveGroup(Guid id)
    {
        if (Commit(catalogue.WithoutGroup(id)) is { } error) ShowNotice(error);
    }

    public bool CanClearPreview => previewStore is not null;

    public void ClearPreview(ConnectionProfile profile)
    {
        if (previewStore is null || deleting.Contains(profile.Id) ||
            !catalogue.Connections.Any(c => c.Id == profile.Id)) return;
        try
        {
            previewStore.Delete(profile.Id);
            ShowNotice(viewer?.State(profile.Id) is ViewerState.Starting or ViewerState.Open
                ? "Preview cleared. A later valid frame can update it."
                : "Preview cleared.");
        }
        catch (Exception) { ShowNotice("Could not clear the local preview. Check file permissions and retry."); }
    }

    private PreviewSnapshot? LoadPreview(ConnectionProfile profile)
    {
        try { return previewStore?.Load(profile); }
        catch (Exception) { return null; } // unreadable or mismatched cache must never prevent opening a connection
    }

    private void PreviewChanged(Guid id, PreviewSnapshot? _)
    {
        var dispatcher = Application.Current.Dispatcher;
        if (!dispatcher.CheckAccess())
        {
            if (!dispatcher.HasShutdownStarted)
                dispatcher.InvokeAsync(() => PreviewChanged(id,null),DispatcherPriority.Background);
            return;
        }
        var tile = connections.FirstOrDefault(t => t.Profile.Id == id);
        // Resolve the latest persisted frame against the tile's current account.
        // A delayed notification or a restored older profile cannot reveal a frame
        // captured for the same stable ID at a different endpoint.
        if (tile is not null) ApplyPreview(tile,LoadPreview(tile.Profile));
    }

    private void ApplyPreview(ConnectionTile tile, PreviewSnapshot? snapshot)
    {
        if (snapshot is null) { tile.SetPreview(null,null); return; }
        if (PreviewBitmap.Decode(snapshot.Png) is { } image)
            tile.SetPreview(image,snapshot.CapturedAt);
        else previewStore?.ReportRead(new(PreviewStatus.TileDecodeFailed, PreviewStage.Display));
        // A malformed update never replaces the last usable in-memory frame.
    }

    public bool CheckDeletionAllowed(ConnectionProfile profile)
    {
        if (readOnly) { ShowNotice("Saving disabled. Check the catalogue and restart."); return false; }
        if (viewer?.State(profile.Id) is ViewerState.Starting or ViewerState.Open)
        {
            ShowNotice($"{profile.Name} · Close the TigerVNC Viewer before deleting this connection.");
            return false;
        }
        return true;
    }

    public async Task RemoveAsync(ConnectionProfile profile)
    {
        if (!CheckDeletionAllowed(profile)) return;
        if (!catalogue.Connections.Any(c => c.Id == profile.Id) || !deleting.Add(profile.Id)) return;
        try
        {
            // Preview cleanup is idempotent. Credential removal runs with the
            // catalogue commit so a stale window cannot erase a newer password.
            try
            {
                if (previews is not null) await previews.DeletePreviewAsync(profile.Id);
                else if (profile.ThumbnailTime.HasValue) throw new InvalidOperationException();
            }
            catch (Exception)
            {
                ShowNotice("Could not remove the local preview. Connection kept. Retry deletion.");
                return;
            }

            var next = catalogue with { Connections = catalogue.Connections.Where(c => c.Id != profile.Id).ToArray() };
            if (Commit(next) is { } error)
                ShowNotice(readOnly ? error : $"Connection kept. {error} Retry deletion.");
        }
        finally { deleting.Remove(profile.Id); }
    }

    public Task OpenAsync(ConnectionProfile entry, bool manual = false)
    {
        if (viewer is null) ShowNotice("Viewer launch is disabled in preview mode.");
        else if (!deleting.Contains(entry.Id) && catalogue.Connections.Contains(entry))
            return viewer.OpenAsync(entry,manual);
        return Task.CompletedTask;
    }

    private (Guid Id, string? Message) viewerNotice;
    private void ViewerChanged(Guid id, ViewerState state, string? notice)
    {
        var tile = connections.FirstOrDefault(t => t.Profile.Id == id);
        if (tile == null) return;
        if (viewerNotice == (id, Notice) && (state != ViewerState.Open || Notice.EndsWith(ViewerSessions.Waiting, StringComparison.Ordinal)))
            ShowNotice("");
        if (state == ViewerState.Open && tile.Session == ViewerState.Starting)
        {
            // Last used records a local Viewer window, never a successful login.
            var updated = tile.Profile with { LastConnected = DateTimeOffset.UtcNow };
            var next = catalogue.WithConnection(updated);
            try
            {
                if (!readOnly && repository is not JsonConnectionRepository { RecoveryNotice: not null })
                {
                    repository?.Save(next);
                    if (repository != null) diagnostics?.WriteOutcome(DiagnosticLevel.Info, DiagnosticEvent.ConnectionWrite, DiagnosticStatus.Succeeded);
                    catalogue = next;
                    tile.MarkUsed(updated);
                    // Keep the selected container and keyboard target when promoting a recent row.
                    var index = items.IndexOf(tile);
                    if (Sort == RecentSort && index > 0) items.Move(index, 0);
                }
            }
            catch (Exception ex)
            {
                diagnostics?.WriteOutcome(DiagnosticLevel.Warning, DiagnosticEvent.ConnectionWrite, DiagnosticStatus.Failed, ex);
                notice = "Viewer opened. Could not save the last used time.";
            }
        }
        tile.SetState(state);
        if (notice != null)
        {
            ShowNotice($"{tile.Name} · {notice}");
            viewerNotice = (id, Notice);
        }
    }

    private const string CleanupWarning = "Password cleanup pending. Check Credential Manager and retry saving or restart.";

    private string? Commit(Catalogue next, string? newSection = null, SecureString? replacement = null)
    {
        if (readOnly) return "Saving disabled. Check the catalogue and restart.";
        if (next.ValidationError() is { } error) return error;
        try { repository?.Save(next, replacement); }
        catch (CredentialSaveException ex)
        {
            diagnostics?.WriteOutcome(DiagnosticLevel.Warning, DiagnosticEvent.ConnectionWrite, DiagnosticStatus.Failed, ex);
            readOnly = ex.ReloadRequired;
            return repository is JsonConnectionRepository { CleanupPending: true } && !readOnly
                ? CleanupWarning : ex.Message;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            diagnostics?.WriteOutcome(DiagnosticLevel.Warning, DiagnosticEvent.ConnectionWrite, DiagnosticStatus.Failed, ex);
            if (repository is JsonConnectionRepository { CleanupPending: true }) return "Save failed. " + CleanupWarning;
            return "Save failed. Check disk space and permissions, or restart if another window saved changes.";
        }

        if (repository != null) diagnostics?.WriteOutcome(
            repository is JsonConnectionRepository { CleanupPending: true } ? DiagnosticLevel.Warning : DiagnosticLevel.Info,
            DiagnosticEvent.ConnectionWrite, repository is JsonConnectionRepository { CleanupPending: true } ? DiagnosticStatus.Unavailable : DiagnosticStatus.Succeeded);
        catalogue = next;
        section = newSection ?? section;
        ShowNotice(repository is JsonConnectionRepository { CleanupPending: true } ? CleanupWarning : "");
        Rebuild();
        return null;
    }

    private void Rebuild()
    {
        var groups = Groups.ToDictionary(g => g.Id, g => g.Name);
        connections = catalogue.Connections.Select(c =>
        {
            var image = artwork.GetValueOrDefault(c.Id);
            var tile = new ConnectionTile(c, c.GroupId is Guid id ? groups[id] : Catalogue.Ungrouped,
                image?.Art ?? -1, image?.IsOpen ?? false);
            if (viewer != null) tile.SetState(viewer.State(c.Id));
            if (previewStore is not null) ApplyPreview(tile,LoadPreview(c));
            return tile;
        }).ToArray();
        if (section != Favorites && section != All && CurrentGroup is null) section = All;
        Refresh();
    }

    private void Refresh()
    {
        var term = query.Trim();
        var selectedId = Selected?.Profile.Id;
        IEnumerable<ConnectionTile> filtered = connections;
        if (term.Length > 0)
            filtered = filtered.Where(r => Contains(r.Name, term) || Contains(r.Address, term) || Contains(r.Group, term));
        else if (section != All)
            filtered = filtered.Where(r => section == Favorites ? r.IsFavorite : r.Group == section);

        items = new ObservableCollection<ConnectionTile>(sort == NameSort
            ? filtered.OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase)
            : filtered.OrderByDescending(r => r.Profile.LastConnected).ThenBy(r => r.Name, StringComparer.OrdinalIgnoreCase));
        RefreshNavigation(term.Length == 0);
        foreach (var p in new[] { nameof(ActiveSection), nameof(Heading), nameof(CountLabel), nameof(Items), nameof(IsEmpty), nameof(HasItems), nameof(EmptyTitle), nameof(EmptyHint) }) Notify(p);
        Selected = Items.FirstOrDefault(r => r.Profile.Id == selectedId);
    }

    private void RefreshNavigation(bool showCurrent)
    {
        PrimaryNav[0].Update(All, connections.Count, showCurrent && section == All);
        PrimaryNav[1].Update(Favorites, connections.Count(r => r.IsFavorite), showCurrent && section == Favorites);

        // Ordinary navigation/filtering updates presentation properties in place. Replacing
        // ItemsSource on every click destroys the focused button and keyboard menu target.
        var existing = GroupNav.ToDictionary(n => n.GroupId!.Value);
        var ordered = Groups.OrderBy(g => g.Name, StringComparer.OrdinalIgnoreCase).Select(g =>
        {
            var nav = existing.GetValueOrDefault(g.Id) ?? new NavEntry(g.Name, Icons.Folder, g.Id);
            nav.Update(g.Name, connections.Count(c => c.Profile.GroupId == g.Id), showCurrent && section == g.Name);
            return nav;
        }).ToArray();
        if (!GroupNav.SequenceEqual(ordered))
        {
            GroupNav = ordered;
            Notify(nameof(GroupNav));
        }
    }

    private static bool Contains(string text, string term) => text.Contains(term, StringComparison.OrdinalIgnoreCase);
    public event PropertyChangedEventHandler? PropertyChanged;
    private void Notify(string name) => PropertyChanged?.Invoke(this, new(name));
    private bool Set<T>(ref T field, T value, [CallerMemberName] string name = "")
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value; Notify(name); return true;
    }

    private sealed class ActionCommand(Action<object?> act) : ICommand
    {
        public bool CanExecute(object? p) => true;
        public void Execute(object? p) => act(p);
        public event EventHandler? CanExecuteChanged { add { } remove { } }
    }
}

internal sealed class NavEntry(string name, string icon, Guid? groupId = null) : INotifyPropertyChanged
{
    private int count;
    private bool isCurrent;
    public string Name => name;
    public string Icon { get; } = icon;
    public Guid? GroupId { get; } = groupId;
    public int Count => count;
    public bool IsCurrent => isCurrent;
    public event PropertyChangedEventHandler? PropertyChanged;

    public void Update(string nextName, int nextCount, bool current)
    {
        UpdateValue(ref name,nextName,nameof(Name));
        UpdateValue(ref count,nextCount,nameof(Count));
        UpdateValue(ref isCurrent,current,nameof(IsCurrent));
    }

    private void UpdateValue<T>(ref T field, T value, string property)
    {
        if (EqualityComparer<T>.Default.Equals(field,value)) return;
        field = value;
        PropertyChanged?.Invoke(this,new(property));
    }
}
internal sealed class ConnectionTile(ConnectionProfile initial, string group, int art = -1, bool initiallyOpen = false)
    : INotifyPropertyChanged
{
    public string Group { get; } = group;
    public int Art { get; } = art;
    public BitmapSource? PreviewImage { get; private set; }
    public DateTimeOffset? PreviewTime { get; private set; }
    public ConnectionProfile Profile { get; private set; } = initial;
    public ViewerState Session { get; private set; } = initiallyOpen ? ViewerState.Open : ViewerState.Closed;
    public string State => Session.ToString();
    public bool IsOpen => Session == ViewerState.Open;
    public event PropertyChangedEventHandler? PropertyChanged;
    public void SetState(ViewerState state)
    {
        if (Session == state) return;
        Session = state;
        foreach (var name in new[] { nameof(State), nameof(IsOpen), nameof(Details), nameof(AccessibleName) })
            PropertyChanged?.Invoke(this, new(name));
    }
    public void SetPreview(BitmapSource? image, DateTimeOffset? captured)
    {
        PreviewImage = image;
        PreviewTime = image is not null ? captured : null;
        foreach (var name in new[] { nameof(PreviewImage), nameof(PreviewTime), nameof(Details), nameof(AccessibleName) })
            PropertyChanged?.Invoke(this,new(name));
    }
    public void MarkUsed(ConnectionProfile profile)
    {
        Profile = profile;
        PropertyChanged?.Invoke(this, new(nameof(LastUsed)));
    }
    public string Name => Profile.Name;
    public string Address => Profile.Address;
    public bool IsFavorite => Profile.IsFavorite;
    public string LastUsed => Profile.LastConnected?.ToLocalTime().ToString("d") ?? "Never";
    public string Details => $"{Name} · {Address} · {Group} · {State}\nLast used: {Profile.LastConnected?.ToLocalTime().ToString("G") ?? "Never"}" +
        $"\nLast preview: {PreviewTime?.ToLocalTime().ToString("G") ?? "None"}";
    public string AccessibleName => $"{Name}, {Address}, {Group}, {State}" + (IsFavorite ? ", favorite" : "") +
        (PreviewImage is not null ? ", saved desktop preview" : "");
}

internal static class Icons
{
    public const string Collection = "M2,2 H7 V7 H2 Z M10,2 H15 V7 H10 Z M2,10 H7 V15 H2 Z M10,10 H15 V15 H10 Z";
    public const string Star = "M8.5,1.5 L10.6,6 L15.5,6.7 L11.9,10.2 L12.8,15.2 L8.5,12.8 L4.2,15.2 L5.1,10.2 L1.5,6.7 L6.4,6 Z";
    public const string Folder = "M1.5,4 Q1.5,2.8 3,2.8 H6.7 L8.1,4.6 H14 Q15.5,4.6 15.5,6 V13.5 Q15.5,14.5 14,14.5 H3 Q1.5,14.5 1.5,13.5 Z";
}
