using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;

namespace VncHarbor.App;

internal static class ThemePalette
{
    public static bool SystemPrefersDark()
    {
        const string key = @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
        try
        {
            return Registry.GetValue(key, "AppsUseLightTheme", 1) is int setting && setting == 0;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or System.IO.IOException)
        {
            return false;
        }
    }

    public static void Apply(ResourceDictionary resources, bool dark)
    {
        Brush("Canvas", "#F6F7FB", "#141620");
        Brush("Surface", "#FFFFFF", "#1B1E2A");
        Brush("SubtleSurface", "#F5F6FD", "#242738");
        Brush("Outline", "#DFE3F0", "#363B50");
        Brush("PrimaryText", "#192237", "#Eff1FA");
        Brush("MutedText", "#56627D", "#A9B2CC");
        Brush("Accent", "#394DBC", "#A8B4FF");
        Brush("AccentStrong", "#374DBA", "#ACB6FF");
        Brush("AccentHover", "#2A3FA5", "#C6CDFF");
        Brush("OnAccent", "#FFFFFF", "#111B4B");
        Brush("Selection", "#E7EBFF", "#30395A");
        Brush("HoverFill", "#EFF1F8", "#2A2F41");
        resources["ThemeName"] = dark ? ShellViewModel.DarkTheme : ShellViewModel.LightTheme;

        void Brush(string label, string light, string night)
        {
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(dark ? night : light)!);
            brush.Freeze();
            resources[label] = brush;
        }
    }
}
