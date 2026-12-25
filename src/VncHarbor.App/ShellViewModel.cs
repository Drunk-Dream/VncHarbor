using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Input;

namespace VncHarbor.App;

internal sealed class ShellViewModel : INotifyPropertyChanged
{
    public const string All = "All connections";
    public const string Favorites = "Favorites";
    public const string Groups = "Groups";
    public const string CardMode = "Cards";
    public const string ListMode = "List";
    public const string SystemTheme = "System";
    public const string LightTheme = "Light";
    public const string DarkTheme = "Dark";

    private string activeSection = All;
    private string view = CardMode;
    private string theme = SystemTheme;
    private string searchTerm = "";
    private bool settingsVisible;
    private bool noticeVisible;

    public ShellViewModel()
    {
        Navigate = new ActionCommand(value =>
        {
            if (value is string section && (section is All or Favorites or Groups) && Set(ref activeSection, section, nameof(ActiveSection)))
                RefreshPage();
        });
        ChangeView = new ActionCommand(value =>
        {
            if (value is string mode && (mode is CardMode or ListMode) && Set(ref view, mode, nameof(View)))
            {
                Notify(nameof(IsListView));
                Notify(nameof(ViewDescription));
            }
        });
        SelectTheme = new ActionCommand(value =>
        {
            if (value is string selection && (selection is SystemTheme or LightTheme or DarkTheme))
                Set(ref theme, selection, nameof(Theme));
        });
        ToggleSettings = new ActionCommand(_ => Set(ref settingsVisible, !settingsVisible, nameof(IsSettingsVisible)));
        AddConnection = new ActionCommand(_ => Set(ref noticeVisible, true, nameof(IsNoticeVisible)));
        DismissNotice = new ActionCommand(_ => Set(ref noticeVisible, false, nameof(IsNoticeVisible)));
    }

    public string ActiveSection => activeSection;
    public string Theme => theme;
    public string View => view;
    public bool IsListView => view == ListMode;
    public bool IsSettingsVisible => settingsVisible;
    public bool IsNoticeVisible => noticeVisible;
    public string ViewDescription => IsListView ? "LIST VIEW" : "CARD VIEW";
    public string SectionDescription => activeSection switch
    {
        Favorites => "Keep the desktops you use most close at hand.",
        Groups => "Organize your connections with simple, single-level groups.",
        _ => "A single place for all your remote desktops.",
    };
    public string EmptyTitle => !string.IsNullOrWhiteSpace(searchTerm)
        ? "No matching connections"
        : activeSection switch
        {
            Favorites => "No favorites yet",
            Groups => "No groups yet",
            _ => "Your workspace is empty",
        };
    public string EmptyDescription => !string.IsNullOrWhiteSpace(searchTerm)
        ? "Try a different name or address."
        : activeSection switch
        {
            Favorites => "Star connections you visit often. They will appear here.",
            Groups => "Groups will help you keep related connections together.",
            _ => "Add a connection to give your first remote desktop a home.",
        };

    public string SearchTerm
    {
        get => searchTerm;
        set
        {
            if (Set(ref searchTerm, value)) RefreshPage();
        }
    }

    public ICommand Navigate { get; }
    public ICommand ChangeView { get; }
    public ICommand SelectTheme { get; }
    public ICommand ToggleSettings { get; }
    public ICommand AddConnection { get; }
    public ICommand DismissNotice { get; }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void RefreshPage()
    {
        Notify(nameof(SectionDescription));
        Notify(nameof(EmptyTitle));
        Notify(nameof(EmptyDescription));
    }

    private void Notify(string name) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    private bool Set<T>(ref T field, T value, [CallerMemberName] string property = "")
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        Notify(property);
        return true;
    }

    private sealed class ActionCommand(Action<object?> execute) : ICommand
    {
        public bool CanExecute(object? parameter) => true;
        public void Execute(object? parameter) => execute(parameter);
        public event EventHandler? CanExecuteChanged { add { } remove { } }
    }
}
