using System.Text.Json;

namespace VncHarbor.Core;

public sealed record ApplicationPreferences(string Theme = ApplicationPreferences.System, bool MinimizeToTray = false)
{
    public const string System = "System", Light = "Light", Dark = "Dark";
    public static bool ValidTheme(string? value) => value is System or Light or Dark;
}

/// <summary>Portable manager preferences, independent of connection data.</summary>
public sealed class ApplicationSettings(string directory)
{
    private string FileName => Path.Combine(directory, "application.json");

    public ApplicationPreferences Read()
    {
        try
        {
            using var file = File.OpenRead(FileName);
            using var json = JsonDocument.Parse(file);
            var root = json.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("minimizeToTray", out var setting) ||
                setting.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                throw new InvalidDataException("Invalid application settings.");

            if (!root.TryGetProperty("theme", out var value) ||
                value.ValueKind != JsonValueKind.String ||
                !ApplicationPreferences.ValidTheme(value.GetString()))
                throw new InvalidDataException("Invalid application theme.");
            return new(value.GetString()!, setting.GetBoolean());
        }
        catch (FileNotFoundException) { return new(); }
        catch (DirectoryNotFoundException) { return new(); }
    }

    public void Save(ApplicationPreferences preferences)
    {
        if (!ApplicationPreferences.ValidTheme(preferences.Theme))
            throw new ArgumentException("Invalid application theme.", nameof(preferences));
        Directory.CreateDirectory(directory);
        var temporary = FileName + "." + Guid.NewGuid().ToString("N");
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, new { theme = preferences.Theme, minimizeToTray = preferences.MinimizeToTray });
                stream.Flush(true);
            }
            File.Move(temporary, FileName, true);
        }
        finally { File.Delete(temporary); }
    }
}
