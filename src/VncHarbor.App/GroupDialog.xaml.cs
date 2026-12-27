using System.Windows;
using VncHarbor.Core;
using VncHarbor.App.Localization;

namespace VncHarbor.App;

public partial class GroupDialog : Window
{
    private readonly ShellViewModel model;
    private readonly Guid id;
    private readonly string titleKey;
    private MainMessage? feedback;

    internal GroupDialog(ShellViewModel model, ConnectionGroup? group = null)
    {
        InitializeComponent();
        NativeWindowTheme.Attach(this);
        this.model = model;
        id = group?.Id ?? Guid.NewGuid();
        titleKey = group is null ? "Main_NewGroup" : "Main_TitleRenameGroup";
        Title = Loc.Get(titleKey);
        Loc.LanguageChanged += OnLanguageChanged;
        Closed += (_, _) => Loc.LanguageChanged -= OnLanguageChanged;
        GroupName.Text = group?.Name ?? "";
        Loaded += (_, _) => { GroupName.Focus(); GroupName.SelectAll(); };
    }

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        Title = Loc.Get(titleKey);
        Feedback.Text = feedback?.Render() ?? "";
    }

    private void Save(object sender, RoutedEventArgs e)
    {
        if (model.SaveGroup(new ConnectionGroup(id, GroupName.Text.Trim())) is { } error)
        { feedback = error; Feedback.Text = error.Render(); }
        else DialogResult = true;
    }
}
