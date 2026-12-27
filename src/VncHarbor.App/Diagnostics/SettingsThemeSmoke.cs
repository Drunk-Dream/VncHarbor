using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using VncHarbor.Core;

namespace VncHarbor.App;

// Actual settings controls and native frame, plus independent 150% WPF layout.
internal static class SettingsThemeSmoke
{
    internal static void Run(MainWindow main, ShellViewModel model, SmokeScreenshots screenshots)
    {
        var original = model.Preferences.Current;
        var state = model.Preferences;
        int verifiedFrames = 0, unavailableFrames = 0;
        var caption = new Dictionary<string, double>();
        void Sync() => main.Dispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
        void VerifyNative(Window window, bool dark)
        {
            var hwnd = new WindowInteropHelper(window).Handle;
            Require(hwnd != 0, "Native window handle unavailable.");
            long style = GetWindowLongPtr(hwnd, -16).ToInt64();
            Require((style & 0x00c00000L) == 0x00c00000L && window.WindowStyle != WindowStyle.None,
                "Standard native caption was removed.");
            int status = DwmGetWindowAttribute(hwnd, 20, out int value, sizeof(int));
            if (status != 0)
            {
                unavailableFrames++;
                Console.WriteLine($"Native theme smoke: {window.Title} DWM attribute read unavailable (0x{status:X8}); native chrome retained.");
                return;
            }
            Require((value != 0) == (dark && !SystemParameters.HighContrast),
                $"{window.Title}: native immersive-dark flag {value} does not match effective theme {dark}.");
            verifiedFrames++;
        }
        void SetTheme(SettingsWindow dialog, string theme)
        {
            dialog.GeneralTab.IsSelected = true;
            dialog.ThemeBox.SelectedItem = dialog.ThemeBox.Items.Cast<ComboBoxItem>().Single(i => Equals(i.Tag, theme));
            Sync();
            Require(state.Current.Theme == theme && dialog.ThemeFeedback.Visibility == Visibility.Collapsed,
                "Theme did not apply immediately through the General selector.");
        }
        // Open through the same Settings class used by the gear command.
        var dialog = new SettingsWindow(state, null) { Owner = main };
        try
        {
            dialog.Show();
            Sync();
            int sequence = 33;
            foreach (var theme in new[] { ApplicationPreferences.Light, ApplicationPreferences.Dark })
            {
                SetTheme(dialog, theme);
                bool dark = theme == ApplicationPreferences.Dark;
                VerifyNative(main, dark);
                VerifyNative(dialog, dark);

                // Both pages at normal and minimum size. Changes to page
                // selection continue to use the real TabControl.
                dialog.Width = 640;
                dialog.Height = 540;
                foreach (var tab in new[] { dialog.GeneralTab, dialog.ViewerTab })
                {
                    tab.IsSelected = true; dialog.UpdateLayout(); Sync();
                    CheckTabs(dialog);
                    if (tab == dialog.GeneralTab) CheckGeneral(dialog);
                    else CheckViewer(dialog);
                }

                dialog.Width = dialog.MinWidth;
                dialog.Height = dialog.MinHeight;
                foreach (var tab in new[] { dialog.GeneralTab, dialog.ViewerTab })
                {
                    tab.IsSelected = true; dialog.UpdateLayout(); Sync();
                    CheckTabs(dialog);
                    // Request the real header's keyboard focus. In an interactive
                    // runner, the border must use the accent focus token.
                    if (tab.Focus())
                    {
                        Sync();
                        if (tab.IsKeyboardFocusWithin)
                        {
                            var focusFrame = (Border)tab.Template.FindName("TabFrame", tab);
                            Require(Equals(focusFrame.BorderBrush, dialog.FindResource("Accent")),
                                "Focused tab lost its visible focus border.");
                        }
                    }
                    if (tab == dialog.GeneralTab) CheckGeneral(dialog);
                    string page = tab == dialog.GeneralTab ? "general" : "viewer";
                    string themeName = theme.ToLowerInvariant();
                    screenshots.Capture(dialog.Root, $"{sequence}-settings-{page}-{themeName}-narrow.png",
                        SmokeScreenshots.Kind.Settings);
                    dialog.Activate(); Sync();
                    using var pixels = NativeWindowPixels.TryCapture(dialog, out string reason);
                    if (pixels is null)
                        Console.WriteLine("Native title pixels unavailable: " + reason);
                    else
                    {
                        Console.WriteLine($"Native title pixels: {page}/{themeName}, caption median luminance {pixels.CaptionLuminance:F1}.");
                        caption[theme + "/" + page] = pixels.CaptionLuminance;
                        screenshots.CaptureNative(pixels.Bitmap, $"{sequence}-settings-{page}-{themeName}-native.png",
                            SmokeScreenshots.Kind.Settings);
                    }
                    sequence++;
                }
                // New dialogs must inherit the already effective native theme;
                // titles and caption controls remain standard Windows chrome.
                var editor = new ConnectionDialog(model) { Owner = main };
                try
                {
                    editor.Show(); Sync(); VerifyNative(editor, dark);
                    if (dark)
                    {
                        editor.Activate(); Sync();
                        using var editorPixels = NativeWindowPixels.TryCapture(editor, out string editorReason);
                        if (editorPixels != null)
                            screenshots.CaptureNative(editorPixels.Bitmap, "45-editor-dark-native.png", SmokeScreenshots.Kind.Editor);
                        else Console.WriteLine("Native editor pixels unavailable: " + editorReason);
                    }
                }
                finally { editor.Close(); }
                var group = new GroupDialog(model) { Owner = main };
                try { group.Show(); Sync(); VerifyNative(group, dark); }
                finally { group.Close(); }
                dialog.Activate(); Sync();

                foreach (var page in new[] { false, true })
                    CheckDetached(state, page, themeName: theme.ToLowerInvariant(), screenshots);
            }

            SetTheme(dialog, ApplicationPreferences.System);
            bool systemDark = ThemePalette.SystemPrefersDark();
            Require(Equals(Application.Current.Resources["ThemeName"], systemDark ? ApplicationPreferences.Dark : ApplicationPreferences.Light),
                "System appearance did not resolve to the current Windows setting.");
            VerifyNative(main, systemDark);
            VerifyNative(dialog, systemDark);
            foreach (string page in new[] { "general", "viewer" })
            {
                if (caption.TryGetValue("Light/" + page, out double light) &&
                    caption.TryGetValue("Dark/" + page, out double dark) && !SystemParameters.HighContrast)
                    Require(dark + 45 < light, $"{page}: native title pixels do not distinguish light and dark ({light:F1}/{dark:F1}).");
            }
            Console.WriteLine($"Settings/theme smoke: tab geometry and 150% detached WPF layout passed; DWM frame reads verified {verifiedFrames}, unavailable {unavailableFrames}; real native pixel captures {caption.Count}.");
        }
        finally
        {
            dialog.Close();
            state.Save(original);
        }
    }

