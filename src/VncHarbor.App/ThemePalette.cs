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
        Brush("Canvas", "#F6F7FA", "#151922");
        Brush("Navigation", "#FBFCFE", "#191E29");
        Brush("Surface", "#FFFFFF", "#202632");
        Brush("SubtleSurface", "#E9EDF3", "#2A3241");
        Brush("Outline", "#DDE2E9", "#394253");
        Brush("PrimaryText", "#1C2638", "#EAF0F9");
        Brush("MutedText", "#546276", "#AFBDCF");
        Brush("Accent", "#4058AF", "#B3C3FF");
        Brush("AccentStrong", "#425DB4", "#ADBEFA");
        Brush("OnAccent", "#FFFFFF", "#152451");
        Brush("Selection", "#E5EBFB", "#303E61");
        Brush("HoverFill", "#EDF1F8", "#2A3446");
        Brush("OpenState", "#167364", "#79D2B1");
        Brush("ErrorText", "#A12631", "#FFADB4");
        resources["ThemeName"] = dark ? ShellViewModel.DarkTheme : ShellViewModel.LightTheme;
        NativeWindowTheme.ApplyToOpenWindows(dark);

        void Brush(string label, string light, string night)
        {
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(dark ? night : light)!);
            brush.Freeze();
            resources[label] = brush;
        }
    }
}
