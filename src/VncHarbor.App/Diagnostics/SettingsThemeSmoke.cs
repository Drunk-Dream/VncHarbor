using System.Runtime.InteropServices;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows.Navigation;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using VncHarbor.Core;
using VncHarbor.App.Localization;

namespace VncHarbor.App;

// Actual settings controls and native frame, plus independent 150% WPF layout.
internal static class SettingsThemeSmoke
{
    internal static void Run(MainWindow main, ShellViewModel model, SmokeScreenshots screenshots)
    {
        var original = model.Preferences.Current;
        var state = model.Preferences;
        state.Save(original with { Language = LanguagePreference.English });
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
        var aboutData = Directory.CreateTempSubdirectory("VncHarbor-about-");
        var dialog = new SettingsWindow(state, null, aboutData.FullName) { Owner = main };
        try
        {
            dialog.Show();
            Sync();
            int sequence = 33;
            bool aboutActionsChecked = false;
            foreach (var theme in new[] { ApplicationPreferences.Light, ApplicationPreferences.Dark })
            {
                SetTheme(dialog, theme);
                bool dark = theme == ApplicationPreferences.Dark;
                VerifyNative(main, dark);
                VerifyNative(dialog, dark);

                // All pages at normal and minimum size. Changes to page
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
                dialog.AboutTab.IsSelected = true; dialog.UpdateLayout(); Sync();
                CheckTabs(dialog);
                CheckAbout(dialog);
                if (!aboutActionsChecked)
                {
                    VerifyAboutActions(dialog.AboutPage, aboutData.FullName);
                    aboutActionsChecked = true;
                }
                screenshots.Capture(dialog.Root, $"about-{theme.ToLowerInvariant()}.png", SmokeScreenshots.Kind.Settings);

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
                dialog.AboutTab.IsSelected = true; dialog.UpdateLayout(); Sync();
                CheckTabs(dialog);
                CheckAbout(dialog);
                screenshots.Capture(dialog.Root, $"about-{theme.ToLowerInvariant()}-narrow.png", SmokeScreenshots.Kind.Settings);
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

                foreach (var page in new[] { "general", "viewer", "about" })
                    CheckDetached(state, page, themeName: theme.ToLowerInvariant(), screenshots, aboutData.FullName);
            }

            // Exercise the actual language selector without reopening settings.
            var priorLanguage = state.Current.Language;
            void SetLanguage(LanguagePreference language)
            {
                dialog.GeneralTab.IsSelected = true;
                dialog.LanguageBox.SelectedItem = dialog.LanguageBox.Items.Cast<ComboBoxItem>().Single(i => Equals(i.Tag, language));
                Sync();
                Require(state.Current.Language == language && dialog.LanguageFeedback.Visibility == Visibility.Collapsed,
                    "Language selector did not apply the selected persisted preference.");
            }

            foreach (var theme in new[] { ApplicationPreferences.Light, ApplicationPreferences.Dark })
            {
                SetTheme(dialog, theme);
                SetLanguage(LanguagePreference.SimplifiedChinese);
                Require(dialog.Title == "设置" && Equals(dialog.GeneralTab.Header, "常规") &&
                    dialog.LanguageLabel.Text == "语言" &&
                    AutomationProperties.GetName(dialog.LanguageBox) == "语言",
                    "Open General page or accessible labels did not change to Chinese.");
                dialog.Width = dialog.MinWidth;
                dialog.Height = dialog.MinHeight;
                foreach (var tab in new[] { dialog.GeneralTab, dialog.ViewerTab, dialog.AboutTab })
                {
                    tab.IsSelected = true; dialog.UpdateLayout(); Sync();
                    CheckTabs(dialog);
                    var page = tab == dialog.GeneralTab ? "general" : tab == dialog.ViewerTab ? "viewer" : "about";
                    if (tab == dialog.GeneralTab) CheckGeneral(dialog);
                    else if (tab == dialog.ViewerTab)
                    {
                        CheckViewer(dialog);
                        Require(dialog.ViewerPage.EffectiveStatus.Text == "Viewer 设置不可用",
                            "Existing Viewer status did not refresh after switching language.");
                    }
                    else CheckAbout(dialog);
                    screenshots.Capture(dialog.Root, $"settings-{page}-{theme.ToLowerInvariant()}-zh-narrow.png", SmokeScreenshots.Kind.Settings);
                    CheckDetached(state, page, theme.ToLowerInvariant(), screenshots, aboutData.FullName, "-zh");
                }
                var localizedEditor = new ConnectionDialog(model) { Owner = main };
                try
                {
                    localizedEditor.Show(); Sync();
                    Require(localizedEditor.Language.GetEquivalentCulture().Name == "zh-CN" && localizedEditor.Title == Loc.Get("Main_NewConnection") &&
                        localizedEditor.NameBox.Focusable && localizedEditor.PortBox.Text == "5900",
                        $"Chinese editor: UI language {localizedEditor.Language.IetfLanguageTag}, name focusable {localizedEditor.NameBox.Focusable}, port {localizedEditor.PortBox.Text}, title {localizedEditor.Title}.");
                    localizedEditor.Advanced.IsExpanded = true; localizedEditor.UpdateLayout(); Sync();
                    ShellSmoke.CheckEditorLayout(localizedEditor);
                    screenshots.Capture(localizedEditor.Root, $"editor-{theme.ToLowerInvariant()}-zh.png", SmokeScreenshots.Kind.Editor);
                    localizedEditor.NameBox.Text = "Example 用户连接";
                    SetLanguage(LanguagePreference.English);
                    Require(localizedEditor.Language.GetEquivalentCulture().Name == "en-US" &&
                        localizedEditor.NameBox.Text == "Example 用户连接" && localizedEditor.PortBox.Text == "5900",
                        "Live editor localization erased user input.");
                }
                finally { localizedEditor.Close(); }
                SetLanguage(LanguagePreference.English);
                Require(dialog.Title == "Settings" && dialog.LanguageLabel.Text == "Language", "Could not restore English in open settings.");
            }

            SetLanguage(priorLanguage);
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
            aboutData.Delete(true);
            state.Save(original);
            Loc.Apply(LanguagePreference.English);
        }
    }

