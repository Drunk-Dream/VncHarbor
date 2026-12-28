using System.Text.Json;

namespace VncHarbor.Core;

public enum LanguagePreference { System, English, SimplifiedChinese }

public sealed record ApplicationPreferences(string Theme = ApplicationPreferences.System, bool MinimizeToTray = false,
    LanguagePreference Language = LanguagePreference.System, string SortOrder = ApplicationPreferences.RecentSort)
{
    public const string System = "System", Light = "Light", Dark = "Dark";
    public const string RecentSort = "Recent", NameSort = "Name";
    public static bool ValidTheme(string? value) => value is System or Light or Dark;
    public static bool ValidSortOrder(string? value) => value is RecentSort or NameSort;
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
            var language = LanguagePreference.System;
            // Existing preference files predate language selection.
            if (root.TryGetProperty("language", out var languageValue))
            {
                language = languageValue.ValueKind == JsonValueKind.String ? languageValue.GetString() switch
                {
                    "System" => LanguagePreference.System,
                    "English" => LanguagePreference.English,
                    "SimplifiedChinese" => LanguagePreference.SimplifiedChinese,
                    _ => throw new InvalidDataException("Invalid application language.")
                } : throw new InvalidDataException("Invalid application language.");
            }
            var sortOrder = ApplicationPreferences.RecentSort;
            if (root.TryGetProperty("sortOrder", out var sortValue))
            {
                if (sortValue.ValueKind != JsonValueKind.String ||
                    !ApplicationPreferences.ValidSortOrder(sortValue.GetString()))
                    throw new InvalidDataException("Invalid connection sort order.");
                sortOrder = sortValue.GetString()!;
            }
            return new(value.GetString()!, setting.GetBoolean(), language, sortOrder);
        }
        catch (FileNotFoundException) { return new(); }
        catch (DirectoryNotFoundException) { return new(); }
    }

    public void Save(ApplicationPreferences preferences)
    {
        if (!ApplicationPreferences.ValidTheme(preferences.Theme))
            throw new ArgumentException("Invalid application theme.", nameof(preferences));
        if (!Enum.IsDefined(preferences.Language))
            throw new ArgumentException("Invalid application language.", nameof(preferences));
        if (!ApplicationPreferences.ValidSortOrder(preferences.SortOrder))
            throw new ArgumentException("Invalid connection sort order.", nameof(preferences));
        Directory.CreateDirectory(directory);
        var temporary = FileName + "." + Guid.NewGuid().ToString("N");
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, new { theme = preferences.Theme, minimizeToTray = preferences.MinimizeToTray, language = preferences.Language.ToString(), sortOrder = preferences.SortOrder });
                stream.Flush(true);
            }
            File.Move(temporary, FileName, true);
        }
        finally { File.Delete(temporary); }
    }
}
