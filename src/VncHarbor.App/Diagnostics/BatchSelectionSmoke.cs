using System.IO;
using System.Security;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using VncHarbor.App.Localization;
using VncHarbor.Core;

namespace VncHarbor.App;

/// <summary>Exercises the actual catalogue controls with an isolated persistent synthetic catalogue.</summary>
internal static class BatchSelectionSmoke
{
    public static void Run(MainWindow window, ShellViewModel original, SmokeScreenshots screenshots)
    {
        var folder = Directory.CreateTempSubdirectory("VncHarbor-batch-smoke-");
        var previousWidth = window.Width;
        var previousHeight = window.Height;
        var previousPreference = original.Preferences.Current;
        var previousCopy = window.CopyAddressOverride;
        var previousPicker = window.ExchangeFilePickerOverride;
        var previewStore = new PreviewStore(folder.FullName);
        var model = new ShellViewModel(new JsonConnectionRepository(folder.FullName, new NoCredentials()),previews:previewStore);
        void Sync()
        {
            window.Shell.UpdateLayout();
            window.Dispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
            window.Shell.UpdateLayout();
        }
        void Size(double width, double height)
        {
            window.Width = width;
            window.Height = height;
            Sync();
            window.Adapt(window.Shell.ActualWidth);
            Sync();
        }
        void Press(Button button)
        {
            var provider = new ButtonAutomationPeer(button).GetPattern(PatternInterface.Invoke) as IInvokeProvider;
            Require(button.IsVisible && button.IsEnabled && button.Focusable && provider is not null,
                "Batch command is not accessible: " + button.Name);
            provider!.Invoke();
            Sync();
        }
        void SelectSingle(ConnectionTile tile)
        {
            window.ConnectionList.SelectedItem = tile;
            Sync();
            Require(ReferenceEquals(model.Selected,tile), "Single catalogue target did not follow selection.");
        }
        void AssertBatch(params ConnectionTile[] expected)
        {
            var wanted = expected.Select(t => t.Profile.Id).ToHashSet();
            var visible = model.Items.Where(t => wanted.Contains(t.Profile.Id)).Select(t => t.Profile.Id).ToArray();
            Require(visible.Length == wanted.Count && model.BatchIds.SequenceEqual(visible) &&
                model.BatchCount == wanted.Count && model.HasBatchSelection == (wanted.Count > 0),
                "Batch count or selected IDs diverged from visible ordered catalogue.");
            Require(!string.IsNullOrWhiteSpace(model.BatchCountLabel), "Selected count is not exposed.");
        }
        void Query(string term)
        {
            window.SearchBox.SetCurrentValue(TextBox.TextProperty,term);
            window.SearchBox.GetBindingExpression(TextBox.TextProperty)!.UpdateSource();
            Sync();
        }
        CheckBox Checkbox(ConnectionTile tile)
        {
            window.ConnectionList.ScrollIntoView(tile);
            Sync();
            var row = window.ConnectionList.ItemContainerGenerator.ContainerFromItem(tile) as ListBoxItem
                ?? throw new InvalidOperationException("Batch row was not realized.");
            var box = FindVisuals<CheckBox>(row).SingleOrDefault(b => b.IsVisible)
                ?? throw new InvalidOperationException("Batch checkbox was not visible.");
            Require(box.IsEnabled && !string.IsNullOrWhiteSpace(AutomationProperties.GetName(box)) &&
                box.ActualWidth >= 16 && box.ActualHeight >= 16,
                "Batch checkbox is clipped or lacks a usable accessible name.");
            return box;
        }
        void ToggleCheck(ConnectionTile tile, bool expected)
        {
            var box = Checkbox(tile);
            var provider = new CheckBoxAutomationPeer(box).GetPattern(PatternInterface.Toggle) as IToggleProvider;
            Require(provider is not null, "Batch checkbox has no actual accessibility toggle pattern.");
            provider!.Toggle();
            Sync();
            Require(box.IsChecked == expected && provider.ToggleState == (expected ? ToggleState.On : ToggleState.Off),
                "Accessible checkbox toggle did not reach the batch state.");
        }
        void Modal<T>(Action invoke, Action<T> interact) where T : Window
        {
            Exception? failure = null;
            bool visited = false;
            Console.WriteLine("Batch smoke: opening " + typeof(T).Name + ".");
            var watch=System.Diagnostics.Stopwatch.StartNew();
            var timer=new DispatcherTimer(DispatcherPriority.ContextIdle,window.Dispatcher)
                { Interval=TimeSpan.FromMilliseconds(25) };
            timer.Tick+=(_,_) =>
            {
                var visible=window.OwnedWindows.Cast<Window>().Where(d=>d.IsVisible).ToArray();
                var dialog=visible.OfType<T>().FirstOrDefault();
                if(dialog is null && visible.Length==0 && watch.Elapsed.TotalSeconds<5) return;
                timer.Stop();
                try
                {
                    Require(dialog is not null && visible.Length==1, "Exchange command did not open exactly its expected modal dialog.");
                    visited=true;
                    interact(dialog!);
                }
                catch(Exception ex){failure=ex;}
                finally
                {
                    foreach(var child in visible)
                        if(child.IsVisible) child.Close();
                }
            };
            timer.Start();
            try { invoke(); Sync(); }
            finally { timer.Stop(); }
            if (failure is not null) throw new InvalidOperationException("Exchange modal smoke failed.",failure);
            Require(visited, "Exchange modal window was not visited.");
            Console.WriteLine("Batch smoke: completed " + typeof(T).Name + ".");
        }
        void ChooseMore(ContextMenu menu,string tag)
        {
            var choice = menu.Items.OfType<MenuItem>().Single(i => Equals(i.Tag,tag));
            Require(choice.IsEnabled && choice.IsVisible, "Exchange menu command unavailable.");
            menu.IsOpen = false;
            choice.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent,choice));
            Sync();
        }
        void ConfirmPlainExport(ExchangePasswordDialog dialog)
        {
            Require(dialog.ConfirmButton.IsEnabled && dialog.ConfirmButton.IsVisible,
                "Default password-free export is not actionable.");
            dialog.ConfirmButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,dialog.ConfirmButton));
        }
        ContextMenu OpenMore()
        {
            Require(window.MoreButton.IsVisible && window.MoreButton.Focusable &&
                !string.IsNullOrWhiteSpace(AutomationProperties.GetName(window.MoreButton)), "More menu is not accessible.");
            Press(window.MoreButton);
            var menu = window.MoreButton.ContextMenu ?? throw new InvalidOperationException("More menu is missing.");
            Require(menu.IsOpen && menu.IsVisible && PresentationSource.FromVisual(menu) is HwndSource popup && popup.Handle != 0,
                "More actions did not open a real WPF popup.");
            var choices = menu.Items.OfType<MenuItem>().Where(i => i.Visibility == Visibility.Visible).ToArray();
            Require(choices.Select(i => i.Tag as string).SequenceEqual(new[] { "ImportConnections", "ExportAll", "SelectConnections" }) &&
                choices.All(i => i.IsEnabled && i.Focusable && new MenuItemAutomationPeer(i).GetPattern(PatternInterface.Invoke) is IInvokeProvider),
                "More menu choices are missing, disabled, or not keyboard-accessible.");
            return menu;
        }

        ContextMenu OpenBatchToolbar()
        {
            Press(window.BatchActionsButton);
            var menu = window.BatchMenu;
            Require(menu.IsOpen && menu.IsVisible && PresentationSource.FromVisual(menu) is HwndSource,
                "Batch toolbar did not open the shared actual popup.");
            return menu;
        }
        ContextMenu OpenBatchRow(ConnectionTile tile, bool keyboard)
        {
            window.ConnectionList.ScrollIntoView(tile); Sync();
            var row = window.ConnectionList.ItemContainerGenerator.ContainerFromItem(tile) as ListBoxItem
                ?? throw new InvalidOperationException("Batch menu row missing.");
            if (keyboard) { window.Activate(); row.Focus(); Sync(); }
            else
            {
                window.ConnectionList.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Right)
                    { RoutedEvent = UIElement.PreviewMouseRightButtonDownEvent, Source = row });
                Sync();
            }
            Require(!window.PrepareRowContextMenu(tile, keyboard),"Checked row did not suppress the native single menu.");
            Sync();
            Require(window.BatchMenu.IsOpen && window.BatchMenu.IsVisible &&
                PresentationSource.FromVisual(window.BatchMenu) is HwndSource && !window.ConnectionMenu.IsOpen,
                "Selected row did not open the actual shared batch menu.");
            return window.BatchMenu;
        }
        MenuItem BatchItem(ContextMenu menu,string tag) =>
            menu.Items.OfType<MenuItem>().Single(i => Equals(i.Tag,tag));
        void ChooseBatch(ContextMenu menu,string tag)
        {
            var item = BatchItem(menu,tag);
            Require(item.IsEnabled && item.IsVisible, "Batch command unavailable: " + tag);
            menu.IsOpen=false;
            item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent,item));
            Sync();
        }
        void MoveBatch(ContextMenu menu,Guid? group)
        {
            var move=BatchItem(menu,"BatchMoveItem");
            Require(move.IsEnabled && move.IsVisible, "Batch move command unavailable.");
            move.IsSubmenuOpen=true;Sync();
            var item=move.Items.OfType<MenuItem>().Single(i=>Equals(i.Tag,group));
            Require(item.IsEnabled && item.IsVisible, "Batch group destination unavailable.");
            menu.IsOpen=false;
            item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent,item));Sync();
        }
        void CheckBatchMenu(ContextMenu menu,bool favorite,bool unfavorite,bool deletable=true)
        {
            Require(ReferenceEquals(menu,window.BatchMenu), "Toolbar and row menus do not share one instance.");
            Require(BatchItem(menu,"BatchExportItem").IsEnabled && BatchItem(menu,"BatchMoveItem").IsEnabled &&
                BatchItem(menu,"BatchFavoriteItem").IsVisible==favorite &&
                BatchItem(menu,"BatchUnfavoriteItem").IsVisible==unfavorite &&
                BatchItem(menu,"BatchDeleteItem").IsEnabled==deletable,
                "Batch action availability is inconsistent with selected profiles.");
            Require(menu.Items.Cast<object>().Select(i=>i is MenuItem item ? item.Tag as string : i is Separator ? "|" : null)
                .SequenceEqual(new[]{"BatchExportItem","BatchMoveItem","BatchFavoriteItem","BatchUnfavoriteItem","|","BatchDeleteItem"}),
                "Batch commands or destructive separator are not in intended order.");
            var items=menu.Items.OfType<MenuItem>().Where(i=>i.IsVisible).ToArray();
            Require(items.All(i=>i.ActualHeight>=25 && i.Focusable && !string.IsNullOrWhiteSpace(new MenuItemAutomationPeer(i).GetName())),
                "Batch popup controls are clipped or inaccessible.");
        }

        try
        {
            window.DataContext = model;
            var lab = new ConnectionGroup(Guid.NewGuid(), "Synthetic lab");
            Require(model.SaveGroup(lab) is null, "Isolated group setup failed.");
            foreach (var (name, host) in new[] { ("Aster", "aster"), ("Beacon", "beacon"), ("Cedar", "cedar"),
                ("Delta", "delta"), ("Elm", "elm"), ("Fern", "fern") })
                Require(model.SaveConnection(new ConnectionProfile(Guid.NewGuid(), name, host + ".invalid",
                    GroupId: name is "Aster" or "Beacon" ? lab.Id : null)) is null, "Isolated profile setup failed.");
            Require(model.CanExchange && model.Items.Count >= 5, "Isolated writable exchange catalogue was not established.");
            model.Preferences.Save(model.Preferences.Current with { Language = LanguagePreference.English });
            model.Preferences.SetTheme(ShellViewModel.LightTheme);
            model.SetSort.Execute(ShellViewModel.NameSort);
            model.ChangeView.Execute(ShellViewModel.CardMode);
            Size(1070,680);
            var rows = model.Items.ToArray();
            SelectSingle(rows[0]);
            Require(!window.SelectBatchRow(rows[0], ModifierKeys.None) && !model.IsBatchMode &&
                window.BatchBar.Visibility == Visibility.Collapsed,
                "Ordinary unmodified selection was converted to batch mode.");
            AssertBatch();
            CheckNormalToolbar(window);
            screenshots.Capture(window.Shell,"exchange-normal-en-light.png");

            // Exercise the production Export all path. Only the OS file picker is replaced;
            // the modal, codec, catalogue transaction and actual file write still run.
            string allPath = Path.Combine(folder.FullName,"all-exchange.json");
            // An exchange is not a live catalogue: never write over application-
            // owned files even if the user picks them through the Save dialog.
            string ownedData = Path.Combine(folder.FullName,"data");
            string ownedInstall = Path.Combine(folder.FullName,"installation");
            Directory.CreateDirectory(ownedData);
            Directory.CreateDirectory(ownedInstall);
            string cataloguePath = Path.Combine(ownedData,"connections.json");
            File.WriteAllText(cataloguePath,"synthetic original");
            Require(!MainWindow.IsExchangeDestinationAllowed(cataloguePath, ownedData, ownedInstall) &&
                !MainWindow.IsExchangeDestinationAllowed(Path.Combine(ownedInstall,"VncHarbor.runtimeconfig.json"), ownedData, ownedInstall) &&
                !MainWindow.IsExchangeDestinationAllowed(Path.Combine(folder.FullName,"anything.exe"), ownedData, ownedInstall) &&
                MainWindow.IsExchangeDestinationAllowed(allPath, ownedData, ownedInstall) &&
                MainWindow.IsExchangeDestinationAllowed(Path.Combine(ownedInstall,"backup.json"), ownedData, ownedInstall) &&
                File.ReadAllText(cataloguePath) == "synthetic original", "Export destination guard did not preserve application files.");
            var protectedMenu = OpenMore();
            string actualProtected = Path.Combine(AppContext.BaseDirectory,"synthetic-protected-" + Guid.NewGuid().ToString("N") + ".runtimeconfig.json");
            byte[] existing = "synthetic application JSON"u8.ToArray();
            File.WriteAllBytes(actualProtected,existing);
            try
            {
                window.ExchangeFilePickerOverride = exporting => exporting ? actualProtected : throw new InvalidOperationException("Unexpected import picker.");
                Modal<ExchangePasswordDialog>(() => ChooseMore(protectedMenu,"ExportAll"), ConfirmPlainExport);
                Require(File.ReadAllBytes(actualProtected).SequenceEqual(existing) &&
                    model.Notice == Loc.Get("Main_ExportProtectedLocation"), "Actual export entry overwrote or failed to reject an application-owned file.");
            }
            finally { File.Delete(actualProtected); }
            model.ShowNotice(null);
            window.ExchangeFilePickerOverride = exporting => exporting ? allPath : throw new InvalidOperationException("Unexpected import picker.");
            var allMenu = OpenMore();
            Modal<ExchangePasswordDialog>(() => ChooseMore(allMenu,"ExportAll"), ConfirmPlainExport);
            Require(File.Exists(allPath), "Export all did not create its exchange file.");
            using (var all = ConnectionExchange.Read(File.ReadAllBytes(allPath)))
                Require(!all.IsEncrypted && all.Connections.Select(c => c.Name).ToHashSet(StringComparer.OrdinalIgnoreCase)
                    .SetEquals(rows.Select(t => t.Name)), "Export all omitted profiles or used an encrypted envelope by default.");
            model.ShowNotice(null);

            // Ctrl enters batch using the prior ordinary selection, and toggles the other row.
            Require(window.SelectBatchRow(rows[2], ModifierKeys.Control), "Ctrl click was not handled by batch selection.");
            Sync();
            AssertBatch(rows[0], rows[2]);
            Require(model.IsBatchMode && ReferenceEquals(model.Selected, rows[0]),
                "Batch selection replaced the independent single context target.");
            Require(window.SelectBatchRow(rows[2], ModifierKeys.Control), "Ctrl deselection was not handled.");
            Sync();
            AssertBatch(rows[0]);
            Press(window.BatchExitButton);
            Require(!model.IsBatchMode && window.BatchBar.Visibility == Visibility.Collapsed, "Exit left batch mode visible.");
            AssertBatch();

            SelectSingle(rows[1]);
            Require(window.SelectBatchRow(rows[4], ModifierKeys.Shift), "Shift click was not handled.");
            Sync();
            AssertBatch(rows[1],rows[2],rows[3],rows[4]);
            Press(window.BatchExitButton);

            // Enter explicit check mode from the real More menu and exercise the native checkbox automation pattern.
            var more = OpenMore();
            var select = more.Items.OfType<MenuItem>().Single(i => Equals(i.Tag,"SelectConnections"));
            more.IsOpen = false;
            select.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent,select));
            Sync();
            Require(model.IsBatchMode && window.BatchBar.IsVisible && !window.BatchActionsButton.IsEnabled,
                "Explicit batch mode was not entered or empty selection can export.");
            AssertBatch();
            ToggleCheck(rows[0],true);
            AssertBatch(rows[0]);
            ToggleCheck(rows[2],true);
            AssertBatch(rows[0],rows[2]);
            Require(window.BatchActionsButton.IsEnabled, "Nonempty selection cannot export.");
            ToggleCheck(rows[0],false);
            AssertBatch(rows[2]);
            ToggleCheck(rows[0],true);
            AssertBatch(rows[0],rows[2]);

            // Context command remains bound to just the pointed row, not the batch.
            string? copied = null;
            window.CopyAddressOverride = address => copied = address;
            using (var context = ConnectionMenuSmoke.Open(window,rows[4],rightClick:true))
            {
                context.Invoke("CopyAddressItem");
                Require(ReferenceEquals(model.Selected,rows[4]) && copied == rows[4].Address,
                    "Right-click command acted on a batch row rather than the pointed row.");
                AssertBatch(rows[0],rows[2]);
            }
            window.CopyAddressOverride = previousCopy;
            model.ShowNotice(null);
            Press(window.ListButton);
            AssertBatch(rows[0],rows[2]);
            Require(Checkbox(rows[0]).IsChecked == true && Checkbox(rows[2]).IsChecked == true &&
                Checkbox(rows[4]).IsChecked == false, "List view lost the stable selection after card view switching.");
            CheckNormalToolbar(window);
            CheckBatchBar(window);
            screenshots.Capture(window.Shell,"exchange-batch-en-light-list.png");
            string selectedPath = Path.Combine(folder.FullName,"selected-exchange.json");
            window.ExchangeFilePickerOverride = exporting => exporting ? selectedPath : throw new InvalidOperationException("Unexpected import picker.");
            var exportMenu=OpenBatchToolbar();
            Modal<ExchangePasswordDialog>(() => ChooseBatch(exportMenu,"BatchExportItem"), ConfirmPlainExport);
            Require(File.Exists(selectedPath), "Selected export did not create its exchange file.");
            using (var selected = ConnectionExchange.Read(File.ReadAllBytes(selectedPath)))
                Require(!selected.IsEncrypted && selected.Connections.Select(c => c.Name).ToHashSet(StringComparer.OrdinalIgnoreCase)
                    .SetEquals(new[] { rows[0].Name,rows[2].Name }), "Selected export included a nonselected/context-target profile or omitted a checked profile.");
            model.ShowNotice(null);
            AssertBatch(rows[0],rows[2]);

            // Filtering permanently removes hidden IDs, and Select all only covers visible rows.
            Query(rows[0].Name);
            Require(model.Items.All(t => t.Name.Contains(rows[0].Name,StringComparison.OrdinalIgnoreCase)) &&
                model.Items.Select(t => t.Profile.Id).Contains(rows[0].Profile.Id), "Search did not establish the filtered scope.");
            AssertBatch(rows[0]);
            Press(window.BatchSelectAllButton);
            AssertBatch(model.Items.ToArray());
            Query("");
            Require(!model.BatchIds.Contains(rows[2].Profile.Id), "Clearing a filter resurrected a hidden selection.");
            AssertBatch(rows[0]);
            Press(window.BatchClearButton);
            Require(model.IsBatchMode && !window.BatchActionsButton.IsEnabled, "Clear left the batch or retained an exportable selection.");
            AssertBatch();

            // Use the actual routed keyboard entry while explicit batch mode owns input.
            SelectSingle(rows[3]);
            var focusedRow = window.ConnectionList.ItemContainerGenerator.ContainerFromItem(rows[3]) as ListBoxItem
                ?? throw new InvalidOperationException("Keyboard batch target is not realized.");
            window.Activate();
            focusedRow.Focus();
            Sync();
            var source = PresentationSource.FromVisual(focusedRow)
                ?? throw new InvalidOperationException("Keyboard batch target has no presentation source.");
            var space = new KeyEventArgs(Keyboard.PrimaryDevice,source,Environment.TickCount,Key.Space)
                { RoutedEvent = Keyboard.PreviewKeyDownEvent };
            focusedRow.RaiseEvent(space);
            Sync();
            Require(space.Handled, "Space was not routed to batch selection.");
            AssertBatch(rows[3]);
            Press(window.BatchClearButton);
            AssertBatch();

            model.Navigate.Execute("Synthetic lab");
            Sync();
            Press(window.BatchSelectAllButton);
            Require(model.Items.All(t => t.Profile.GroupId == lab.Id), "Group selection scope not established.");
            AssertBatch(model.Items.ToArray());
            model.Navigate.Execute(ShellViewModel.All);
            Sync();
            AssertBatch(rows[0],rows[1]);
            Press(window.CardsButton);
            AssertBatch(rows[0],rows[1]);
            model.Preferences.Save(model.Preferences.Current with { Language = LanguagePreference.SimplifiedChinese });
            model.Preferences.SetTheme(ShellViewModel.DarkTheme);
            Size(800,570);
            AssertBatch(rows[0],rows[1]);
            CheckNormalToolbar(window);
            CheckBatchBar(window);
            Require(Checkbox(rows[0]).IsChecked == true && Checkbox(rows[1]).IsChecked == true,
                "Language/theme/compact layout changed the batch state.");
            screenshots.Capture(window.Shell,"exchange-batch-zh-dark-compact.png");
            var escape = new KeyEventArgs(Keyboard.PrimaryDevice,PresentationSource.FromVisual(window)!,
                Environment.TickCount,Key.Escape) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
            window.RaiseEvent(escape);
            Sync();
            AssertBatch();
            Require(escape.Handled && !model.IsBatchMode && window.BatchBar.Visibility == Visibility.Collapsed,
                "Escape did not restore the normal toolbar.");
            CheckNormalToolbar(window);
            // Exercise direct conflict-free import, then repeat the same file and cancel
            // its actual conflict-only modal; the existing catalogue must not change.
            var imported = new ConnectionProfile(Guid.NewGuid(),"Synthetic imported","new-fixture.invalid",Port:5999);
            var exchangePath = Path.Combine(folder.FullName,"incoming-exchange.json");
            var incoming = Catalogue.Empty.WithConnection(imported);
            File.WriteAllBytes(exchangePath,ConnectionExchange.Write(incoming,incoming.Connections));
            window.ExchangeFilePickerOverride = exporting => !exporting ? exchangePath : throw new InvalidOperationException("Unexpected export picker.");
            ChooseMore(OpenMore(),"ImportConnections");
            Require(model.Items.Count == rows.Length+1 && model.Items.SingleOrDefault(t => t.Name == imported.Name)?.Profile is
                { Port:5999, RememberPassword:false } added && added.Id != imported.Id,
                "Conflict-free direct import did not persist a fresh profile.");
            var beforeCancel = model.Items.Select(t => t.Profile).ToArray();
            var conflictMenu = OpenMore();
            Modal<ImportConflictsDialog>(() => ChooseMore(conflictMenu,"ImportConnections"), d => d.Close());
            Require(model.Items.Select(t => t.Profile).SequenceEqual(beforeCancel),
                "Cancelled conflict import changed the catalogue.");
            // Batch management operates on a stable visible set and the same
            // actual popup whether invoked from the toolbar or a checked row.
            model.Preferences.Save(model.Preferences.Current with { Language = LanguagePreference.English });
            model.Preferences.SetTheme(ShellViewModel.LightTheme);
            Size(1070,680);
            var aId=rows[0].Profile.Id;var bId=rows[1].Profile.Id;var cId=rows[2].Profile.Id;
            ConnectionTile Tile(Guid id)=>model.Items.Single(t=>t.Profile.Id==id);
            ConnectionProfile Persisted(Guid id)=>new JsonConnectionRepository(folder.FullName).Load().Connections.Single(c=>c.Id==id);
            Require(model.SaveConnection(Tile(aId).Profile with { IsFavorite=true }) is null,"Mixed favorite fixture failed.");
            model.BeginBatch();model.ToggleBatch(aId);model.ToggleBatch(cId);Sync();
            var toolbar=OpenBatchToolbar();
            CheckBatchMenu(toolbar,true,true);
            screenshots.Capture(toolbar,"batch-actions-en-light.png",SmokeScreenshots.Kind.Menu);
            toolbar.IsOpen=false;Sync();
            var checkedMenu=OpenBatchRow(Tile(cId),keyboard:false);
            CheckBatchMenu(checkedMenu,true,true);
            ChooseBatch(checkedMenu,"BatchFavoriteItem");
            Require(Persisted(aId).IsFavorite && Persisted(cId).IsFavorite && !Persisted(bId).IsFavorite &&
                model.BatchIds.ToHashSet().SetEquals(new[]{aId,cId}),"Favorite batch altered wrong profiles or selection.");
            var contextFavorite=OpenBatchRow(Tile(aId),keyboard:true);
            CheckBatchMenu(contextFavorite,false,true);
            ChooseBatch(contextFavorite,"BatchUnfavoriteItem");
            Require(!Persisted(aId).IsFavorite && !Persisted(cId).IsFavorite && model.BatchCount==2,
                "Unfavorite did not apply to the entire stable batch.");

            // An unselected row still obtains the single menu; its action must not affect the checked set.
            var unselected=Tile(bId);
            window.ConnectionList.SelectedItem=unselected;Sync();
            Require(window.PrepareRowContextMenu(unselected,keyboard:false),"Unselected row did not retain single context menu.");
            using(var single=ConnectionMenuSmoke.Open(window,unselected))
            {
                single.Check(preview:false);
                Require(!window.BatchMenu.IsOpen && model.BatchIds.ToHashSet().SetEquals(new[]{aId,cId}),
                    "Unselected row changed batch context.");
            }

            var secondGroup=new ConnectionGroup(Guid.NewGuid(),"Synthetic destination");
            Require(model.SaveGroup(secondGroup) is null,"Destination group fixture failed.");Sync();
            MoveBatch(OpenBatchToolbar(),secondGroup.Id);
            Require(Persisted(aId).GroupId==secondGroup.Id && Persisted(cId).GroupId==secondGroup.Id &&
                Persisted(bId).GroupId==lab.Id && model.BatchCount==2,"Batch move changed unrelated groups.");
            model.Navigate.Execute(secondGroup.Name);Sync();
            MoveBatch(OpenBatchRow(Tile(aId),keyboard:false),null);
            Require(Persisted(aId).GroupId is null && Persisted(cId).GroupId is null &&
                model.BatchCount==0 && model.Items.Count==0,"Moving outside current filter retained hidden checked IDs.");
            model.Navigate.Execute(ShellViewModel.All);Sync();
            model.ToggleBatch(aId);model.ToggleBatch(cId);Sync();

            // Open a popup, change the checked IDs, then attempt its delayed command:
            // no stale command may apply to the replacement visible set.
            var staleMenu=OpenBatchToolbar();
            var delayed=BatchItem(staleMenu,"BatchFavoriteItem");
            model.ToggleBatch(cId);model.ToggleBatch(bId);Sync();
            staleMenu.IsOpen=false;
            delayed.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent,delayed));Sync();
            Require(!Persisted(aId).IsFavorite && !Persisted(bId).IsFavorite && !Persisted(cId).IsFavorite,
                "Delayed batch command changed a replacement selection.");
            model.ClearBatch();model.ToggleBatch(aId);model.ToggleBatch(cId);Sync();

            // A stale on-disk catalogue makes the existing transaction fail without changing any row.
            string actualPath=Path.Combine(folder.FullName,"connections.json");
            byte[] beforeFailure=File.ReadAllBytes(actualPath);
            var pixels=new byte[32*32*4];Array.Fill(pixels,(byte)0xA0);
            var bitmap=BitmapSource.Create(32,32,96,96,PixelFormats.Bgra32,null,pixels,32*4);
            var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var previewPng=new MemoryStream();encoder.Save(previewPng);
            var snapshot=new PreviewSnapshot(Png:previewPng.ToArray(),CapturedAt:DateTimeOffset.UtcNow);
            var previewA=Tile(aId).Profile;var previewC=Tile(cId).Profile;
            Require(previewStore.Save(previewA,snapshot)==PreviewStatus.Saved && previewStore.Save(previewC,snapshot)==PreviewStatus.Saved,
                "Batch preview fixture failed.");Sync();
            File.AppendAllText(actualPath," ");
            byte[] obstructed=File.ReadAllBytes(actualPath);
            var failedConfirm=window.ConfirmOverride;
            try
            {
                ChooseBatch(OpenBatchToolbar(),"BatchFavoriteItem");
                Require(!Tile(aId).IsFavorite && !Tile(cId).IsFavorite && model.BatchCount==2 &&
                    !Persisted(aId).IsFavorite && !Persisted(cId).IsFavorite,
                    "Failed batch persistence changed a partial subset or cleared selection.");
                window.ConfirmOverride=_=>true;
                ChooseBatch(OpenBatchToolbar(),"BatchDeleteItem");
                Require(File.ReadAllBytes(actualPath).SequenceEqual(obstructed) && model.BatchCount==2 &&
                    model.Items.Any(t=>t.Profile.Id==aId) && model.Items.Any(t=>t.Profile.Id==cId) &&
                    previewStore.Load(previewA) is { } preservedA && preservedA.Png.SequenceEqual(snapshot.Png) &&
                    previewStore.Load(previewC) is { } preservedC && preservedC.Png.SequenceEqual(snapshot.Png),
                    "Failed batch deletion removed catalogue entries or existing previews.");
            }
            finally{window.ConfirmOverride=failedConfirm;File.WriteAllBytes(actualPath,beforeFailure);}
            model.ShowNotice(null);

            model.Preferences.Save(model.Preferences.Current with { Language = LanguagePreference.SimplifiedChinese });
            model.Preferences.SetTheme(ShellViewModel.DarkTheme);
            Size(800,570);
            var zh=OpenBatchRow(Tile(cId),keyboard:true);
            CheckBatchMenu(zh,true,false);
            screenshots.Capture(zh,"batch-actions-zh-dark.png",SmokeScreenshots.Kind.Menu);
            zh.IsOpen=false;Sync();
            var previousConfirm=window.ConfirmOverride;
            int confirms=0;bool confirm=false,changeSelection=false;
            window.ConfirmOverride=_=>{confirms++;if(changeSelection){model.ToggleBatch(cId);model.ToggleBatch(bId);}return confirm;};
            try
            {
                ChooseBatch(OpenBatchToolbar(),"BatchDeleteItem");
                Require(confirms==1 && model.BatchCount==2 && Persisted(aId).Id==aId && Persisted(cId).Id==cId,
                    "Canceled batch deletion mutated catalogue or selection.");
                confirm=true;changeSelection=true;
                ChooseBatch(OpenBatchToolbar(),"BatchDeleteItem");
                Require(confirms==2 && Persisted(aId).Id==aId && Persisted(cId).Id==cId && Persisted(bId).Id==bId &&
                    previewStore.Load(previewA) is not null && previewStore.Load(previewC) is not null,
                    "Batch deletion did not recheck exact selection after confirmation.");
                changeSelection=false;model.ClearBatch();model.ToggleBatch(aId);model.ToggleBatch(cId);Sync();
                ChooseBatch(OpenBatchRow(Tile(aId),keyboard:true),"BatchDeleteItem");
                var deleteClock=System.Diagnostics.Stopwatch.StartNew();
                while((model.Items.Any(t=>t.Profile.Id==aId||t.Profile.Id==cId) || previewStore.Load(previewA) is not null || previewStore.Load(previewC) is not null) && deleteClock.Elapsed.TotalSeconds<5)
                { Thread.Sleep(20);Sync(); }
                var remaining=new JsonConnectionRepository(folder.FullName).Load().Connections;
                Require(confirms==3 && remaining.All(c=>c.Id!=aId && c.Id!=cId) &&
                    remaining.Any(c=>c.Id==bId) && model.BatchCount==0 &&
                    model.Items.All(t=>t.Profile.Id!=aId && t.Profile.Id!=cId) &&
                    previewStore.Load(previewA) is null && previewStore.Load(previewC) is null,
                    "Confirmed batch Delete did not remove exactly the checked set.");
            }
            finally{window.ConfirmOverride=previousConfirm;}
            if(model.IsBatchMode)model.ExitBatch();
            Console.WriteLine("Batch management smoke: shared toolbar/selected-row popup, independent unselected row, mixed favorite/unfavorite, group and ungrouped move, filtered selection, stale target, failed persistence and all-or-none delete passed.");
            Console.WriteLine("Batch selection smoke: actual More popup, Ctrl/Shift gesture routing, accessible checkboxes, independent context target, view/filter/group scope, select/clear/exit, English/light and Chinese/dark compact layout, actual export all/selected and direct import/conflict cancellation passed.");
        }
        finally
        {
            window.BatchMenu.IsOpen = false;
            if (window.MoreButton.ContextMenu is { } more) more.IsOpen = false;
            if (window.ConnectionList.ContextMenu is { } context) context.IsOpen = false;
            window.CopyAddressOverride = previousCopy;
            window.ExchangeFilePickerOverride = previousPicker;
            model.ExitBatch();
            window.DataContext = original;
            // The isolated preferences change only the global presentation, not the caller's snapshot.
            Require(original.Preferences.Current == previousPreference,"Isolated batch test changed original preferences.");
            original.Preferences.ApplyTheme();
            // The caller deliberately selected an English UI following system-language tests.
            Loc.Apply(LanguagePreference.English);
            Size(previousWidth,previousHeight);
            folder.Delete(recursive:true);
        }
    }

    private static void CheckNormalToolbar(MainWindow window)
    {
        var root = window.Shell;
        var header = Bounds(window.Header,root);
        var controls = new FrameworkElement[] { window.SearchFrame,window.SortButton,window.CardsButton,
            window.ListButton,window.AppearanceButton,window.MoreButton };
        bool selecting = window.BatchBar.IsVisible;
        Require(window.NewButton.Visibility == (selecting ? Visibility.Collapsed : Visibility.Visible),
            "New must be hidden only during batch selection, leaving Batch actions as the sole primary command.");
        CheckContained(selecting ? controls : controls.Append(window.NewButton).ToArray(),root,header,"normal toolbar");
    }

    private static void CheckBatchBar(MainWindow window)
    {
        var root = window.Shell;
        var bounds = Bounds(window.BatchBar,root);
        var controls = new FrameworkElement[] { window.BatchSelectAllButton,window.BatchActionsButton,
            window.BatchClearButton,window.BatchExitButton };
        CheckContained(controls,root,bounds,"batch bar");
        Require(window.BatchBar.IsVisible && window.BatchBar.ActualHeight < 100,
            "Batch control consumes excessive catalogue space.");
        Require(controls.OfType<Button>().All(b => b.Focusable &&
            !string.IsNullOrWhiteSpace(new ButtonAutomationPeer(b).GetName())), "Batch action is not named/focusable.");
    }

    private static void CheckContained(FrameworkElement[] controls, FrameworkElement root, Rect bounds, string label)
    {
        for (int i=0;i<controls.Length;i++)
        {
            var c=controls[i];
            var r=Bounds(c,root);
            Require(c.IsVisible && r.Width>=22 && r.Height>=20 && r.Left>=bounds.Left-1 && r.Right<=bounds.Right+1 &&
                r.Top>=bounds.Top-1 && r.Bottom<=bounds.Bottom+1, "Clipped " + label + " control: " + c.Name);
            for (int j=0;j<i;j++)
            {
                var overlap=Rect.Intersect(r,Bounds(controls[j],root));
                Require(overlap.IsEmpty || overlap.Width<1 || overlap.Height<1, "Overlapping " + label + " commands.");
            }
        }
    }

    private static Rect Bounds(FrameworkElement element, FrameworkElement relative) =>
        new(element.TranslatePoint(new Point(),relative),element.RenderSize);

    private static IEnumerable<T> FindVisuals<T>(DependencyObject root) where T : DependencyObject
    {
        if (root is T t) yield return t;
        for (var n=0;n<VisualTreeHelper.GetChildrenCount(root);n++)
            foreach (var child in FindVisuals<T>(VisualTreeHelper.GetChild(root,n))) yield return child;
    }
    private static void Require(bool condition,string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
    private sealed class NoCredentials : ICredentialStore
    {
        public SecureString? ReadPassword(ConnectionProfile profile) => throw new InvalidOperationException("Batch selection accessed vault.");
        public void SavePassword(ConnectionProfile profile, SecureString replacement) => throw new InvalidOperationException("Batch selection wrote vault.");
        public void DeletePassword(Guid id, Guid revision) => throw new InvalidOperationException("Batch selection deleted credential.");
    }
}