    private static void CheckTabs(SettingsWindow dialog)
    {
        Rect Bounds(FrameworkElement element) => element.TransformToAncestor(dialog.Root)
            .TransformBounds(new Rect(new Point(), element.RenderSize));
        var frames = new List<Rect>();
        var tabs = new[] { dialog.GeneralTab, dialog.ViewerTab, dialog.AboutTab };
        foreach (var item in tabs)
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
        for (int index = 1; index < frames.Count; index++)
            Require(frames[index].Left - frames[index - 1].Right >= 3,
                $"Page selectors overlap or lost their gap: {frames[index].Left - frames[index - 1].Right:F1} DIP.");
        Require(tabs.Count(tab => tab.IsSelected) == 1, "Exactly one page must be selected.");
    }

    private static void CheckDetached(ApplicationPreferenceState state, string page, string themeName,
        SmokeScreenshots screenshots, string dataDirectory, string suffix = "")
    {
        var window = new SettingsWindow(state, null, dataDirectory);
        var root = window.Root;
        foreach (object key in window.Resources.Keys)
            root.Resources[key] = window.Resources[key];
        window.Content = null;
        root.Language = window.Language;
        root.SetValue(TextElement.FontFamilyProperty, window.FontFamily);
        root.SetValue(TextElement.FontSizeProperty, window.FontSize);
        root.SetResourceReference(TextElement.ForegroundProperty, "PrimaryText");
        root.UseLayoutRounding = true;
        VisualTreeHelper.SetRootDpi(root, new DpiScale(1.5, 1.5));
        (page == "about" ? window.AboutTab : page == "viewer" ? window.ViewerTab : window.GeneralTab).IsSelected = true;
        root.Measure(new Size(504, 311));
        root.Arrange(new Rect(0, 0, 504, 311));
        root.UpdateLayout();
        Require(Math.Abs(VisualTreeHelper.GetDpi(root).DpiScaleX - 1.5) < .001, "Detached 150% DPI not applied.");
        CheckTabs(window);
        if (page == "general") CheckGeneral(window);
        else if (page == "viewer") CheckViewer(window);
        else CheckAbout(window);
        int sequence = (themeName == "light" ? 37 : 39) + (page == "viewer" ? 1 : 0);
        screenshots.Capture(root, page == "about" ? $"about-{themeName}-150{suffix}.png" :
            $"{sequence}-settings-{page}-{themeName}-150{suffix}.png", SmokeScreenshots.Kind.Settings);
        window.Close();
    }

