using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using VncHarbor.Core;

namespace VncHarbor.App;

/// <summary>Apply the effective app theme to the standard native window frame.</summary>
internal static class NativeWindowTheme
{
    // DWMWA_USE_IMMERSIVE_DARK_MODE, documented on Windows 11. Older builds
    // may reject it; the native system frame remains usable in that case.
    private const int ImmersiveDarkMode = 20;

    internal static void Attach(Window window)
    {
        window.SourceInitialized += (_, _) => Apply(window,
            Equals(Application.Current.Resources["ThemeName"], ApplicationPreferences.Dark));
    }

    internal static void ApplyToOpenWindows(bool dark)
    {
        foreach (Window window in Application.Current.Windows) Apply(window, dark);
    }

    private static void Apply(Window window, bool dark)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == 0) return;
        int value = dark && !SystemParameters.HighContrast ? 1 : 0;
        // A failed HRESULT is expected on Windows builds that don't implement
        // the attribute. Do not replace native chrome or block window creation.
        _ = DwmSetWindowAttribute(hwnd, ImmersiveDarkMode, ref value, sizeof(int));
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint hwnd, int attribute, ref int value, int size);
}