    private static void CheckTabs(SettingsWindow dialog)
    {
        Rect Bounds(FrameworkElement element) => element.TransformToAncestor(dialog.Root)
            .TransformBounds(new Rect(new Point(), element.RenderSize));
        var frames = new List<Rect>();
        foreach (var item in new[] { dialog.GeneralTab, dialog.ViewerTab })
        {
            item.ApplyTemplate();
            var frame = item.Template.FindName("TabFrame", item) as Border;
            var header = item.Template.FindName("TabHeader", item) as FrameworkElement;
            double slot = LayoutInformation.GetLayoutSlot(item).Width;
            Require(frame != null && header != null && item.Focusable &&
                slot + 0.75 >= item.DesiredSize.Width,
                $"{item.Header}: header layout slot {slot:F1} < desired {item.DesiredSize.Width:F1} or missing focus/template.");
            var outer = Bounds(frame!);
            var inner = Bounds(header!);
            Require(outer.Width > 40 && outer.Height > 24 && inner.Left >= outer.Left + 5 &&
                inner.Right <= outer.Right - 5 && outer.Right <= dialog.Root.ActualWidth + .75,
                $"{item.Header}: clipped header content or background.");
            frames.Add(outer);
            if (item.IsSelected)
                Require(Equals(frame!.Background, dialog.FindResource("Selection")),
                    $"{item.Header}: selected background did not apply.");
        }
        Require(frames[1].Left - frames[0].Right >= 3,
            $"Page selectors overlap or lost their gap: {frames[1].Left - frames[0].Right:F1} DIP.");
        Require(dialog.GeneralTab.IsSelected ^ dialog.ViewerTab.IsSelected, "Exactly one page must be selected.");
    }

