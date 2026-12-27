using System.Windows;
using VncHarbor.App.Localization;

namespace VncHarbor.App;

// Dynamic status text retains its formatting inputs, not a prior translation.
internal sealed class SettingsText
{
    private readonly Dictionary<(DependencyObject Target, DependencyProperty Property), Func<string>> values = new();

    public SettingsText(FrameworkElement owner)
    {
        owner.Loaded += (_, _) =>
        {
            Loc.LanguageChanged -= LanguageChanged;
            Loc.LanguageChanged += LanguageChanged;
            Refresh();
        };
        owner.Unloaded += (_, _) => Loc.LanguageChanged -= LanguageChanged;
    }

    public void Set(DependencyObject target, DependencyProperty property, Func<string> value)
    {
        values[(target, property)] = value;
        target.SetValue(property, value());
    }

    private void LanguageChanged(object? sender, EventArgs e) => Refresh();

    private void Refresh()
    {
        foreach (var ((target, property), value) in values)
            target.SetValue(property, value());
    }
}