    private static void CheckGeneral(SettingsWindow dialog)
    {
        Rect Bounds(FrameworkElement element) => element.TransformToAncestor(dialog.Root)
            .TransformBounds(new Rect(new Point(), element.RenderSize));
        foreach (var (row, label, control) in new[]
        {
            (dialog.ThemeRow, (FrameworkElement)dialog.ThemeLabel, (FrameworkElement)dialog.ThemeBox),
            (dialog.LanguageRow, (FrameworkElement)dialog.LanguageLabel, (FrameworkElement)dialog.LanguageBox),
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
                     $"Viewer {action.Name}: bounds {bounds}, prior edge {previous:F1}, row {region}; control overlaps or clips at current width/DPI.");
                previous = bounds.Right;
            }
        }
    }

    private static void CheckAbout(SettingsWindow dialog)
    {
        Rect Bounds(FrameworkElement element) => element.TransformToAncestor(dialog.Root)
            .TransformBounds(new Rect(new Point(), element.RenderSize));
        var about = dialog.AboutPage;
        Require(about.ProductIcon.Source != null && about.ProductIcon.ActualWidth == 48 &&
            about.ProductName.Text.Length > 0 && about.ProductVersion.Text == Loc.Format("Settings_Version", AboutSettingsPage.VersionFromBuild),
            "About missing real application icon, name or version.");
        var product = Bounds(about.ProductRow);
        Require(Bounds(about.ProductIcon).Right + 4 <= Bounds(about.ProductName).Left &&
            Bounds(about.ProductName).Right <= product.Right + .75 && Bounds(about.ProductVersion).Right <= product.Right + .75,
            "About product header overlaps or clips.");
        foreach (var (row, description, actions) in new (FrameworkElement, FrameworkElement, FrameworkElement[])[]
        {
            (about.ProjectRow, about.ProjectLabel, [about.ProjectLinks]),
            (about.LicenseRow, about.LicenseDescription, [about.LicenseButton, about.NoticesButton]),
            (about.LogsRow, about.LogsDescription, [about.LogsButton])
        })
        {
            var region = Bounds(row);
            var left = Bounds(description);
            Require(region.Right <= dialog.Root.ActualWidth + .75 && left.Width >= 90,
                "About row extends outside settings or lacks readable label width.");
            double previous = left.Right;
            foreach (var action in actions)
            {
                var bounds = Bounds(action);
                Require(bounds.Width >= 56 && bounds.Height >= 14 && bounds.Left >= previous + 3 &&
                    bounds.Right <= region.Right + .75 && bounds.Top >= region.Top - .75 &&
                    bounds.Bottom <= region.Bottom + .75,
                    "About link/action overlaps or clips at current width/DPI.");
                previous = bounds.Right;
            }
        }
        Require(about.HomepageLink.Focusable && about.ReleasesLink.Focusable && about.IssuesLink.Focusable &&
            about.LicenseButton.Focusable && about.NoticesButton.Focusable && about.LogsButton.Focusable,
            "About actions are not keyboard-accessible.");
    }

    private static void VerifyAboutActions(AboutSettingsPage about, string dataDirectory)
    {
        var product = typeof(App).Assembly.GetCustomAttribute<AssemblyProductAttribute>()?.Product;
        var version = typeof(App).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0];
        Require(product == about.ProductName.Text && about.ProductVersion.Text == "Version " + version &&
            !string.IsNullOrWhiteSpace(version), "About name/version do not match build metadata.");
        var exe = FileVersionInfo.GetVersionInfo(Environment.ProcessPath!);
        Require(exe.ProductName == product &&
            exe.FileVersion == typeof(App).Assembly.GetCustomAttribute<AssemblyFileVersionAttribute>()?.Version,
            "About metadata differs from the packaged executable.");

        List<ProcessStartInfo> launched = [];
        about.Launch = launched.Add;
        foreach (var (link, uri) in new[]
        {
            (about.HomepageLink, "https://github.com/Drunk-Dream/VncHarbor"),
            (about.ReleasesLink, "https://github.com/Drunk-Dream/VncHarbor/releases"),
            (about.IssuesLink, "https://github.com/Drunk-Dream/VncHarbor/issues")
        })
        {
            Require(link.NavigateUri.AbsoluteUri == uri, "About link differs from the official project destination.");
            link.RaiseEvent(new RequestNavigateEventArgs(link.NavigateUri, "") { RoutedEvent = Hyperlink.RequestNavigateEvent });
            Require(launched[^1].FileName == uri && launched[^1].UseShellExecute,
                "About link did not hand off the official URI to the shell.");
        }

        void Press(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, button));
        Press(about.LicenseButton);
        Require(launched.Count == 4 && Path.GetFileName(launched[^1].FileName).Equals("notepad.exe", StringComparison.OrdinalIgnoreCase) &&
            launched[^1].ArgumentList.SequenceEqual([Path.Combine(AppContext.BaseDirectory, "LICENSE")]),
            "License action did not open the bundled GPL license file.");
        Press(about.NoticesButton);
        Require(launched.Count == 5 && launched[^1].FileName == Path.Combine(AppContext.BaseDirectory, "notices"),
            "Notices action did not open bundled third-party notices.");
        string logs = Path.Combine(dataDirectory, "logs");
        Require(!Directory.Exists(logs) && about.LogsButton.IsEnabled, "About log-directory fixture is not isolated.");
        Press(about.LogsButton);
        Require(Directory.Exists(logs) && launched.Count == 6 && launched[^1].FileName == logs &&
            about.LogsFeedback.Visibility == Visibility.Collapsed, "Log directory action did not create and open the portable log folder.");
        Directory.Delete(logs);
        File.WriteAllText(logs, "fixture");
        Press(about.LogsButton);
        Require(launched.Count == 6 && File.ReadAllText(logs) == "fixture" &&
            about.LogsFeedback.Visibility == Visibility.Visible && about.LogsFeedback.Text.Contains("Check folder permissions"),
            "Blocked log directory did not retain the existing file and show contextual feedback.");
        File.Delete(logs);
        Press(about.LogsButton);
        Require(Directory.Exists(logs) && launched.Count == 7 && about.LogsFeedback.Visibility == Visibility.Collapsed,
            "Successful log-directory retry did not clear feedback.");
        Console.WriteLine("About smoke: build metadata, official links, bundled licenses and isolated portable log-directory action/retry passed.");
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
