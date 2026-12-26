using System.Text.Json;

namespace VncHarbor.Core;

/// <summary>Per-user manager preferences, independent of connection data.</summary>
public sealed class ApplicationSettings(string directory)
{
    private string FileName => Path.Combine(directory, "application.json");

    public bool ReadMinimizeToTray()
    {
        try
        {
            using var file = File.OpenRead(FileName);
            using var json = JsonDocument.Parse(file);
            if (json.RootElement.ValueKind != JsonValueKind.Object ||
                !json.RootElement.TryGetProperty("minimizeToTray", out var setting) ||
                setting.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                throw new InvalidDataException("Invalid application settings.");
            return setting.GetBoolean();
        }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
    }

    public void SaveMinimizeToTray(bool value)
    {
        Directory.CreateDirectory(directory);
        var temporary = FileName + "." + Guid.NewGuid().ToString("N");
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, new { minimizeToTray = value });
                stream.Flush(true);
            }
            File.Move(temporary, FileName, true);
        }
        finally { File.Delete(temporary); }
    }
}
