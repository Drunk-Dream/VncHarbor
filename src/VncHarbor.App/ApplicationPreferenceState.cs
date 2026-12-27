using System.Windows;
using VncHarbor.Core;

namespace VncHarbor.App;

/// <summary>One applied manager preference snapshot. Changes are applied only after persistence succeeds.</summary>
internal sealed class ApplicationPreferenceState
{
    private readonly ApplicationSettings? store;
    private readonly LocalDiagnostics? diagnostics;
    public ApplicationPreferences Current { get; private set; } = new();
    public string? LoadWarning { get; private set; }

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
            LoadWarning = "Application settings could not be read. System theme and direct exit are in use until a preference is successfully changed.";
        }
    }

    public void Save(ApplicationPreferences value)
    {
        if (!ApplicationPreferences.ValidTheme(value.Theme))
            throw new ArgumentException("Invalid theme.", nameof(value));
        // No live change until the durable write has succeeded.
        try
        {
            store?.Save(value);
            Current = value;
            LoadWarning = null;
            ApplyTheme();
            if (store != null) diagnostics?.WriteOutcome(DiagnosticLevel.Info, DiagnosticEvent.SettingsWrite, DiagnosticStatus.Succeeded);
        }
        catch (Exception ex)
        {
            diagnostics?.WriteOutcome(DiagnosticLevel.Warning, DiagnosticEvent.SettingsWrite, DiagnosticStatus.Failed, ex);
            throw;
        }
    }

    public void SetTheme(string theme) => Save(Current with { Theme = theme });

    public void ApplyTheme() => ThemePalette.Apply(Application.Current.Resources,
        Current.Theme == ApplicationPreferences.Dark ||
        Current.Theme == ApplicationPreferences.System && ThemePalette.SystemPrefersDark());
}
