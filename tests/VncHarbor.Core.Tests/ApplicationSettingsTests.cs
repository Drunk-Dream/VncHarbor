using VncHarbor.Core;
using Xunit;

namespace VncHarbor.Core.Tests;

public sealed class ApplicationSettingsTests
{
    [Fact]
    public void DefaultsAndValidPreferencesRoundTrip()
    {
        var dir = Directory.CreateTempSubdirectory("VncHarbor-settings-test-");
        try
        {
            var settings = new ApplicationSettings(dir.FullName);
            Assert.Equal(new ApplicationPreferences(), settings.Read());
            var updated = new ApplicationPreferences(ApplicationPreferences.Dark, false);
            settings.Save(updated);
            Assert.Equal(updated, new ApplicationSettings(dir.FullName).Read());
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void MissingThemeIsInvalidAndReadDoesNotChangeFile()
    {
        var dir = Directory.CreateTempSubdirectory("VncHarbor-settings-test-");
        try
        {
            var path = Path.Combine(dir.FullName, "application.json");
            const string contents = "{\"minimizeToTray\":true}";
            File.WriteAllText(path, contents);
            Assert.Throws<InvalidDataException>(() => new ApplicationSettings(dir.FullName).Read());
            Assert.Equal(contents, File.ReadAllText(path));
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void InvalidThemeCannotReplaceAValidPreferenceFile()
    {
        var dir = Directory.CreateTempSubdirectory("VncHarbor-settings-test-");
        try
        {
            var settings = new ApplicationSettings(dir.FullName);
            var valid = new ApplicationPreferences(ApplicationPreferences.Light, true);
            settings.Save(valid);
            Assert.Throws<ArgumentException>(() => settings.Save(valid with { Theme = "Unknown" }));
            Assert.Equal(valid, settings.Read());
        }
        finally { dir.Delete(true); }
    }
}
