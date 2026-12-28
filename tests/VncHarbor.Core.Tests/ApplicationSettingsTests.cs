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
            foreach (var language in Enum.GetValues<LanguagePreference>())
            foreach (var sort in new[] { ApplicationPreferences.RecentSort, ApplicationPreferences.NameSort })
            {
                var updated = new ApplicationPreferences(ApplicationPreferences.Dark, false, language, sort);
                settings.Save(updated);
                Assert.Equal(updated, new ApplicationSettings(dir.FullName).Read());
                var json = File.ReadAllText(Path.Combine(dir.FullName, "application.json"));
                Assert.Contains("\"language\":\"" + language + "\"", json);
                Assert.Contains("\"sortOrder\":\"" + sort + "\"", json);
            }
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

    [Theory]
    [InlineData("", LanguagePreference.System)]
    [InlineData(",\"language\":\"English\"", LanguagePreference.English)]
    public void ExistingSettingsDefaultToRecentSortWithoutRewriting(string languageField, LanguagePreference language)
    {
        var dir = Directory.CreateTempSubdirectory("VncHarbor-settings-test-");
        try
        {
            var path = Path.Combine(dir.FullName, "application.json");
            string contents = "{\"theme\":\"Dark\",\"minimizeToTray\":true" + languageField + "}";
            File.WriteAllText(path, contents);
            Assert.Equal(new ApplicationPreferences(ApplicationPreferences.Dark, true, language, ApplicationPreferences.RecentSort),
                new ApplicationSettings(dir.FullName).Read());
            Assert.Equal(contents, File.ReadAllText(path));
        }
        finally { dir.Delete(true); }
    }

    [Theory]
    [InlineData("\"Unknown\"")]
    [InlineData("1")]
    [InlineData("null")]
    public void InvalidLanguageDoesNotSilentlyChangeOrOverwriteSettings(string value)
    {
        var dir = Directory.CreateTempSubdirectory("VncHarbor-settings-test-");
        try
        {
            var settings = new ApplicationSettings(dir.FullName);
            var path = Path.Combine(dir.FullName, "application.json");
            var contents = "{\"theme\":\"System\",\"minimizeToTray\":false,\"language\":" + value + "}";
            File.WriteAllText(path, contents);
            Assert.Throws<InvalidDataException>(() => settings.Read());
            Assert.Equal(contents, File.ReadAllText(path));
            var valid = new ApplicationPreferences(Language: LanguagePreference.English);
            settings.Save(valid);
            Assert.Throws<ArgumentException>(() => settings.Save(valid with { Language = (LanguagePreference)99 }));
            Assert.Equal(valid, settings.Read());
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void InvalidSortOrderDoesNotSilentlyChangeOrOverwriteSettings()
    {
        var dir = Directory.CreateTempSubdirectory("VncHarbor-settings-test-");
        try
        {
            var settings = new ApplicationSettings(dir.FullName);
            var path = Path.Combine(dir.FullName, "application.json");
            const string contents = "{\"theme\":\"System\",\"minimizeToTray\":false,\"sortOrder\":\"Unknown\"}";
            File.WriteAllText(path, contents);
            Assert.Throws<InvalidDataException>(() => settings.Read());
            Assert.Equal(contents, File.ReadAllText(path));
            var valid = new ApplicationPreferences(SortOrder: ApplicationPreferences.NameSort);
            settings.Save(valid);
            Assert.Throws<ArgumentException>(() => settings.Save(valid with { SortOrder = "Unknown" }));
            Assert.Equal(valid, settings.Read());
        }
        finally { dir.Delete(true); }
    }
}
