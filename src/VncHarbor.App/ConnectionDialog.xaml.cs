using System.Globalization;
using System.Windows;
using VncHarbor.Core;
using VncHarbor.App.Localization;

namespace VncHarbor.App;

public partial class ConnectionDialog : Window
{
    private readonly ShellViewModel model;
    private readonly ConnectionProfile draft;
    private readonly ConnectionGroup[] groups;
    private readonly string titleKey;
    private MainMessage? feedback;

    internal ConnectionDialog(ShellViewModel model, ConnectionProfile? source = null, bool copy = false)
    {
        InitializeComponent();
        NativeWindowTheme.Attach(this);
        MaxHeight = Math.Max(MinHeight, SystemParameters.WorkArea.Height - 24);
        this.model = model;
        titleKey = source is null ? "Main_NewConnection" : copy ? "Main_TitleCopy" : "Main_TitleEdit";
        Title = Loc.Get(titleKey);
        draft = source is null ? new ConnectionProfile(Guid.NewGuid(), "", "", GroupId: model.CurrentGroup)
            : copy ? source.Duplicate() with { Name = Loc.Format("Main_CopyName", source.Name) } : source;
        NameBox.Text = draft.Name;
        HostBox.Text = draft.Host;
        PortBox.Text = draft.Port.ToString(CultureInfo.InvariantCulture);
        UserBox.Text = draft.Username ?? "";
        groups = model.Groups.OrderBy(g => g.Name, StringComparer.OrdinalIgnoreCase).ToArray();
        GroupBox.ItemsSource = groups.Select(g => g.Name).Prepend(Loc.Get("Main_Ungrouped")).ToArray();
        GroupBox.SelectedIndex = Array.FindIndex(groups, g => g.Id == draft.GroupId) + 1;
        string[] levels = [Loc.Get("Main_Default"), "0", "1", "2", "3", "4", "5", "6", "7", "8", "9"];
        Quality.ItemsSource = levels;
        Compression.ItemsSource = levels;
        ViewOnly.ItemsSource = new[] { Loc.Get("Main_Default"), Loc.Get("Main_On"), Loc.Get("Main_Off") };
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
        Loc.LanguageChanged += OnLanguageChanged;
        Closed += (_, _) => { Loc.LanguageChanged -= OnLanguageChanged; SecretBox.Clear(); };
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

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        Title = Loc.Get(titleKey);
        ReplaceChoices(GroupBox, groups.Select(g => g.Name).Prepend(Loc.Get("Main_Ungrouped")).ToArray());
        string[] levels = [Loc.Get("Main_Default"), "0", "1", "2", "3", "4", "5", "6", "7", "8", "9"];
        ReplaceChoices(Quality, levels);
        ReplaceChoices(Compression, levels);
        ReplaceChoices(ViewOnly, [Loc.Get("Main_Default"), Loc.Get("Main_On"), Loc.Get("Main_Off")]);
        RenderPasswordHint();
        Feedback.Text = feedback?.Render() ?? "";
    }

    private static void ReplaceChoices(System.Windows.Controls.ComboBox box, string[] items)
    {
        var index = box.SelectedIndex;
        box.ItemsSource = items;
        box.SelectedIndex = index;
    }

    private void SetFeedback(MainMessage? message) { feedback = message; Feedback.Text = message?.Render() ?? ""; }

    private void UpdatePasswordHint()
    {
        SetFeedback(null);
        var remember = Remember.IsChecked == true;
        SecretBox.IsEnabled = Remember.IsEnabled && remember;
        if (!SecretBox.IsEnabled) SecretBox.Clear();
        RenderPasswordHint();
    }

    private void RenderPasswordHint()
    {
        var remember = Remember.IsChecked == true;
        bool changed = draft.RememberPassword && (HostBox.Text.Trim() != draft.Host ||
            !int.TryParse(PortBox.Text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var port) ||
            port != draft.Port || Username != draft.Username);
        PasswordHint.Text = !Remember.IsEnabled ? Loc.Get("Main_PasswordUnavailableHere")
            : changed && remember ? Loc.Get("Main_PasswordChangedReplace")
            : changed ? Loc.Get("Main_PasswordChangedRemove")
            : !remember && draft.RememberPassword ? Loc.Get("Main_PasswordRemove")
            : !remember ? Loc.Get("Main_PasswordManual")
            : draft.RememberPassword ? Loc.Get("Main_PasswordKeep")
            : Loc.Get("Main_PasswordStore");
    }

    private void Save(object sender, RoutedEventArgs e)
    {
        var name = NameBox.Text.Trim();
        if (name.Length == 0 || name.Any(char.IsControl) || model.NameInUse(name, draft.Id))
        {
            SetFeedback(new MainMessage(name.Length == 0 || name.Any(char.IsControl) ? "Main_EnterName" : "Main_NameInUse"));
            NameBox.Focus();
            return;
        }
        if (!int.TryParse(PortBox.Text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int port)
            || port is < 1 or > 65535)
        {
            SetFeedback(new MainMessage("Main_InvalidPort"));
            PortBox.Focus();
            return;
        }

        try { TigerVncArguments.Endpoint(HostBox.Text.Trim(), port); }
        catch (ArgumentException)
        {
            SetFeedback(new MainMessage("Main_InvalidHost"));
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
            SetFeedback(error);
            if (password is { Length: 0 }) SecretBox.Focus();
        }
        else DialogResult = true;
    }
}
