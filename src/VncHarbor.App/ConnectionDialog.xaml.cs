using System.Globalization;
using System.Windows;
using VncHarbor.Core;

namespace VncHarbor.App;

public partial class ConnectionDialog : Window
{
    private readonly ShellViewModel model;
    private readonly ConnectionProfile draft;
    private readonly ConnectionGroup[] groups;

    internal ConnectionDialog(ShellViewModel model, ConnectionProfile? source = null, bool copy = false)
    {
        InitializeComponent();
        NativeWindowTheme.Attach(this);
        MaxHeight = Math.Max(MinHeight, SystemParameters.WorkArea.Height - 24);
        this.model = model;
        Title = source is null ? "New connection" : copy ? "Copy connection" : "Edit connection";
        draft = source is null ? new ConnectionProfile(Guid.NewGuid(), "", "", GroupId: model.CurrentGroup)
            : copy ? source.Duplicate() : source;
        NameBox.Text = draft.Name;
        HostBox.Text = draft.Host;
        PortBox.Text = draft.Port.ToString(CultureInfo.InvariantCulture);
        UserBox.Text = draft.Username ?? "";
        groups = model.Groups.OrderBy(g => g.Name, StringComparer.OrdinalIgnoreCase).ToArray();
        GroupBox.ItemsSource = groups.Select(g => g.Name).Prepend(Catalogue.Ungrouped).ToArray();
        GroupBox.SelectedIndex = Array.FindIndex(groups, g => g.Id == draft.GroupId) + 1;
        string[] levels = ["Viewer default", "0", "1", "2", "3", "4", "5", "6", "7", "8", "9"];
        Quality.ItemsSource = levels;
        Compression.ItemsSource = levels;
        ViewOnly.ItemsSource = new[] { "Viewer default", "On", "Off" };
        Quality.SelectedIndex = draft.Quality + 1 ?? 0;
        Compression.SelectedIndex = draft.Compression + 1 ?? 0;
        ViewOnly.SelectedIndex = draft.ViewOnly switch { true => 1, false => 2, null => 0 };
        Remember.IsEnabled = model.CanRemember;
        Remember.IsChecked = draft.RememberPassword;
        Remember.Checked += (_, _) => { UpdatePasswordHint(); SecretBox.Focus(); };
        Remember.Unchecked += (_, _) => UpdatePasswordHint();
        HostBox.TextChanged += EndpointChanged;
        PortBox.TextChanged += EndpointChanged;
        UserBox.TextChanged += EndpointChanged;
        Closed += (_, _) => SecretBox.Clear();
        UpdatePasswordHint();
        Loaded += (_, _) => { NameBox.Focus(); NameBox.SelectAll(); };
    }

    private string? Username => string.IsNullOrWhiteSpace(UserBox.Text) ? null : UserBox.Text.Trim();

    private void EndpointChanged(object sender, RoutedEventArgs e)
    {
        // A typed replacement also belongs to the endpoint at the time of entry.
        SecretBox.Clear();
        UpdatePasswordHint();
    }

    private void UpdatePasswordHint()
    {
        Feedback.Text = "";
        var remember = Remember.IsChecked == true;
        SecretBox.IsEnabled = Remember.IsEnabled && remember;
        if (!SecretBox.IsEnabled) SecretBox.Clear();
        bool changed = draft.RememberPassword && (HostBox.Text.Trim() != draft.Host ||
            !int.TryParse(PortBox.Text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var port) ||
            port != draft.Port || Username != draft.Username);
        PasswordHint.Text = !Remember.IsEnabled ? "Password storage is unavailable here."
            : changed && remember ? "Address or username changed. Re-enter the password or uncheck to remove it."
            : changed ? "Address or username changed. Save to remove the old password."
            : !remember && draft.RememberPassword ? "Save to remove the saved password."
            : !remember ? "Enter the password in TigerVNC when connecting."
            : draft.RememberPassword ? "Password saved. Leave blank to keep it or type a replacement."
            : "Save in Windows Credential Manager on this PC.";
    }

    private void Save(object sender, RoutedEventArgs e)
    {
        var name = NameBox.Text.Trim();
        if (name.Length == 0 || name.Any(char.IsControl) || model.NameInUse(name, draft.Id))
        {
            Feedback.Text = name.Length == 0 || name.Any(char.IsControl) ? "Enter a connection name." : "That connection name is already in use.";
            NameBox.Focus();
            return;
        }
        if (!int.TryParse(PortBox.Text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int port)
            || port is < 1 or > 65535)
        {
            Feedback.Text = "Enter a TCP port from 1 to 65535.";
            PortBox.Focus();
            return;
        }

        try { TigerVncArguments.Endpoint(HostBox.Text.Trim(), port); }
        catch (ArgumentException)
        {
            Feedback.Text = "Enter a valid host without a port. The full TigerVNC address must fit in 255 bytes.";
            HostBox.Focus();
            return;
        }

        var entry = draft with
        {
            Name = name,
            Host = HostBox.Text.Trim(),
            Port = port,
            Username = Username,
            RememberPassword = Remember.IsChecked == true,
            GroupId = GroupBox.SelectedIndex > 0 ? groups[GroupBox.SelectedIndex - 1].Id : null,
            Quality = Quality.SelectedIndex > 0 ? Quality.SelectedIndex - 1 : null,
            Compression = Compression.SelectedIndex > 0 ? Compression.SelectedIndex - 1 : null,
            ViewOnly = ViewOnly.SelectedIndex switch { 1 => true, 2 => false, _ => null }
        };
        using var password = entry.RememberPassword ? SecretBox.SecurePassword : null;
        if (model.SaveConnection(entry, password) is { } error)
        {
            Feedback.Text = error;
            if (password is { Length: 0 }) SecretBox.Focus();
        }
        else DialogResult = true;
    }
}
