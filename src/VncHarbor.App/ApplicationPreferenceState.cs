using System.Windows;
using VncHarbor.Core;
using VncHarbor.App.Localization;

namespace VncHarbor.App;

// Persistence succeeded; the presentation update did not. Do not imply a rollback.
internal sealed class PreferencePresentationException(Exception inner)
    : InvalidOperationException("Saved preferences could not be applied to the presentation.", inner) { }

/// <summary>One persisted manager preference snapshot. Presentation changes follow a successful write.</summary>
internal sealed class ApplicationPreferenceState
{
    private readonly ApplicationSettings? store;
    private readonly LocalDiagnostics? diagnostics;
    public ApplicationPreferences Current { get; private set; } = new();
    private bool loadFailed;
    public bool HasLoadWarning => loadFailed;

    public ApplicationPreferenceState(ApplicationSettings? store = null, LocalDiagnostics? diagnostics = null)
    {
        this.store = store;
        this.diagnostics = diagnostics;
        try
        {
            if (store != null)
            {
                Current = store.Read();
                diagnostics?.WriteOutcome(DiagnosticLevel.Info, DiagnosticEvent.SettingsRead, DiagnosticStatus.Succeeded);
            }
        }
        catch (Exception ex)
        {
            diagnostics?.WriteOutcome(DiagnosticLevel.Warning, DiagnosticEvent.SettingsRead, DiagnosticStatus.Failed, ex);
            loadFailed = true;
        }
    }

    public void Save(ApplicationPreferences value)
    {
        if (!ApplicationPreferences.ValidTheme(value.Theme))
            throw new ArgumentException("Invalid theme.", nameof(value));
        if (!Enum.IsDefined(value.Language))
            throw new ArgumentException("Invalid language.", nameof(value));
        if (!ApplicationPreferences.ValidSortOrder(value.SortOrder))
            throw new ArgumentException("Invalid connection sort order.", nameof(value));
        // Persistence and presentation failure have different recovery paths.
        try
        {
            store?.Save(value);
        }
        catch (Exception ex)
        {
            diagnostics?.WriteOutcome(DiagnosticLevel.Warning, DiagnosticEvent.SettingsWrite, DiagnosticStatus.Failed, ex);
            throw;
        }

        var themeChanged = Current.Theme != value.Theme;
        var languageChanged = Current.Language != value.Language;
        Current = value;
        loadFailed = false;
        if (store != null) diagnostics?.WriteOutcome(DiagnosticLevel.Info, DiagnosticEvent.SettingsWrite, DiagnosticStatus.Succeeded);
        try
        {
            if (themeChanged) ApplyTheme();
            if (languageChanged) Loc.Apply(value.Language);
        }
        catch (Exception ex)
        {
            throw new PreferencePresentationException(ex);
        }
    }

    public void SetTheme(string theme) => Save(Current with { Theme = theme });

    public void ApplyTheme() => ThemePalette.Apply(Application.Current.Resources,
        Current.Theme == ApplicationPreferences.Dark ||
        Current.Theme == ApplicationPreferences.System && ThemePalette.SystemPrefersDark());
}
