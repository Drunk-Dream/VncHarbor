using System.ComponentModel;
using System.Windows.Media.Imaging;
using VncHarbor.Core;
using VncHarbor.App.Localization;

namespace VncHarbor.App;

internal sealed class NavEntry(string name, string icon, Guid? groupId = null) : INotifyPropertyChanged
{
    private int count;
    private bool isCurrent;
    public string Name => name;
    public string Label => GroupId is not null ? name : name == Catalogue.All ? Loc.Get("Main_All") : Loc.Get("Main_Favorites");
    public void RefreshLanguage() => PropertyChanged?.Invoke(this, new(nameof(Label)));
    public string Icon { get; } = icon;
    public Guid? GroupId { get; } = groupId;
    public int Count => count;
    public bool IsCurrent => isCurrent;
    public event PropertyChangedEventHandler? PropertyChanged;

    public void Update(string nextName, int nextCount, bool current)
    {
        if (name != nextName) { UpdateValue(ref name,nextName,nameof(Name)); RefreshLanguage(); }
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
    public string GroupLabel => Profile.GroupId is null ? Loc.Get("Main_Ungrouped") : Group;
    public int Art { get; } = art;
    public BitmapSource? PreviewImage { get; private set; }
    public DateTimeOffset? PreviewTime { get; private set; }
    public ConnectionProfile Profile { get; private set; } = initial;
    public ViewerState Session { get; private set; } = initiallyOpen ? ViewerState.Open : ViewerState.Closed;
    public string State => Loc.Get(Session switch { ViewerState.Open => "Main_Open", ViewerState.Starting => "Main_Starting", _ => "Main_Closed" });
    public bool IsOpen => Session == ViewerState.Open;
    private bool isInBatch;
    internal Action<bool>? BatchSelectionRequested { get; set; }
    public bool IsInBatch { get => isInBatch; set => BatchSelectionRequested?.Invoke(value); }
    internal void SetBatchSelected(bool value)
    {
        if (isInBatch == value) return;
        isInBatch = value;
        PropertyChanged?.Invoke(this, new(nameof(IsInBatch)));
    }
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
    public string LastUsed => Profile.LastConnected?.ToLocalTime().ToString("d", Loc.CurrentCulture) ?? Loc.Get("Main_Never");
    public string Details => Loc.Format("Main_DetailsFormat", Name, Address, GroupLabel, State,
        Profile.LastConnected?.ToLocalTime().ToString("G", Loc.CurrentCulture) ?? Loc.Get("Main_Never"),
        PreviewTime?.ToLocalTime().ToString("G", Loc.CurrentCulture) ?? Loc.Get("Main_None"));
    public string AccessibleName => Loc.Format("Main_AccessibleTile", Name, Address, GroupLabel, State) +
        (IsFavorite ? Loc.Get("Main_AccessibleFavorite") : "") +
        (PreviewImage is not null ? Loc.Get("Main_AccessiblePreview") : "");
    public void RefreshLanguage()
    {
        foreach (var name in new[] { nameof(GroupLabel), nameof(State), nameof(LastUsed), nameof(Details), nameof(AccessibleName) })
            PropertyChanged?.Invoke(this, new(name));
    }
}

internal static class Icons
{
    public const string Collection = "M2,2 H7 V7 H2 Z M10,2 H15 V7 H10 Z M2,10 H7 V15 H2 Z M10,10 H15 V15 H10 Z";
    public const string Star = "M8.5,1.5 L10.6,6 L15.5,6.7 L11.9,10.2 L12.8,15.2 L8.5,12.8 L4.2,15.2 L5.1,10.2 L1.5,6.7 L6.4,6 Z";
    public const string Folder = "M1.5,4 Q1.5,2.8 3,2.8 H6.7 L8.1,4.6 H14 Q15.5,4.6 15.5,6 V13.5 Q15.5,14.5 14,14.5 H3 Q1.5,14.5 1.5,13.5 Z";
}
