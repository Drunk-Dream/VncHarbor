using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using VncHarbor.App.Localization;

namespace VncHarbor.App;

internal partial class ImportConflictsDialog : Window
{
    private readonly ImportPlan plan;
    private readonly ConflictRow[] rows;

    internal ImportConflictsDialog(ImportPlan plan)
    {
        InitializeComponent();
        NativeWindowTheme.Attach(this);
        MaxHeight = Math.Max(MinHeight, SystemParameters.WorkArea.Height - 24);
        this.plan = plan;
        rows = plan.Conflicts.Select(c => new ConflictRow(c.Index, c.OriginalName, c.SuggestedName)).ToArray();
        Conflicts.ItemsSource = rows;
        foreach (var row in rows) row.PropertyChanged += RowChanged;
        Loc.LanguageChanged += OnLanguageChanged;
        Closed += (_, _) =>
        {
            Loc.LanguageChanged -= OnLanguageChanged;
            foreach (var row in rows) row.PropertyChanged -= RowChanged;
        };
        Loaded += (_, _) =>
        {
            if (FirstEditor(Conflicts) is { } editor) { editor.Focus(); editor.SelectAll(); }
        };
        OnLanguageChanged(null, EventArgs.Empty);
    }

    internal IReadOnlyDictionary<int, string?> Resolutions { get; private set; } =
        new Dictionary<int, string?>();

    private static TextBox? FirstEditor(DependencyObject node)
    {
        if (node is TextBox editor) return editor;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
            if (FirstEditor(VisualTreeHelper.GetChild(node, i)) is { } child) return child;
        return null;
    }

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        Title = Loc.Get("Exchange_ConflictsTitle");
        Validate();
    }

    private void RowChanged(object? sender, PropertyChangedEventArgs e) => Validate();

    private Dictionary<int, string?> Choices() => rows.ToDictionary(r => r.Index, r => r.Skip ? null : r.Name.Trim());

    private bool Validate()
    {
        bool valid = plan.ValidateResolutions(Choices());
        Feedback.Text = valid ? "" : Loc.Get("Exchange_InvalidConflictNames");
        return ConfirmButton.IsEnabled = valid;
    }

    private void Confirm(object sender, RoutedEventArgs e)
    {
        if (!Validate()) return;
        Resolutions = Choices();
        DialogResult = true;
    }

    private sealed class ConflictRow(int index, string originalName, string suggestion) : INotifyPropertyChanged
    {
        private string name = suggestion;
        private bool skip;
        public int Index { get; } = index;
        public string OriginalName { get; } = originalName;
        public string Name
        {
            get => name;
            set { if (name != value) { name = value; PropertyChanged?.Invoke(this, new(nameof(Name))); } }
        }
        public bool Skip
        {
            get => skip;
            set { if (skip != value) { skip = value; PropertyChanged?.Invoke(this, new(nameof(Skip))); } }
        }
        public event PropertyChangedEventHandler? PropertyChanged;
    }
}
