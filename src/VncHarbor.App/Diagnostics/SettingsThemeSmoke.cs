using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Threading;
using VncHarbor.Core;

namespace VncHarbor.App;

// Verify the real Settings window and DWM state, independently of image export.
internal static class SettingsThemeSmoke
{
    internal static void Run(MainWindow main, ShellViewModel model, SmokeScreenshots screenshots)
    {
        var original = model.Preferences.Current;
        var failures = new List<string>();
        void Sync() => main.Dispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
        var dialog = new SettingsWindow(model.Preferences, null) { Owner = main, ConfirmDiscard = () => true };
        try
        {
            dialog.Show();
            Sync();
            foreach (var theme in new[] { ApplicationPreferences.Light, ApplicationPreferences.Dark })
            {
                model.Preferences.SetTheme(theme);
                foreach (var tab in new[] { dialog.GeneralTab, dialog.ViewerTab })
                {
                    tab.IsSelected = true;
                    dialog.UpdateLayout();
                    Sync();
                    foreach (var item in new[] { dialog.GeneralTab, dialog.ViewerTab })
                    {
                        double slot = LayoutInformation.GetLayoutSlot(item).Width;
                        double desired = item.DesiredSize.Width;
                        if (slot + 0.75 < desired)
                            failures.Add($"{theme} / {tab.Header}: {item.Header} header layout slot {slot:F1} < desired {desired:F1}.");
                    }
                }
                foreach (var window in new Window[] { main, dialog })
                {
                    var hwnd = new WindowInteropHelper(window).Handle;
                    var status = DwmGetWindowAttribute(hwnd, 20, out int value, sizeof(int));
                    if (status == 0)
                    {
                        if ((value != 0) != (theme == ApplicationPreferences.Dark))
                            failures.Add($"{theme}: {window.Title} DWM immersive-dark flag is {value}.");
                    }
                    else Console.WriteLine($"DWM immersive-dark flag read failed for {window.Title}: 0x{status:X8}.");
                }
            }
        }
        finally
        {
            dialog.Close();
            model.Preferences.Save(original);
        }
        foreach (var failure in failures) Console.WriteLine("Settings/theme regression: " + failure);
        if (failures.Count > 0) throw new InvalidOperationException("Settings/theme regression detected: " + string.Join(" | ", failures));
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(nint hwnd, int attribute, out int value, int size);
}
