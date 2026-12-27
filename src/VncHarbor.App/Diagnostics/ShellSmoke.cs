using System.IO;
using System.Globalization;
using System.Security;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using VncHarbor.Core;
using VncHarbor.App.Localization;

namespace VncHarbor.App;

/// <summary>Opt-in Windows UI smoke coverage. All catalogue data and pictures are synthetic.</summary>
internal static class ShellSmoke
{
    public static void Run(MainWindow window, ShellViewModel model, SmokeScreenshots screenshots)
    {
        Require(window.IsVisible && window.ActualWidth > 0 && window.ActualHeight > 0, "Window not rendered");
        Require(Path.IsPathFullyQualified(AppPaths.DataDirectory), "Invalid data directory");
        var fixtures = PreviewFixtures.Create();
        var root = window.Shell;

        double requestedWidth = 1070, requestedHeight = 680;
        void Sync()
        {
            root.UpdateLayout();
            window.Dispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
            root.UpdateLayout();
        }
        void Size(double width,double height)
        {
            requestedWidth = width; requestedHeight = height;
            window.Width = width; window.Height = height; Sync();
            window.Adapt(root.ActualWidth); Sync();
            CheckHeader(window, root, root.ActualWidth < 920, expectWrap:false);
            Console.WriteLine($"Window: requested {width}x{height} DIP; client {root.ActualWidth:F0}x{root.ActualHeight:F0}.");
        }
        void Capture(string name)
        {
            if (Math.Abs(window.ActualWidth-requestedWidth) > 8 || Math.Abs(window.ActualHeight-requestedHeight) > 8)
            {
                Console.WriteLine("Desktop caps window size; rendering the requested layout on an independent WPF root.");
                SaveDetached(model,screenshots,name,requestedWidth-16,requestedHeight-39,VisualTreeHelper.GetDpi(root));
            }
            else screenshots.Capture(root,name);
        }
        void ClickChoice(Button button,string tag)
        {
            var option = button.ContextMenu!.Items.OfType<MenuItem>().Single(i => Equals(i.Tag,tag));
            option.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent,option)); Sync();
        }
        void Query(string term)
        {
            window.SearchBox.SetCurrentValue(TextBox.TextProperty,term);
            window.SearchBox.GetBindingExpression(TextBox.TextProperty)!.UpdateSource();
            Sync();
        }
        void CheckRealized(string view)
        {
            var box = window.ConnectionList;
            Require(box.Items.Count == model.Items.Count && box.Items.Count > 0 && box.IsVisible, $"No visible {view} records");
            var realized = model.Items.Select(tile => new
            {
                Tile = tile,
                Container = box.ItemContainerGenerator.ContainerFromItem(tile) as ListBoxItem
            }).Any(pair => pair.Container is { ActualWidth: > 0, ActualHeight: > 0, IsVisible: true } item &&
                AutomationProperties.GetName(item).Contains(pair.Tile.Name));
            Require(realized, $"No accessible {view} item was realized");
        }

        // Operate through binding targets where possible so a broken XAML binding is visible.
        model.SetPreview(fixtures); Sync();
        Size(1070,680);
        Require(window.SearchBox.Focusable && window.CardsButton.Focusable && window.ListButton.Focusable &&
                !string.IsNullOrWhiteSpace(AutomationProperties.GetName(window.AppearanceButton)), "Missing keyboard/accessibility targets");
        model.Navigate.Execute(ShellViewModel.Favorites); Sync();
        Require(model.Items.Count == fixtures.Count(c => c.IsFavorite), "Favorites filter");
        model.Navigate.Execute("Studio"); Sync();
        Require(model.Items.All(c => c.Group == "Studio") && model.Items.Count > 0,"Group filter");
        Query("tidepool.lab");
        Require(model.Items.Count == 1 && model.Items.Single().Name == "Tidepool","Global host search");
        Query("");
        model.Navigate.Execute(ShellViewModel.All);
        ClickChoice(window.SortButton,ShellViewModel.NameSort);
        Require(model.Items.Select(t => t.Profile).SequenceEqual(fixtures.OrderBy(c => c.Name,StringComparer.OrdinalIgnoreCase).Select(t => t.Profile)), "Name sort");
        ClickChoice(window.SortButton,ShellViewModel.RecentSort);
        Require(model.Items.Select(t => t.Profile.Id).SequenceEqual(fixtures.OrderByDescending(c => c.Profile.LastConnected).Select(c => c.Profile.Id)),"Most recent sort");
        model.Preferences.SetTheme(ShellViewModel.LightTheme); Sync();
        CheckRealized("cards");
        var viewer = FindVisual<ScrollViewer>(window.ConnectionList);
        Require(viewer is not null && viewer.ScrollableHeight > 0, "Card catalogue must scroll");
        Require(viewer!.ComputedVerticalScrollBarVisibility == Visibility.Visible, "Scrollable cards lack a visible scrollbar");
        var scroll = new ScrollViewerAutomationPeer(viewer).GetPattern(PatternInterface.Scroll) as IScrollProvider;
        Require(scroll is { VerticallyScrollable: true }, "Card catalogue lacks accessible vertical scrolling");
        scroll!.Scroll(ScrollAmount.NoAmount, ScrollAmount.LargeIncrement); Sync();
        Require(viewer.VerticalOffset > 0 && scroll.VerticalScrollPercent > 0, "Accessible card catalogue page scrolling");
        var lastCard = model.Items.Last();
        window.ConnectionList.ScrollIntoView(lastCard); Sync();
        var lastContainer = window.ConnectionList.ItemContainerGenerator.ContainerFromItem(lastCard) as ListBoxItem;
        Require(lastContainer is { IsVisible: true, ActualHeight: > 0, ActualWidth: > 0 },
            "Last card must be realizable by scrolling");
        var visible = Rect.Intersect(new Rect(viewer.RenderSize),
            new Rect(lastContainer!.TranslatePoint(new Point(), viewer), lastContainer.RenderSize));
        Require(visible.Height >= Math.Min(lastContainer.ActualHeight, viewer.ViewportHeight) - 2 &&
            visible.Width > 80, "Last card must be reachable within the scroll viewport");
        scroll.SetScrollPercent(ScrollPatternIdentifiers.NoScroll, 0); Sync();
        Require(viewer.VerticalOffset < 1, "Accessible scroll did not return to the top");
        Capture("01-light-cards.png");

        model.Preferences.SetTheme(ShellViewModel.DarkTheme); Sync();
        Require(Equals(Application.Current.Resources["ThemeName"],ShellViewModel.DarkTheme), "Dark theme");
        Capture("02-dark-cards.png");
        model.Preferences.SetTheme(ShellViewModel.LightTheme); Sync();
        var chosen = model.Items.Single(t => t.Name == "Tidepool");
        window.ConnectionList.SelectedItem = chosen;
        Sync();
        Require(model.Selected?.Profile.Id == chosen.Profile.Id, "Selecting a card did not reach the model");
        var selection = model.Selected;
        window.ListButton.Command.Execute(window.ListButton.CommandParameter); Sync();
        Require(model.IsListView && selection is not null && model.Selected?.Profile.Id == selection.Profile.Id &&
            (window.ConnectionList.SelectedItem as ConnectionTile)?.Profile.Id == selection.Profile.Id, "List selection lost");
        CheckRealized("list");
        window.ConnectionList.ScrollIntoView(model.Selected!); Sync();
        var selectedRow = window.ConnectionList.ItemContainerGenerator.ContainerFromItem(model.Selected!) as ListBoxItem;
        Require(selectedRow is { Focusable: true, IsVisible: true } &&
            AutomationProperties.GetName(selectedRow).Contains(chosen.Name), "Selected row is not a keyboard-accessible catalogue target");
        window.Activate();
        bool focused = selectedRow!.Focus(); Sync();
        Require(!focused || selectedRow.IsKeyboardFocusWithin, "Selected row lost keyboard focus");
        Capture("03-list.png");
        window.CardsButton.Command.Execute(window.CardsButton.CommandParameter);
        window.ConnectionList.SelectedItem = null;
        Size(800,570);
        // Search and restore while the compact layout is active.
        Query("tidepool.lab");
        Require(model.Items.Count == 1 && model.Items[0].Name == "Tidepool", "Compact search");
        Query("");
        const string longGroup = "Extended infrastructure group for display validation";
        model.SetPreview(fixtures.Select((row,index) => index == 0 ? new ConnectionTile(row.Profile with { GroupId = Guid.NewGuid() }, longGroup, row.Art, row.IsOpen) : row));
        model.Navigate.Execute(longGroup); Sync();
        Require(window.SectionTitle.Text == longGroup && window.SectionTitle.ActualWidth < 220,
            "Long section title must be constrained");
        CheckHeader(window,root,compact:true,expectWrap:false);
        model.SetPreview(fixtures);
        model.Navigate.Execute(ShellViewModel.All); Sync();
        CheckRealized("compact cards"); Capture("04-compact.png");
        window.ListButton.Command.Execute(window.ListButton.CommandParameter); Sync();
        CheckRealized("compact list"); Capture("09-compact-list.png");
        window.CardsButton.Command.Execute(window.CardsButton.CommandParameter);
        Size(1440,900);
        CheckRealized("wide cards"); Capture("05-wide.png");

        model.Preferences.SetTheme(ShellViewModel.DarkTheme); Sync();
        window.ListButton.Command.Execute(window.ListButton.CommandParameter); Sync();
        CheckRealized("wide list"); Capture("10-wide-dark-list.png");
        window.CardsButton.Command.Execute(window.CardsButton.CommandParameter);
        model.Preferences.SetTheme(ShellViewModel.LightTheme); Sync();
        Size(1070,680);
        model.SetPreview([]); Sync();
        Require(model.IsEmpty && !window.ConnectionList.IsVisible,"Empty state");
        Capture("06-empty.png");
        model.SetPreview(fixtures); Sync();
        SaveDetached(model,screenshots,"07-high-dpi.png",1054,641,new DpiScale(1.5,1.5));
        Console.WriteLine("Offscreen WPF layout verified at 150%; physical monitor switching not exercised.");
        // Exercise the defensive two-row arrangement below the supported minimum width.
        SaveDetached(model,null,null,660,531,new DpiScale(1,1), expectWrap:true);
        window.Adapt(root.ActualWidth); Sync();
        Query("no-such-desktop");
        Require(model.IsEmpty && model.EmptyTitle == "No matching connections" && !window.ConnectionList.IsVisible,"Search empty state");
        Capture("08-no-results.png");
        Query("");
        // Language changes must not affect catalogue data or command identities.
        var beforeLanguage = model.Items.Select(t => t.Profile).ToArray();
        var originalNumericCulture = CultureInfo.CurrentCulture;
        var usedTile = model.Items.First(t => t.Profile.LastConnected.HasValue);
        model.Preferences.Save(model.Preferences.Current with { Language = LanguagePreference.SimplifiedChinese }); Sync();
        Require(model.Items.Select(t => t.Profile).SequenceEqual(beforeLanguage) &&
            window.SectionTitle.Text == Loc.Get("Main_All") &&
            window.Language.GetEquivalentCulture().Name == "zh-CN" && CultureInfo.CurrentCulture.Equals(originalNumericCulture) &&
            usedTile.LastUsed == usedTile.Profile.LastConnected!.Value.ToLocalTime().ToString("d", CultureInfo.GetCultureInfo("zh-CN")),
            "Language changed catalogue/numeric identity or failed to update heading and display dates.");
        foreach (var theme in new[] { ShellViewModel.LightTheme, ShellViewModel.DarkTheme })
        {
            model.Preferences.SetTheme(theme); Sync();
            Size(1070,680); CheckRealized("Chinese cards");
            Capture($"zh-shell-{theme.ToLowerInvariant()}-cards.png");
            Size(800,570); CheckRealized("Chinese compact cards");
            Capture($"zh-shell-{theme.ToLowerInvariant()}-compact.png");
            window.ListButton.Command.Execute(window.ListButton.CommandParameter); Sync();
            CheckRealized("Chinese list");
            window.CardsButton.Command.Execute(window.CardsButton.CommandParameter); Sync();
        }
        SaveDetached(model,screenshots,"zh-shell-150.png",1054,641,new DpiScale(1.5,1.5));
        Query("tidepool.lab");
        Require(model.Items.Count == 1 && model.Items.Single().Name == "Tidepool", "Chinese UI changed host search behavior.");
        Query("");
        model.Preferences.Save(model.Preferences.Current with { Language = LanguagePreference.English }); Sync();
        Require(model.Items.Select(t => t.Profile).SequenceEqual(beforeLanguage), "Switching back changed stored catalogue data.");
        model.Preferences.Save(model.Preferences.Current with { Language = LanguagePreference.System }); Sync();
        Loc.Apply(LanguagePreference.English); Sync();
        BatchSelectionSmoke.Run(window, model, screenshots);
        KeyboardShortcutSmoke.Run(window, model, screenshots);
        ExchangeDialogSmoke.Run(window, screenshots);
        CheckEditors(window, model, screenshots);
        CredentialSmoke.Run();
        model.Preferences.SetTheme(ShellViewModel.SystemTheme); Sync();
        Require(Equals(Application.Current.Resources["ThemeName"],ThemePalette.SystemPrefersDark() ? ShellViewModel.DarkTheme : ShellViewModel.LightTheme),"System theme");
        Console.WriteLine("VncHarbor WPF shell smoke check passed.");
    }

    private static void CheckEditors(MainWindow window, ShellViewModel shell, SmokeScreenshots screenshots)
    {
        var folder = Directory.CreateTempSubdirectory("VncHarbor-smoke-");
        var services = new Probe();
        ShellViewModel Restart()
        {
            var model = new ShellViewModel(new JsonConnectionRepository(folder.FullName, services), previews: services);
            window.DataContext = model;
            window.UpdateLayout();
            return model;
        }

        static void Press(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, button));
        Action Choose(string tag)
        {
            var target = (window.ConnectionList.SelectedItem as ConnectionTile)
                ?? throw new InvalidOperationException("No selected context-menu target.");
            // Open before scheduling Modal's inspection callback.
            var menu = ConnectionMenuSmoke.Open(window, target);
            return () => { using (menu) menu.Invoke(tag); };
        }
        void Modal<T>(Action open, Action<T> inspect) where T : Window =>
            SmokeModal.Run(window, open, inspect, window.UpdateLayout, "Editor smoke");
        static bool Blank(PasswordBox box)
        {
            using var value = box.SecurePassword;
            return value.Length == 0;
        }
        void Shot(ConnectionDialog dialog, string file)
        {
            Require(Blank(dialog.SecretBox), "Refusing to capture a populated password field");
            dialog.UpdateLayout();
            window.Dispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
            dialog.UpdateLayout();
            CheckEditorLayout(dialog);
            screenshots.Capture(dialog.Root,file,SmokeScreenshots.Kind.Editor);
        }

        try
        {
            var model = Restart();
            Modal<GroupDialog>(() => Press(window.NewGroupButton), d =>
            {
                d.GroupName.Text = "Lab draft";
                Press(d.SaveButton);
            });
            Require(model.GroupNav.Single().Count == 0, "Empty group lost");
            window.Dispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
            Button? GroupTarget()
            {
                var nav = model.GroupNav.Single(n => n.Name == "Lab draft");
                var container = window.GroupItems.ItemContainerGenerator.ContainerFromItem(nav);
                return container is null ? null : FindVisual<Button>(container);
            }
            var groupButton = GroupTarget();
            Require(groupButton is { Focusable: true } && AutomationProperties.GetName(groupButton) == "Lab draft", "Group keyboard target");
            window.Activate();
            bool focused = groupButton!.Focus();
            var invoke = new ButtonAutomationPeer(groupButton).GetPattern(PatternInterface.Invoke) as IInvokeProvider;
            Require(invoke is not null, "Group has no accessible Invoke pattern");
            invoke!.Invoke();
            window.Dispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
            groupButton = GroupTarget();
            Require(model.ActiveSection == "Lab draft" && groupButton is { Focusable: true } &&
                    AutomationProperties.GetName(groupButton) == "Lab draft" &&
                    (!focused || groupButton.IsKeyboardFocusWithin), "Group navigation lost keyboard target");
            Modal<GroupDialog>(() =>
            {
                var key = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(groupButton!)!,
                    Environment.TickCount, Key.F2) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
                groupButton!.RaiseEvent(key);
            }, d =>
            {
                Require(d.GroupName.Text == "Lab draft", "Rename targeted wrong group");
                d.GroupName.Text = "Lab";
                Press(d.SaveButton);
            });
            Require(model.ActiveSection == "Lab" && model.GroupNav.Single().Name == "Lab",
                "Keyboard rename and navigation");
            Modal<ConnectionDialog>(() => Press(window.NewButton), d =>
            {
                Require(!d.Advanced.IsExpanded && d.PortBox.Text == "5900" && d.GroupBox.Text == "Lab" &&
                    !d.SecretBox.IsEnabled && d.Remember.IsChecked == false && d.Remember.IsEnabled && d.PasswordHint.Text.Contains("TigerVNC"),
                    "New profile defaults or credential controls");
                Shot(d, "11-new-light.png");
                Require(d.SaveButton.IsVisible && d.CancelButton.IsVisible &&
                    d.NameBox.IsVisible && d.FormScroll.VerticalOffset < 1,
                    "New editor did not open with the form and actions reachable");
                Press(d.SaveButton);
                Require(d.IsVisible && d.Feedback.Text.Contains("connection name") && model.Items.Count == 0 &&
                    FocusManager.GetFocusedElement(d) == d.NameBox, "Invalid name must keep editor and locate name field");
                d.NameBox.Text = "Orchid";
                d.HostBox.Text = "2001:db8::42";
                d.PortBox.Text = "65536";
                Press(d.SaveButton);
                Require(d.IsVisible && d.Feedback.Text.Length > 0 && model.Items.Count == 0 &&
                    FocusManager.GetFocusedElement(d) == d.PortBox, "Invalid port must locate port field");
                d.HostBox.Text = "bad host";
                d.PortBox.Text = "6101";
                Press(d.SaveButton);
                Require(d.IsVisible && d.Feedback.Text.Contains("valid host") && FocusManager.GetFocusedElement(d) == d.HostBox,
                    "Invalid host must locate host field");
                d.HostBox.Text = "2001:db8::42";
                d.PortBox.Text = "6101";
                d.Quality.SelectedItem = "6";
                Require(d.Remember.Focusable && d.Remember.IsTabStop && d.SecretBox.Focusable &&
                    d.SecretBox.IsTabStop && d.SaveButton.IsDefault && d.CancelButton.IsCancel,
                    "Credential keyboard targets");
                d.Remember.Focus();
                var toggle = new CheckBoxAutomationPeer(d.Remember).GetPattern(PatternInterface.Toggle) as IToggleProvider;
                Require(toggle is not null, "Save password toggle unavailable");
                toggle!.Toggle();
                Require(d.SecretBox.IsEnabled && Blank(d.SecretBox), "Password opt-in");
                Press(d.SaveButton);
                Require(d.IsVisible && d.Feedback.Text.Contains("password") && services.Writes == 0, "Blank password saved");
                d.SecretBox.Password = Guid.NewGuid().ToString("N");
                services.FailWrite = true;
                Press(d.SaveButton);
                Require(d.IsVisible && d.Feedback.Text.Contains("Credential Manager") && model.Items.Count == 0,
                    "Credential write failure lost the editor");
                services.FailWrite = false;
                Press(d.SaveButton);
                Require(Blank(d.SecretBox), "Editor retained a replacement after closing");
            });
            var first = model.Items.Single().Profile;
            Require(first.RememberPassword && first.CredentialId.HasValue && services.Writes == 2, "Saved password reference");
            services.CredentialCalls.Clear(); // compensation for the rejected write
            Require(first.Address == "[2001:db8::42]:6101" && first.Quality == 6, "Created profile");
            shell.Preferences.SetTheme(ShellViewModel.DarkTheme);
            window.ConnectionList.SelectedItem = model.Items.Single(t => t.Profile.Id == first.Id);
            Modal<ConnectionDialog>(Choose("EditItem"), d =>
            {
                Require(!d.Advanced.IsExpanded && Equals(d.Quality.SelectedItem, "6"), "Saved settings missing");
                Require(d.Remember.IsChecked == true && Blank(d.SecretBox) && d.PasswordHint.Text.Contains("Leave blank"),
                    "Saved password must be explained without being loaded");
                var collapsedHeight = d.ActualHeight;
                d.Advanced.IsExpanded = true;
                Shot(d, "12-edit-dark.png");
                Require(d.ActualHeight > collapsedHeight + 30 && d.Quality.IsVisible && d.SaveButton.IsVisible,
                    "Expanded editor should grow and retain action visibility");
                d.SecretBox.Password = Guid.NewGuid().ToString("N");
                d.Remember.IsChecked = false;
                Require(Blank(d.SecretBox) && !d.SecretBox.IsEnabled && d.PasswordHint.Text.Contains("remove"),
                    "Unchecking must discard only the draft");
                d.NameBox.Text = "Cancelled";
                d.DialogResult = false;
            });
            Require(model.Items.Single().Profile == first && services.CredentialCalls.Count == 0 && services.Writes == 2,
                "Cancelled edit changed state");
            Modal<ConnectionDialog>(Choose("EditItem"), d => Press(d.SaveButton));
            Require(model.Items.Single().Profile == first && services.CredentialCalls.Count == 0 && services.Writes == 2,
                "Blank edit replaced a password");
            Modal<ConnectionDialog>(() => Press(window.NewButton), d =>
            {
                Shot(d, "13-new-dark.png");
                d.SizeToContent = SizeToContent.Manual;
                d.Width = d.MinWidth;
                d.Height = d.MinHeight;
                d.Advanced.IsExpanded = true;
                window.Dispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
                d.UpdateLayout();
                CheckEditorLayout(d);
                Require(d.FormScroll.ScrollableHeight > 0, "Small editor must allow scrolling");
                d.FormScroll.ScrollToEnd();
                d.UpdateLayout();
                window.Dispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
                Require(d.ViewOnly.TranslatePoint(new Point(0,d.ViewOnly.ActualHeight),d.FormScroll).Y
                    <= d.FormScroll.ActualHeight+1 && d.SaveButton.IsVisible && d.CancelButton.IsVisible,
                    "Small editor must keep advanced fields and actions reachable");
            });
            Modal<ConnectionDialog>(Choose("DuplicateItem"), d =>
            {
                Require(d.Remember.IsChecked == false && !d.SecretBox.IsEnabled && Blank(d.SecretBox), "Copy retained credentials");
                d.NameBox.Text = "Orchid";
                Press(d.SaveButton);
                Require(d.IsVisible && d.Feedback.Text.Contains("already in use") && FocusManager.GetFocusedElement(d) == d.NameBox,
                    "Duplicate name must locate name field");
                d.NameBox.Text = "Iris";
                Press(d.SaveButton);
            });
            model = Restart();
            Require(model.Items.Count == 2 && model.Items.Single(t => t.Name == "Orchid").Profile == first,
                "Copy or cancel did not survive reload");
            window.ConnectionList.SelectedItem = model.Items.Single(t => t.Name == "Iris");
            var second = model.Selected!.Profile;
            Require(!second.RememberPassword && second.CredentialId is null, "Copy saved a password");
            Require(second.Name == "Iris" && second.Id != first.Id && second.Host == first.Host, "Independent copy");
            string? copied = null;
            window.CopyAddressOverride = value => copied = value;
            try
            {
                using var copy = ConnectionMenuSmoke.Open(window, model.Selected!);
                copy.Invoke("CopyAddressItem");
                Require(copied == second.Address && model.Notice.Contains(Loc.Get("Main_Copied")),
                    "Copy address did not use the selected synthetic endpoint.");
            }
            finally { window.CopyAddressOverride = null; }
            model.DismissNotice.Execute(null);
            using (var favorite = ConnectionMenuSmoke.Open(window, model.Selected!))
            {
                favorite.Check(preview: false);
                favorite.Invoke("FavoriteItem");
            }
            Require(model.Selected?.Profile.Id == second.Id && model.Selected.IsFavorite, "Favorite switched same-address selection");
            using (var unfavorite = ConnectionMenuSmoke.Open(window, model.Selected!))
            {
                unfavorite.Check(preview: false);
                unfavorite.Invoke("FavoriteItem");
            }
            Require(model.Selected?.Profile.Id == second.Id && !model.Selected.IsFavorite, "Unfavorite switched same-address selection or failed to persist");
            // Keep the existing favorite persistence and later edit assertions meaningful.
            using (var favoriteAgain = ConnectionMenuSmoke.Open(window, model.Selected!))
                favoriteAgain.Invoke("FavoriteItem");
            shell.Preferences.SetTheme(ShellViewModel.LightTheme);
            Modal<ConnectionDialog>(Choose("EditItem"), d =>
            {
                d.Advanced.IsExpanded = true;
                Shot(d, "14-edit-light.png");
                d.GroupBox.SelectedItem = Catalogue.Ungrouped;
                d.HostBox.Text = "iris.example";
                d.Remember.IsChecked = true;
                d.SecretBox.Password = Guid.NewGuid().ToString("N");
                Press(d.SaveButton);
            });
            model = Restart();
            var edited = model.Items.Single(t => t.Profile.Id == second.Id).Profile;
            Require(edited.GroupId is null && edited.Host == "iris.example" && edited.IsFavorite, "Edit/move not saved");
            window.ConnectionList.SelectedItem = model.Items.Single(t => t.Profile.Id == second.Id);
            model.RemoveGroup(first.GroupId!.Value);
            Require(model.Groups.Count == 0 && model.Items.Count == 2 && model.Items.All(t => t.Profile.GroupId is null),
                "Group removal must preserve profiles");
            // Failed vault deletion rolls the catalogue back without touching its preview. Retry after reload.
            services.FailCredential = true;
            Require(model.RemoveAsync(edited).IsCompletedSuccessfully &&
                services.CredentialCalls.SequenceEqual(new[]{second.Id}) &&
                services.PreviewCalls.Count == 0 && model.Notice.Contains("Connection kept") &&
                model.Items.Any(t => t.Profile.Id == second.Id), "Cleanup isolation or preservation");
            model = Restart();
            var preserved = model.Items.Single(t => t.Profile.Id == second.Id).Profile;
            Require(model.Items.Count == 2, "Failed cleanup must survive reload");
            services.FailCredential = false;
            Require(model.RemoveAsync(preserved).IsCompletedSuccessfully &&
                services.CredentialCalls.SequenceEqual(new[]{second.Id, second.Id}) &&
                services.PreviewCalls.SequenceEqual(new[]{second.Id}), "Cleanup retry used wrong ID or call count");
            model = Restart();
            Require(model.Items.Single().Profile.Id == first.Id && model.Groups.Count == 0, "Deletion did not survive reload");
            var cleanupProbe=new ConnectionProfile(Guid.NewGuid(),"Cleanup probe","cleanup.invalid");
            Require(model.SaveConnection(cleanupProbe) is null,"Postcommit cleanup fixture failed.");
            services.FailPreview=true;
            try
            {
                Require(model.RemoveAsync(cleanupProbe).IsCompletedSuccessfully &&
                    model.Items.Single().Profile.Id==first.Id &&
                    new JsonConnectionRepository(folder.FullName,services).Load().Connections.Single().Id==first.Id &&
                    services.PreviewCalls.SequenceEqual(new[]{second.Id,cleanupProbe.Id}) &&
                    model.Notice==Loc.Get("Main_DeletedPreviewCleanupFailed"),
                    "Preview cleanup failure silently changed or resurrected catalogue data.");
            }
            finally { services.FailPreview=false; }
            model = Restart();
            window.ConnectionList.SelectedItem = model.Items.Single(t => t.Profile.Id == first.Id);
            Modal<ConnectionDialog>(Choose("EditItem"), d =>
            {
                Shot(d, "15-saved-light.png");
                d.SecretBox.Password = Guid.NewGuid().ToString("N");
                d.HostBox.Text = "changed.example";
                Require(Blank(d.SecretBox) && d.PasswordHint.Text.Contains("changed"), "Address change accepted typed password");
                Press(d.SaveButton);
                Require(d.IsVisible && d.Feedback.Text.Contains("password"), "Address change reused password");
                d.HostBox.Text = first.Host;
                d.PortBox.Text = "5901";
                Press(d.SaveButton);
                Require(d.IsVisible && d.Feedback.Text.Contains("password"), "Port change reused password");
                d.PortBox.Text = "6101";
                d.UserBox.Text = "operator";
                Press(d.SaveButton);
                Require(d.IsVisible && d.Feedback.Text.Contains("password"), "Account change reused password");
                Shot(d, "16-changed-account.png");
                d.SecretBox.Password = Guid.NewGuid().ToString("N");
                Press(d.SaveButton);
            });
            var replaced = model.Items.Single().Profile;
            Require(replaced.Username == "operator" && replaced.CredentialId.HasValue &&
                replaced.CredentialId != first.CredentialId && services.CredentialCalls.Last() == first.Id,
                "Replacement did not retire the old credential");
            shell.Preferences.SetTheme(ShellViewModel.DarkTheme);
            Modal<ConnectionDialog>(Choose("EditItem"), d =>
            {
                d.PortBox.Text = "6102";
                d.Remember.IsChecked = false;
                Require(d.PasswordHint.Text.Contains("remove") && !d.SecretBox.IsEnabled, "Missing clear warning");
                Shot(d, "17-clear-dark.png");
                services.FailCredential = true;
                Press(d.SaveButton);
                Require(d.IsVisible && d.Feedback.Text.Contains("Credential Manager") &&
                    model.Items.Single().Profile == replaced, "Clear failure changed connection");
                services.FailCredential = false;
                Press(d.SaveButton);
            });
            model = Restart();
            Require(model.Items.Single().Profile is { Port: 6102, RememberPassword: false, CredentialId: null } &&
                services.Reads == 0 && services.Writes == 4, "Clear, replacement or secret read policy");
            Console.WriteLine("Isolated editor, persistence, selection and cleanup smoke passed.");
        }
        finally
        {
            window.DataContext = shell;
            folder.Delete(recursive: true);
        }
    }

    internal static void CheckEditorLayout(ConnectionDialog dialog)
    {
        Rect Bounds(FrameworkElement field) => new(field.TranslatePoint(new Point(),dialog.Root),new Size(field.ActualWidth,field.ActualHeight));
        var name = Bounds(dialog.NameBox);
        var address = Bounds(dialog.HostBox);
        var port = Bounds(dialog.PortBox);
        var group = Bounds(dialog.GroupBox);
        var user = Bounds(dialog.UserBox);
        var secret = Bounds(dialog.SecretBox);
        var remember = Bounds(dialog.Remember);
        var save = Bounds(dialog.SaveButton);
        var cancel = Bounds(dialog.CancelButton);
        Require(name.Width > 200 && address.Width > 150 && port.Width >= 90 &&
                group.Width > 100 && user.Width > 100 && Math.Abs(name.Left-secret.Left) < 1 &&
                Math.Abs(name.Right-secret.Right) < 1 &&
                Math.Abs(address.Top-port.Top) < 1 && address.Right < port.Left &&
                Math.Abs(group.Top-user.Top) < 1 && group.Right < user.Left &&
                name.Bottom < address.Top && address.Bottom < group.Top &&
                group.Bottom < secret.Top && secret.Bottom < remember.Top,
            "Clipped or overlapping editor fields");
        Require(dialog.SaveButton.IsVisible && dialog.CancelButton.IsVisible &&
                save.Bottom <= dialog.Root.ActualHeight+1 && cancel.Right < save.Left &&
                dialog.Remember.Focusable && dialog.Remember.IsTabStop && dialog.Remember.IsVisible &&
                new CheckBoxAutomationPeer(dialog.Remember).GetPattern(PatternInterface.Toggle) is IToggleProvider toggle &&
                toggle.ToggleState == (dialog.Remember.IsChecked == true ? ToggleState.On : ToggleState.Off) &&
                Bounds(dialog.PasswordHint).Left > remember.Right && Bounds(dialog.PasswordHint).Right <= name.Right + 1 &&
                (dialog.SecretBox.IsEnabled || Equals(dialog.SecretBox.Background, Application.Current.Resources["SubtleSurface"])),
            "Editor actions, password hint or checkbox styling");
        if (dialog.Advanced.IsExpanded)
        {
            var quality = Bounds(dialog.Quality);
            var compression = Bounds(dialog.Compression);
            var viewOnly = Bounds(dialog.ViewOnly);
            Require(quality.Width > 100 && compression.Width > 100 && viewOnly.Width > 100 &&
                    Math.Abs(quality.Top-compression.Top) < 1 && Math.Abs(quality.Top-viewOnly.Top) < 1 &&
                    quality.Right < compression.Left && compression.Right < viewOnly.Left,
                "Advanced editor fields must remain readable");
        }
    }

    private sealed class Probe : ICredentialStore, IPreviewCleanup
    {
        public bool FailCredential, FailWrite, FailPreview;
        public int Reads, Writes;
        public List<Guid> CredentialCalls { get; } = [];
        public List<Guid> PreviewCalls { get; } = [];
        public SecureString? ReadPassword(ConnectionProfile profile)
        {
            Reads++;
            throw new InvalidOperationException("Editor tried to read a saved password.");
        }
        public void SavePassword(ConnectionProfile profile, SecureString replacement)
        {
            Writes++;
            if (FailWrite) throw new IOException();
        }
        public void DeletePassword(Guid id, Guid revision)
        {
            CredentialCalls.Add(id);
            if (FailCredential) throw new IOException();
        }
        public Task DeletePreviewAsync(Guid id, CancellationToken cancellationToken = default)
        {
            PreviewCalls.Add(id);
            if (FailPreview) throw new IOException();
            return Task.CompletedTask;
        }
    }

    private static void SaveDetached(ShellViewModel model,SmokeScreenshots? screenshots,string? name,double width,double height,DpiScale dpi,bool expectWrap=false)
    {
        // Use a separate root: changing DPI on a live HWND's visual is not supported.
        var shell = new MainWindow { DataContext = model };
        shell.Adapt(width);
        var root = shell.Shell;
        shell.Content = null;
        root.Language = shell.Language;
        root.DataContext = model;
        root.SetValue(TextElement.FontFamilyProperty,shell.FontFamily);
        root.SetValue(TextElement.FontSizeProperty,shell.FontSize);
        root.SetResourceReference(TextElement.ForegroundProperty,"PrimaryText");
        root.UseLayoutRounding = true;
        VisualTreeHelper.SetRootDpi(root,dpi);
        root.Measure(new Size(width,height));
        root.Arrange(new Rect(0,0,width,height));
        root.UpdateLayout();
        Require(Math.Abs(VisualTreeHelper.GetDpi(root).DpiScaleX-dpi.DpiScaleX) < .001 && Math.Abs(root.ActualWidth-width) < 1, "Independent WPF layout");
        CheckHeader(shell,root,width < 920,expectWrap);
        if (name is not null) screenshots!.Capture(root,name);
        shell.Close();
    }

    private static void CheckHeader(MainWindow window, FrameworkElement root, bool compact, bool expectWrap)
    {
        Rect Bounds(FrameworkElement element) => new(element.TranslatePoint(new Point(),root),
            new Size(element.ActualWidth,element.ActualHeight));
        static double CenterY(Rect area) => area.Y+area.Height/2;

        var title=Bounds(window.SectionHeading);
        var search=Bounds(window.SearchFrame);
        var add=Bounds(window.NewButton);
        var settings=Bounds(window.AppearanceButton);
        var header=Bounds(window.Header);
        var secondaries=new FrameworkElement[]{window.SearchFrame,window.SortButton,window.CardsButton,window.ListButton,window.MoreButton,window.AppearanceButton};
        var controls=secondaries.Append(window.SectionHeading).Append(window.NewButton).ToArray();
        for (int i = 0; i < controls.Length; ++i)
        {
            var area=Bounds(controls[i]);
            Require(controls[i].Visibility == Visibility.Visible && area.Width >= 22 &&
                    area.Left >= header.Left-1 && area.Right <= header.Right+1 &&
                    area.Top >= header.Top-1 && area.Bottom <= header.Bottom+1,
                $"Header control clipped: {controls[i].Name}");
            for (int j = 0; j < i; ++j)
            {
                var overlap=Rect.Intersect(area,Bounds(controls[j]));
                Require(overlap.IsEmpty || overlap.Width < 1 || overlap.Height < 1,
                    $"Header overlap: {controls[i].Name} and {controls[j].Name}");
            }
        }

        Require(Math.Abs(settings.Right-header.Right) < 2, "Header command right edge alignment");
        Require(secondaries.All(element => Math.Abs(CenterY(Bounds(element))-CenterY(search)) < 3),
            "Search and secondary controls must share a row");
        Require(window.SearchBox.ActualWidth > 80 && window.NewButton.ActualHeight >= 34 &&
                window.SearchPlaceholder.Text == Loc.Get(compact ? "Main_Search" : "Main_SearchConnections") &&
                Equals(window.SectionTitle.ToolTip,window.SectionTitle.Text) &&
                AutomationProperties.GetName(window.SectionTitle) == window.SectionTitle.Text,
            "Readable or accessible command labels");
        if (expectWrap)
            Require(Math.Abs(CenterY(title)-CenterY(add)) < 3 && Math.Abs(add.Right-header.Right) < 2 &&
                    search.Top >= add.Bottom && Math.Abs(search.Left-header.Left) < 2,
                "Fallback title/action and search rows");
        else
            Require(Math.Abs(CenterY(title)-CenterY(search)) < 3 && Math.Abs(CenterY(add)-CenterY(search)) < 3 &&
                    title.Right <= search.Left+1 && Bounds(window.SortButton).Left-search.Right < 8,
                "Single coherent header row");
        CheckNewButton(window,compact);
    }

    private static void CheckNewButton(MainWindow window, bool compact)
    {
        Require(window.NewButtonLabel.Text == Loc.Get("Main_New") &&
                window.NewButtonLabel.Visibility == (compact ? Visibility.Collapsed : Visibility.Visible) &&
                window.NewButtonIcon.Visibility == Visibility.Visible &&
                AutomationProperties.GetName(window.NewButton) == Loc.Get("Main_NewConnection") &&
                Equals(window.NewButton.ToolTip,Loc.Format("Main_NewConnectionTip", KeyboardShortcuts.NewHint)) && window.NewButton.Focusable &&
                (!compact || Math.Abs(window.NewButton.ActualWidth - window.NewButton.ActualHeight) < 1),
                "Responsive new connection command");
    }

    internal static void Save(FrameworkElement root,string path)
    {
        var dpi = VisualTreeHelper.GetDpi(root);
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(root.ActualWidth*dpi.DpiScaleX),
            (int)Math.Ceiling(root.ActualHeight*dpi.DpiScaleY),dpi.PixelsPerInchX,dpi.PixelsPerInchY,PixelFormats.Pbgra32);
        bitmap.Render(root);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        var absolute = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(absolute)!);
        using var output = new FileStream(absolute, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        encoder.Save(output);
    }
    private static T? FindVisual<T>(DependencyObject root) where T : DependencyObject
    {
        if (root is T item) return item;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            if (FindVisual<T>(VisualTreeHelper.GetChild(root,i)) is { } child) return child;
        return null;
    }
    private static void Require(bool condition,string error)
    {
        if (!condition) throw new InvalidOperationException(error);
    }
}
