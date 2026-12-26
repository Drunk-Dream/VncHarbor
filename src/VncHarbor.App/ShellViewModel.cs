using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Input;

namespace VncHarbor.App;

// Presentation state only. The release entry point starts with an empty catalogue.
internal sealed class ShellViewModel : INotifyPropertyChanged
{
    public const string All = "All connections", Favorites = "Favorites";
    public const string CardMode = "Cards", ListMode = "List";
    public const string SystemTheme = "System", LightTheme = "Light", DarkTheme = "Dark";
    public const string RecentSort = "Recently used", NameSort = "Name";

    private IReadOnlyList<ConnectionTile> connections = [];
    private string section = All, view = CardMode, theme = SystemTheme, sort = RecentSort, query = "";
    private string notice = "";
    private ConnectionTile? selected;
    private bool compact;

    public ShellViewModel()
    {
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
        SelectTheme = new ActionCommand(p =>
        {
            if (p is string value && value is SystemTheme or LightTheme or DarkTheme)
                Set(ref theme, value, nameof(Theme));
        });
        SetSort = new ActionCommand(p =>
        {
            if (p is string value && value is NameSort or RecentSort && Set(ref sort, value, nameof(Sort))) Refresh();
        });
        AddConnection = new ActionCommand(_ => ShowNotice("Connection editing will be available in a future version."));
        AddGroup = new ActionCommand(_ => ShowNotice("Group editing will be available in a future version."));
        DismissNotice = new ActionCommand(_ => ShowNotice(""));
        Refresh();
    }

    public ICommand Navigate { get; }
    public ICommand ChangeView { get; }
    public ICommand SelectTheme { get; }
    public ICommand SetSort { get; }
    public ICommand AddConnection { get; }
    public ICommand AddGroup { get; }
    public ICommand DismissNotice { get; }
    public IReadOnlyList<ConnectionTile> Items { get; private set; } = [];
    public IReadOnlyList<NavEntry> PrimaryNav { get; private set; } = [];
    public IReadOnlyList<NavEntry> GroupNav { get; private set; } = [];
    public string ActiveSection => section;
    public string Heading => query.Trim().Length > 0 ? "Search results" : section;
    public string CountLabel => Items.Count.ToString();
    public string Sort => sort;
    public string Theme => theme;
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

    // No storage, network or credential access; the same view can later consume real rows.
    public void SetConnections(IEnumerable<ConnectionTile> rows)
    {
        connections = rows.ToArray();
        if (section != Favorites && section != All && !connections.Any(c => c.Group == section)) section = All;
        Refresh();
    }

    private void Refresh()
    {
        var term = query.Trim();
        var selectedId = Selected?.Address;
        IEnumerable<ConnectionTile> filtered = connections;
        if (term.Length > 0)
            filtered = filtered.Where(r => Contains(r.Name, term) || Contains(r.Address, term) || Contains(r.Group, term));
        else if (section != All)
            filtered = filtered.Where(r => section == Favorites ? r.IsFavorite : r.Group == section);

        Items = (sort == NameSort ? filtered.OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase)
                : filtered.OrderBy(r => r.MinutesAgo).ThenBy(r => r.Name, StringComparer.OrdinalIgnoreCase)).ToArray();
        PrimaryNav = [
            new(All, Icons.Collection, connections.Count, term.Length == 0 && section == All),
            new(Favorites, Icons.Star, connections.Count(r => r.IsFavorite), term.Length == 0 && section == Favorites)
        ];
        GroupNav = connections.GroupBy(r => r.Group).OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
            .Select(g => new NavEntry(g.Key, Icons.Folder, g.Count(), term.Length == 0 && section == g.Key)).ToArray();
        foreach (var p in new[] { nameof(ActiveSection), nameof(Heading), nameof(CountLabel), nameof(PrimaryNav),
                                  nameof(GroupNav), nameof(Items), nameof(IsEmpty), nameof(HasItems), nameof(EmptyTitle), nameof(EmptyHint) }) Notify(p);
        Selected = Items.FirstOrDefault(r => r.Address == selectedId);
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

internal sealed record NavEntry(string Name, string Icon, int Count, bool IsCurrent);
internal sealed record ConnectionTile(string Name, string Address, string Group, int Art, bool IsOpen, bool IsFavorite, int MinutesAgo)
{
    public string State => IsOpen ? "Open" : "Closed";
    public string LastUsed => MinutesAgo switch
    {
        < 60 => $"{MinutesAgo} min ago",
        < 1440 => $"{MinutesAgo / 60} hr ago",
        < 2880 => "Yesterday",
        _ => $"{MinutesAgo / 1440} days ago"
    };
    public string AccessibleName => $"{Name}, {Address}, {Group}, {State}";
}

internal static class Icons
{
    public const string Collection = "M2,2 H7 V7 H2 Z M10,2 H15 V7 H10 Z M2,10 H7 V15 H2 Z M10,10 H15 V15 H10 Z";
    public const string Star = "M8.5,1.5 L10.6,6 L15.5,6.7 L11.9,10.2 L12.8,15.2 L8.5,12.8 L4.2,15.2 L5.1,10.2 L1.5,6.7 L6.4,6 Z";
    public const string Folder = "M1.5,4 Q1.5,2.8 3,2.8 H6.7 L8.1,4.6 H14 Q15.5,4.6 15.5,6 V13.5 Q15.5,14.5 14,14.5 H3 Q1.5,14.5 1.5,13.5 Z";
}
