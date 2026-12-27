using System.ComponentModel;
using System.Globalization;
using System.Resources;
using System.Windows;
using System.Windows.Data;
using System.Windows.Markup;
using VncHarbor.Core;

namespace VncHarbor.App.Localization;

/// <summary>One UI culture and resource catalogue. Persisted values and diagnostics remain invariant.</summary>
internal sealed class Loc : INotifyPropertyChanged
{
    private static readonly CultureInfo English = CultureInfo.GetCultureInfo("en-US");
    private static readonly CultureInfo Chinese = CultureInfo.GetCultureInfo("zh-CN");
    private static readonly CultureInfo WindowsUi = CultureInfo.CurrentUICulture;
    private static readonly ResourceManager[] Catalogues =
        new[] { "AppStrings", "MainStrings", "SettingsStrings", "ExchangeStrings" }
            .Select(name => new ResourceManager("VncHarbor.App.Localization." + name, typeof(Loc).Assembly))
            .ToArray();
    internal static Loc Source { get; } = new();

    public static CultureInfo CurrentCulture { get; private set; } = Resolve(LanguagePreference.System, WindowsUi);
    public static event EventHandler? LanguageChanged;
    public event PropertyChangedEventHandler? PropertyChanged;
    public string this[string key] => Get(key);
    public XmlLanguage Language => XmlLanguage.GetLanguage(CurrentCulture.IetfLanguageTag);

    internal static CultureInfo Resolve(LanguagePreference preference, CultureInfo systemUi)
    {
        if (preference == LanguagePreference.English) return English;
        if (preference == LanguagePreference.SimplifiedChinese) return Chinese;
        // Do not treat Traditional Chinese (or any unsupported UI language)
        // as Simplified Chinese. Traverse standard .NET culture ancestry.
        for (var culture = systemUi; !culture.Equals(CultureInfo.InvariantCulture); culture = culture.Parent)
            if (culture.Name.Equals("zh-Hans", StringComparison.OrdinalIgnoreCase) ||
                culture.Name.Equals("zh-CN", StringComparison.OrdinalIgnoreCase) ||
                culture.Name.Equals("zh-SG", StringComparison.OrdinalIgnoreCase))
                return Chinese;
        return English;
    }

    public static void Apply(LanguagePreference preference)
    {
        var next = Resolve(preference, WindowsUi);
        // CurrentUICulture affects resource selection only. Never alter the
        // process/thread numeric culture used by unrelated protocol/storage code.
        CultureInfo.CurrentUICulture = next;
        if (next.Equals(CurrentCulture)) return;
        CurrentCulture = next;
        Source.PropertyChanged?.Invoke(Source, new PropertyChangedEventArgs("Item[]"));
        Source.PropertyChanged?.Invoke(Source, new PropertyChangedEventArgs(nameof(Language)));
        LanguageChanged?.Invoke(null, EventArgs.Empty);
    }

    public static string Get(string key)
    {
        foreach (var catalogue in Catalogues)
            if (catalogue.GetString(key, CurrentCulture) is { } value) return value;
        // An absent translation falls back to the neutral English resx in
        // ResourceManager. An absent neutral key is a programmer error.
        return "[" + key + "]";
    }

    public static string Format(string key, params object?[] args) =>
        string.Format(CurrentCulture, Get(key), args);
}

/// <summary>Live one-way WPF resource binding, usable in ordinary views and templates.</summary>
[MarkupExtensionReturnType(typeof(string))]
public sealed class TextExtension : MarkupExtension
{
    public TextExtension(string key) => Key = key;
    public string Key { get; }
    /// <summary>Optional stable shortcut hint, formatted by the localized resource.</summary>
    public string? Hint { get; set; }

    public override object ProvideValue(IServiceProvider serviceProvider)
    {
        var binding = new Binding("[" + Key + "]") { Source = Loc.Source, Mode = BindingMode.OneWay };
        if (Hint is not null)
        {
            binding.Converter = HintFormatter.Instance;
            binding.ConverterParameter = Hint;
        }
        return binding.ProvideValue(serviceProvider);
    }

    private sealed class HintFormatter : IValueConverter
    {
        internal static HintFormatter Instance { get; } = new();
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
            value is string format && parameter is string hint
                ? string.Format(Loc.CurrentCulture, format, hint) : value;

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
            Binding.DoNothing;
    }
}

[MarkupExtensionReturnType(typeof(XmlLanguage))]
public sealed class CultureExtension : MarkupExtension
{
    public override object ProvideValue(IServiceProvider serviceProvider) =>
        new Binding(nameof(Loc.Language)) { Source = Loc.Source, Mode = BindingMode.OneWay }.ProvideValue(serviceProvider);
}