    private static void CheckDetached(ApplicationPreferenceState state, bool viewer, string themeName,
        SmokeScreenshots screenshots)
    {
        var window = new SettingsWindow(state, null);
        var root = window.Root;
        foreach (object key in window.Resources.Keys)
            root.Resources[key] = window.Resources[key];
        window.Content = null;
        root.SetValue(TextElement.FontFamilyProperty, window.FontFamily);
        root.SetValue(TextElement.FontSizeProperty, window.FontSize);
        root.SetResourceReference(TextElement.ForegroundProperty, "PrimaryText");
        root.UseLayoutRounding = true;
        VisualTreeHelper.SetRootDpi(root, new DpiScale(1.5, 1.5));
        (viewer ? window.ViewerTab : window.GeneralTab).IsSelected = true;
        root.Measure(new Size(504, 311));
        root.Arrange(new Rect(0, 0, 504, 311));
        root.UpdateLayout();
        Require(Math.Abs(VisualTreeHelper.GetDpi(root).DpiScaleX - 1.5) < .001, "Detached 150% DPI not applied.");
        CheckTabs(window);
        if (!viewer) CheckGeneral(window);
        else CheckViewer(window);
        string page = viewer ? "viewer" : "general";
        int sequence = (themeName == "light" ? 37 : 39) + (viewer ? 1 : 0);
        screenshots.Capture(root, $"{sequence}-settings-{page}-{themeName}-150.png", SmokeScreenshots.Kind.Settings);
        window.Close();
    }

    private static void CheckGeneral(SettingsWindow dialog)
    {
        Rect Bounds(FrameworkElement element) => element.TransformToAncestor(dialog.Root)
            .TransformBounds(new Rect(new Point(), element.RenderSize));
        foreach (var (row, label, control) in new[]
        {
            (dialog.ThemeRow, (FrameworkElement)dialog.ThemeLabel, (FrameworkElement)dialog.ThemeBox),
            (dialog.CloseRow, (FrameworkElement)dialog.CloseLabel, (FrameworkElement)dialog.MinimizeBox)
        })
        {
            var region = Bounds(row);
            var title = Bounds(label);
            var action = Bounds(control);
            Require(control.Focusable && action.Width >= 130 && title.Right + 8 <= action.Left &&
                action.Right <= region.Right + .75 &&
                action.Top >= region.Top - .75 && action.Bottom <= region.Bottom + .75 &&
                region.Right <= dialog.Root.ActualWidth + .75,
                "General setting label/control overlap or clipping at current width/DPI.");
        }
    }

    private static void CheckViewer(SettingsWindow dialog)
    {
        Rect Bounds(FrameworkElement element) => element.TransformToAncestor(dialog.Root)
            .TransformBounds(new Rect(new Point(), element.RenderSize));
        var page = dialog.ViewerPage;
        foreach (var (row, description, actions) in new (FrameworkElement, FrameworkElement, FrameworkElement[])[]
        {
            (page.SourceRow, page.SourceDescription, [page.ModeBox]),
            (page.EffectiveRow, page.EffectiveDescription, [page.BrowseButton]),
            (page.InstalledRow, page.InstalledDescription, [page.UseManagedButton, page.RemoveManagedButton]),
            (page.ReleaseRow, page.ReleaseDescription, [page.CheckReleaseButton, page.DownloadButton])
        })
        {
            var region = Bounds(row);
            var left = Bounds(description);
            Require(region.Right <= dialog.Root.ActualWidth + .75 && left.Width >= 100,
                "Viewer row has insufficient readable label width or extends outside settings.");
            double previous = left.Right;
            foreach (var action in actions)
            {
                var bounds = Bounds(action);
                Require(bounds.Width >= 56 && bounds.Height >= 32 && bounds.Left >= previous + 3 &&
                    bounds.Right <= region.Right + .75 && bounds.Top >= region.Top - .75 &&
                    bounds.Bottom <= region.Bottom + .75,
                    "Viewer setting controls overlap or clip at current width/DPI.");
                previous = bounds.Right;
            }
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(nint hwnd, int attribute, out int value, int size);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern nint GetWindowLongPtr(nint hwnd, int index);
}
