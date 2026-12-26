using System.Windows;
using VncHarbor.Core;

namespace VncHarbor.App;

public partial class GroupDialog : Window
{
    private readonly ShellViewModel model;
    private readonly Guid id;

    internal GroupDialog(ShellViewModel model, ConnectionGroup? group = null)
    {
        InitializeComponent();
        NativeWindowTheme.Attach(this);
        this.model = model;
        id = group?.Id ?? Guid.NewGuid();
        Title = group is null ? "New group" : "Rename group";
        GroupName.Text = group?.Name ?? "";
        Loaded += (_, _) => { GroupName.Focus(); GroupName.SelectAll(); };
    }

    private void Save(object sender, RoutedEventArgs e)
    {
        if (model.SaveGroup(new ConnectionGroup(id, GroupName.Text.Trim())) is { } error) Feedback.Text = error;
        else DialogResult = true;
    }
}
