using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using VncHarbor.App.Localization;
using VncHarbor.Core;

namespace VncHarbor.App;

/// <summary>Checks the real main-window shortcut router, real dialogs and focus-scoped targets.
/// Physical keyboard injection is attempted only against the isolated foreground smoke window.</summary>
internal static class KeyboardShortcutSmoke
{
    public static void Run(MainWindow window, ShellViewModel original, SmokeScreenshots screenshots)
    {
        var folder = Directory.CreateTempSubdirectory("VncHarbor-keys-smoke-");
        var previousConfirm = window.ConfirmOverride;
        var previousCopy = window.CopyAddressOverride;
        var previousWidth = window.Width;
        var previousHeight = window.Height;
        var priorPreference = original.Preferences.Current;
        var model = new ShellViewModel(new JsonConnectionRepository(folder.FullName,new NoCredentials()));
        int confirms = 0;
        string? lastPrompt = null;
        bool confirm = false;
        window.ConfirmOverride = prompt => { confirms++; lastPrompt=prompt; return confirm; };
        window.CopyAddressOverride = _ => throw new InvalidOperationException("Shortcut test unexpectedly invoked copy.");

        void Sync()
        {
            window.Shell.UpdateLayout();
            window.Dispatcher.Invoke(() => { },DispatcherPriority.ContextIdle);
            window.Shell.UpdateLayout();
        }
        bool WaitFor(Func<bool> ready, double seconds = 3)
        {
            var watch = Stopwatch.StartNew();
            do { Sync(); if (ready()) return true; Thread.Sleep(20); }
            while (watch.Elapsed.TotalSeconds < seconds);
            return false;
        }
        void Select(ConnectionTile tile)
        {
            window.ConnectionList.SelectedItem = tile;
            Sync();
            Require(ReferenceEquals(model.Selected,tile),"Single connection selection was not established.");
        }
        ListBoxItem Row(ConnectionTile tile)
        {
            window.ConnectionList.ScrollIntoView(tile);
            Sync();
            return window.ConnectionList.ItemContainerGenerator.ContainerFromItem(tile) as ListBoxItem
                ?? throw new InvalidOperationException("Shortcut row was not realized.");
        }
        Button GroupButton(Guid id)
        {
            var nav = model.GroupNav.Single(n => n.GroupId==id);
            var container = window.GroupItems.ItemContainerGenerator.ContainerFromItem(nav)
                ?? throw new InvalidOperationException("Shortcut group was not realized.");
            return FindVisual<Button>(container)
                ?? throw new InvalidOperationException("Shortcut group button was not realized.");
        }
        void Query(string text)
        {
            window.SearchBox.SetCurrentValue(TextBox.TextProperty,text);
            window.SearchBox.GetBindingExpression(TextBox.TextProperty)!.UpdateSource();
            Sync();
        }
        bool Route(Key key, IInputElement focus, ModifierKeys mod = ModifierKeys.None, bool repeat = false)
        {
            bool handled=window.RouteShortcut(key,mod,focus,repeat);
            Sync();
            return handled;
        }
        void Modal<T>(Action open, Action<T> inspect) where T:Window
        {
            bool visited=false;
            Exception? error=null;
            Console.WriteLine("Keyboard shortcut smoke: opening "+typeof(T).Name+".");
            // A periodic dispatcher callback, rather than a one-shot idle
            // callback, survives any pre-modal layout pump. Bound a wrong or
            // unexpectedly delayed owned dialog so it cannot hang the suite.
            var watch=Stopwatch.StartNew();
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
                    Require(dialog is not null && visible.Length==1,"Shortcut did not open exactly its expected modal dialog.");
                    visited=true;
                    inspect(dialog!);
                }
                catch(Exception ex){error=ex;}
                finally
                {
                    foreach(var child in visible)
                        if(child.IsVisible) child.Close();
                }
            };
            timer.Start();
            try { open(); Sync(); }
            finally {timer.Stop();}
            if(error is not null) throw new InvalidOperationException("Shortcut modal smoke failed.",error);
            Require(visited,"Shortcut modal was not visited.");
            window.Activate();
            Require(WaitFor(()=>window.IsActive),"Main manager did not regain active status after modal.");
            Console.WriteLine("Keyboard shortcut smoke: completed "+typeof(T).Name+".");
        }
        void NoModal(Action action, string message)
        {
            bool unexpected=false;
            window.Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle,new Action(() =>
            {
                foreach (Window child in window.OwnedWindows)
                    if (child.IsVisible) { unexpected=true; child.Close(); break; }
            }));
            action();
            Sync();
            Require(!unexpected,message);
        }
        void CheckTooltips()
        {
            foreach(var (control,gesture) in new[] {
                (window.SearchBox as FrameworkElement,"Ctrl+F"),
                (window.NewButton as FrameworkElement,"Ctrl+N"),
                (window.CardsButton as FrameworkElement,"Ctrl+1"),
                (window.ListButton as FrameworkElement,"Ctrl+2"),
                (window.AppearanceButton as FrameworkElement,"Ctrl+,")
            })
                Require(control is not null && control.ToolTip?.ToString()?.Contains(gesture,StringComparison.Ordinal)==true &&
                    !string.IsNullOrWhiteSpace(AutomationProperties.GetName(control)),
                    "Localized command tooltip is missing its implemented shortcut: "+gesture);
        }

        try
        {
            window.DataContext=model;
            var g1=new ConnectionGroup(Guid.NewGuid(),"Synthetic laboratory");
            var g2=new ConnectionGroup(Guid.NewGuid(),"Synthetic studio");
            Require(model.SaveGroup(g1) is null && model.SaveGroup(g2) is null,"Shortcut group fixtures failed.");
            foreach(var (name,host,group) in new[] {("Aster","aster",g1.Id),("Beacon","beacon",g1.Id),("Cedar","cedar",g2.Id)})
                Require(model.SaveConnection(new ConnectionProfile(Guid.NewGuid(),name,host+".invalid",GroupId:group)) is null,
                    "Shortcut profile fixtures failed.");
            model.Preferences.Save(model.Preferences.Current with { Language=LanguagePreference.English });
            model.Preferences.SetTheme(ShellViewModel.LightTheme);
            model.SetSort.Execute(ShellViewModel.NameSort);
            window.Width=1070;window.Height=680;
            window.Activate();Sync();window.Adapt(window.Shell.ActualWidth);Sync();
            Require(WaitFor(()=>window.IsActive),"Shortcut smoke requires an active isolated main window.");
            var rows=model.Items.ToArray();
            Select(rows[0]);
            CheckTooltips();

            // Window-wide commands do not depend on an accidental ListBox focus.
            Query("Aster");
            Require(Route(Key.F,window.SortButton,ModifierKeys.Control) &&
                window.SearchBox.SelectionLength==window.SearchBox.Text.Length,"Ctrl+F did not focus/select the search field.");
            Query("");
            Require(Route(Key.D2,GroupButton(g2.Id),ModifierKeys.Control) && model.IsListView,
                "Ctrl+2 did not switch view from an incidental sidebar control.");
            Require(Route(Key.D1,window.SearchBox,ModifierKeys.Control) && !model.IsListView,
                "Ctrl+1 did not switch view when search owned input.");
            Modal<ConnectionDialog>(()=>Require(Route(Key.N,window.SortButton,ModifierKeys.Control),
                "Ctrl+N not routed from toolbar."), d=>
            {
                Require(string.IsNullOrEmpty(d.NameBox.Text),"Ctrl+N edited an existing row instead of creating.");
                // An owned editor receives keys first; background main routing cannot delete or launch.
                Require(!window.RouteShortcut(Key.Delete,ModifierKeys.None,d.NameBox) &&
                    !window.RouteShortcut(Key.Enter,ModifierKeys.None,d.NameBox) &&
                    !window.RouteShortcut(Key.D2,ModifierKeys.Control,d.NameBox) &&
                    !window.RouteShortcut(Key.Escape,ModifierKeys.None,d.NameBox),
                    "Main shell captured an owned editor's key.");
            });
            Require(confirms==0 && model.Items.Count==rows.Length,"Owned editor altered the main catalogue.");
            var settingsTarget=GroupButton(g1.Id);
            Modal<SettingsWindow>(()=>Require(Route(Key.OemComma,settingsTarget,ModifierKeys.Control),
                "Ctrl+, not routed from sidebar."),d=>
            {
                Require(!window.RouteShortcut(Key.F,ModifierKeys.Control,d) &&
                    !window.RouteShortcut(Key.Escape,ModifierKeys.None,d),
                    "Main shell stole Settings navigation.");
            });
            NoModal(()=>Route(Key.N,window.SortButton,ModifierKeys.Control,repeat:true),
                "Held Ctrl+N opened a second editor.");

            // A text editor's native input does not become a stale catalogue action.
            Query("");
            Select(rows[0]);
            Require(!Route(Key.Enter,window.SearchBox) && !Route(Key.F2,window.SearchBox) &&
                !Route(Key.Delete,window.SearchBox) && !Route(Key.Space,window.SearchBox) &&
                !Route(Key.A,window.SearchBox,ModifierKeys.Control) && confirms==0 && !model.HasNotice,
                "Search input leaked into connection shortcut routing.");
            Require(!Route(Key.Enter,window.SortButton) && !Route(Key.F2,window.SortButton) &&
                !Route(Key.Delete,window.MoreButton) && confirms==0,
                "Incidental toolbar focus used a stale connection selection.");

            // In-progress composition and processed/dead keys suppress shortcuts, not only character typing.
            window.SearchBox.Focus();
            Sync();
            var composition = new TextComposition(InputManager.Current,window.SearchBox,string.Empty,TextCompositionAutoComplete.Off);
            window.SearchBox.RaiseEvent(new TextCompositionEventArgs(Keyboard.PrimaryDevice,composition)
                { RoutedEvent=TextCompositionManager.PreviewTextInputStartEvent });
            Require(!Route(Key.D2,window.SearchBox,ModifierKeys.Control) && !model.IsListView &&
                !Route(Key.Delete,window.SearchBox) && confirms==0,"Active IME composition permitted a shell command.");
            window.SearchBox.RaiseEvent(new TextCompositionEventArgs(Keyboard.PrimaryDevice,composition)
                { RoutedEvent=TextCompositionManager.PreviewTextInputEvent });
            Require(!Route(Key.ImeProcessed,window.SearchBox,ModifierKeys.Control) &&
                !Route(Key.DeadCharProcessed,window.SearchBox,ModifierKeys.Control) &&
                Route(Key.D2,window.SearchBox,ModifierKeys.Control) && model.IsListView,
                "Processed IME/dead keys or composition recovery were handled incorrectly.");
            Console.WriteLine("Keyboard shortcut smoke: synthetic WPF composition start/completion and processed-key guards passed; installed native IME was not exercised.");

            // Popups have priority even when the prior input target is a main-window button.
            window.MoreButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,window.MoreButton));
            Sync();
            var more=window.MoreButton.ContextMenu ?? throw new InvalidOperationException("More popup missing.");
            Require(more.IsOpen && more.IsVisible && PresentationSource.FromVisual(more) is HwndSource,
                "More menu did not open an actual popup.");
            Require(!Route(Key.F,window.MoreButton,ModifierKeys.Control) && !Route(Key.Escape,window.MoreButton) && more.IsOpen,
                "Main route consumed a popup key.");
            more.IsOpen=false;Sync();
            Require(Route(Key.D1,window.MoreButton,ModifierKeys.Control) && !model.IsListView,
                "Main shortcuts did not resume after closing a popup.");
            Console.WriteLine("Keyboard shortcut smoke: popup-priority routing completed.");

            // F2/Delete use the focused row, not an unrelated ordinary selection.
            Select(rows[0]);
            var target=rows[2];
            // Resolve/layout the target before scheduling the modal inspection.
            // Row() pumps ContextIdle, which must never run the inspection before ShowDialog.
            var editTarget=Row(target);
            Modal<ConnectionDialog>(()=>Require(Route(Key.F2,editTarget),"Connection F2 not routed."),d=>
                Require(d.NameBox.Text==target.Name,"F2 edited stale selected connection."));
            // Main routing has no native background activation for a non-row source.
            Select(rows[0]);
            Require(Route(Key.Enter,Row(target)) && model.Notice==Loc.Get("Main_PreviewMode"),
                "Enter did not invoke connection open for a valid focused row.");
            model.ShowNotice(null);
            Require(Route(Key.Delete,Row(target)) && confirms==1 && lastPrompt!.Contains(target.Name,StringComparison.Ordinal) &&
                model.Items.Count==rows.Length,"Delete did not confirm exactly the focused connection, or cancellation mutated data.");
            Require(Route(Key.Delete,Row(target),repeat:true) && confirms==1,
                "Held Delete repeatedly requested destructive confirmation.");
            Console.WriteLine("Keyboard shortcut smoke: focused connection and cancellation completed.");

            // Group context is also independent of ordinary connection selection.
            var renameTarget=GroupButton(g2.Id);
            Modal<GroupDialog>(()=>Require(Route(Key.F2,renameTarget),"Group F2 not routed."),d=>
                Require(d.GroupName.Text==g2.Name,"F2 renamed the wrong group."));
            Require(Route(Key.Delete,GroupButton(g1.Id)) && confirms==2 && lastPrompt!.Contains(g1.Name,StringComparison.Ordinal) &&
                model.Groups.Count==2,"Group deletion did not confirm only the focused group.");
            var groupButton=GroupButton(g2.Id);
            var groupMenu=window.GroupItems.ContextMenu ?? throw new InvalidOperationException("Group menu is missing.");
            Require(window.PrepareGroupMenu(g2.Id),"Group menu target preparation failed.");
            groupMenu.PlacementTarget=groupButton;
            groupMenu.Placement=PlacementMode.Bottom;
            groupMenu.IsOpen=true;Sync();
            Require(groupMenu.IsOpen && groupMenu.IsVisible && PresentationSource.FromVisual(groupMenu) is HwndSource,
                "Group menu did not open an actual popup.");
            var groupActions=groupMenu.Items.OfType<MenuItem>().Where(i=>i.Visibility==Visibility.Visible).ToArray();
            Require(groupActions.Select(i=>i.InputGestureText).SequenceEqual(new[]{"F2","Delete"}) &&
                groupActions.All(i=>i.Icon is System.Windows.Shapes.Path {ActualWidth:>0,ActualHeight:>0} &&
                    i.ActualHeight>=30 && i.IsEnabled && i.Focusable &&
                    new MenuItemAutomationPeer(i).GetPattern(PatternInterface.Invoke) is IInvokeProvider),
                "Group menu lost accessible contextual shortcut hints/icons.");
            var groupBounds=groupActions.Select(i=>new Rect(i.TranslatePoint(new Point(),groupMenu),i.RenderSize)).ToArray();
            Require(groupBounds.All(r=>r.Left>=-.5 && r.Right<=groupMenu.ActualWidth+.5 &&
                r.Top>=-.5 && r.Bottom<=groupMenu.ActualHeight+.5) &&
                groupBounds.Zip(groupBounds.Skip(1),(a,b)=>a.Bottom<=b.Top+.5).All(v=>v),
                "Group menu actions clipped or overlapped.");
            screenshots.Capture(groupMenu,"keyboard-group-hints-en-light.png",SmokeScreenshots.Kind.Menu);
            groupMenu.IsOpen=false;Sync();
            Console.WriteLine("Keyboard shortcut smoke: focused group and group-popup hints completed.");

            // Batch selection is a different set. Ctrl+A only selects the visible scope,
            // Space toggles its focused row, and Delete never widens to the checked set.
            model.BeginBatch();model.ToggleBatch(rows[0].Profile.Id);Sync();
            Require(window.BatchSelectAllButton.ToolTip?.ToString()?.Contains("Ctrl+A",StringComparison.Ordinal)==true &&
                window.BatchExitButton.ToolTip?.ToString()?.Contains("Esc",StringComparison.Ordinal)==true,
                "Batch tooltips lost implemented shortcuts.");
            Select(rows[0]);
            Require(Route(Key.Space,Row(rows[2])) && model.BatchIds.ToHashSet().SetEquals(new[]{rows[0].Profile.Id,rows[2].Profile.Id}),
                "Space toggled the stale ordinary target rather than focused row.");
            Require(Route(Key.Space,Row(rows[2]),repeat:true) &&
                model.BatchIds.ToHashSet().SetEquals(new[]{rows[0].Profile.Id,rows[2].Profile.Id}),
                "Held Space repeatedly toggled a row.");
            Require(!Route(Key.A,window.SearchBox,ModifierKeys.Control) && model.BatchCount==2,
                "Ctrl+A in search changed the batch selection.");
            NoModal(()=>Require(Route(Key.N,window.MoreButton,ModifierKeys.Control),"Batch Ctrl+N must be consumed."),
                "Ctrl+N opened an editor during batch selection.");
            Require(Route(Key.Delete,Row(rows[1])) && confirms==3 && lastPrompt!.Contains(rows[1].Name,StringComparison.Ordinal) &&
                model.Items.Count==rows.Length && model.BatchCount==2,
                "Batch-mode Delete acted beyond the single focused row.");
            Query("Aster");
            Require(Route(Key.A,window.SortButton,ModifierKeys.Control) && model.BatchIds.SequenceEqual(model.Items.Select(t=>t.Profile.Id)) &&
                model.BatchCount==1,"Batch Ctrl+A did not select only visible items from incidental focus.");
            Require(Route(Key.Escape,window.SortButton) && !model.IsBatchMode && model.BatchCount==0 &&
                model.SearchTerm=="Aster","Escape did not leave batch before changing the search.");
            Query("");
            Console.WriteLine("Keyboard shortcut smoke: batch routing completed.");

            // Chinese resources do not change the physical shortcut map or catalogue identity.
            model.Preferences.Save(model.Preferences.Current with { Language=LanguagePreference.SimplifiedChinese });
            Sync();
            CheckTooltips();
            Require(Route(Key.D2,window.SortButton,ModifierKeys.Control) && model.IsListView &&
                Route(Key.D1,window.AppearanceButton,ModifierKeys.Control) && !model.IsListView,
                "Language change altered keyboard routing.");
            model.Preferences.Save(model.Preferences.Current with { Language=LanguagePreference.English });
            Sync();

            // Actual physical input is limited to safe, isolated keys and never targets
            // another process even if the runner loses foreground during startup.
            if (TryPhysical(window,window.SortButton,[0x11,0x46],()=>ReferenceEquals(Keyboard.FocusedElement,window.SearchBox),
                "Ctrl+F",Sync,WaitFor))
            {
                Query("Aster");
                window.SearchBox.Focus();
                window.SearchBox.Select(0,0);
                Sync();
                Require(window.SearchBox.Text.Length>0 && window.SearchBox.SelectionLength==0,
                    "Physical text Ctrl+A requires nonempty, unselected input.");
                bool textInput=TryPhysical(window,window.SearchBox,[0x11,0x41],()=>window.SearchBox.SelectionLength==window.SearchBox.Text.Length,
                    "native text Ctrl+A",Sync,WaitFor);
                if (textInput)
                    _=TryPhysical(window,window.SearchBox,[0x2E],()=>window.SearchBox.Text.Length==0,
                        "native text Delete",Sync,WaitFor);
                Require(confirms==3,"Physical text editing triggered background deletion.");
            }
            Query("");Select(rows[0]);
            var keyboardRow=Row(rows[2]);
            // Preserve an unrelated ordinary selection after focusing a row if WPF permits it.
            keyboardRow.Focus();Sync();
            if (TryPhysical(window,keyboardRow,[0x10,0x79],()=>
                window.ConnectionList.ContextMenu is {IsOpen:true,IsVisible:true},"native Shift+F10",Sync,WaitFor))
            {
                var popup=window.ConnectionList.ContextMenu!;
                Require(ReferenceEquals(model.Selected,rows[2]) &&
                    PresentationSource.FromVisual(popup) is HwndSource hwnd && hwnd.Handle!=0,
                    "Native Shift+F10 opened the context menu for the wrong row.");
                popup.IsOpen=false;Sync();
                Console.WriteLine("Keyboard shortcut smoke: physical Shift+F10 opened the actual focused-row WPF popup.");
            }

            model.BeginBatch();model.ToggleBatch(rows[0].Profile.Id);model.ToggleBatch(rows[2].Profile.Id);Sync();
            if (TryPhysical(window,Row(rows[2]),[0x10,0x79],()=>window.BatchMenu is {IsOpen:true,IsVisible:true},
                "native selected batch Shift+F10",Sync,WaitFor))
            {
                Require(!window.ConnectionMenu.IsOpen && model.BatchIds.ToHashSet().SetEquals(new[]{rows[0].Profile.Id,rows[2].Profile.Id}),
                    "Native selected-row context menu did not retain exact batch set.");
                window.BatchMenu.IsOpen=false;Sync();
            }
            if (TryPhysical(window,Row(rows[1]),[0x10,0x79],()=>window.ConnectionMenu is {IsOpen:true,IsVisible:true},
                "native unselected batch Shift+F10",Sync,WaitFor))
            {
                Require(!window.BatchMenu.IsOpen && ReferenceEquals(model.Selected,rows[1]) &&
                    model.BatchIds.ToHashSet().SetEquals(new[]{rows[0].Profile.Id,rows[2].Profile.Id}),
                    "Native unselected context menu changed batch set or target.");
                window.ConnectionMenu.IsOpen=false;Sync();
            }
            model.ExitBatch();Sync();

            // The same destruction path succeeds only after explicit confirmation.
            Select(rows[0]);
            confirm=true;
            Require(Route(Key.Delete,Row(rows[1])) &&
                WaitFor(()=>model.Items.All(t=>t.Profile.Id!=rows[1].Profile.Id)) &&
                confirms==4 && model.Items.Count==rows.Length-1 &&
                model.Items.Any(t=>t.Profile.Id==rows[0].Profile.Id),
                "Confirmed keyboard Delete removed the wrong connection or failed to commit.");
            Console.WriteLine("Keyboard shortcut smoke: centralized production route, window-wide focus, actual new/edit/settings/group dialogs, text/popup/modal/IME priority, focused row and group, batch Ctrl+A/Space/Esc, repeat/deletion confirmation and bilingual hints passed.");
        }
        finally
        {
            window.BatchMenu.IsOpen=false;
            if (window.MoreButton.ContextMenu is { } more) more.IsOpen=false;
            if (window.GroupItems.ContextMenu is { } group) group.IsOpen=false;
            if (window.ConnectionList.ContextMenu is { } context) context.IsOpen=false;
            window.ConfirmOverride=previousConfirm;
            window.CopyAddressOverride=previousCopy;
            model.ExitBatch();
            window.DataContext=original;
            Require(original.Preferences.Current==priorPreference,"Isolated shortcut test changed caller preferences.");
            original.Preferences.ApplyTheme();
            Loc.Apply(LanguagePreference.English);
            window.Width=previousWidth;window.Height=previousHeight;
            Sync();window.Adapt(window.Shell.ActualWidth);Sync();
            folder.Delete(recursive:true);
        }
    }

    private static bool TryPhysical(MainWindow window, IInputElement target, ushort[] keys, Func<bool> ready,
        string label, Action sync, Func<Func<bool>,double,bool> wait)
    {
        window.Activate();
        target.Focus();
        sync();
        var hwnd=new WindowInteropHelper(window).Handle;
        if (hwnd==0 || GetForegroundWindow()!=hwnd || !window.IsActive || !ReferenceEquals(Keyboard.FocusedElement,target) ||
            new[]{0x10,0x11,0x12,0x5B,0x5C}.Any(v=>(GetAsyncKeyState(v)&0x8000)!=0))
        {
            Console.WriteLine("Keyboard shortcut smoke: physical "+label+" skipped; isolated window/focus/modifier guard was not met.");
            return false;
        }

        var inputs=keys.Select(k=>KeyboardInput(k,false)).Concat(keys.Reverse().Select(k=>KeyboardInput(k,true))).ToArray();
        // Recheck right before the only global input call. Inputs are balanced in one call.
        if (GetForegroundWindow()!=hwnd)
        {
            Console.WriteLine("Keyboard shortcut smoke: physical "+label+" skipped; foreground changed before input.");
            return false;
        }
        uint sent=SendInput((uint)inputs.Length,inputs,Marshal.SizeOf<Input>());
        if (sent==0)
        {
            Console.WriteLine("Keyboard shortcut smoke: physical "+label+" skipped; Windows rejected isolated SendInput.");
            return false;
        }
        if (sent!=inputs.Length)
        {
            var releases=keys.Reverse().Select(k=>KeyboardInput(k,true)).ToArray();
            _=SendInput((uint)releases.Length,releases,Marshal.SizeOf<Input>());
            throw new InvalidOperationException("Partial physical keyboard injection; keys released.");
        }
        if (!wait(ready,3))
        {
            if (GetForegroundWindow()!=hwnd)
            {
                Console.WriteLine("Keyboard shortcut smoke: physical "+label+" unavailable; foreground was lost after isolated input.");
                return false;
            }
            throw new InvalidOperationException("Physical shortcut failed after actual SendInput: "+label);
        }
        Console.WriteLine("Keyboard shortcut smoke: physical "+label+" passed.");
        return true;
    }

    private static Input KeyboardInput(ushort key,bool released) => new()
    { Type=1, Data=new InputUnion { Keyboard=new KeyboardData { VirtualKey=key,Flags=released ? 2u : 0u } } };

    [StructLayout(LayoutKind.Sequential)]
    private struct Input { public uint Type; public InputUnion Data; }
    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)]public KeyboardData Keyboard;
        [FieldOffset(0)]public MouseData Mouse;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct KeyboardData { public ushort VirtualKey,ScanCode;public uint Flags,Time; public UIntPtr ExtraInfo; }
    [StructLayout(LayoutKind.Sequential)]
    private struct MouseData { public int X,Y;public uint MouseDataValue,Flags,Time;public UIntPtr ExtraInfo; }

    [DllImport("user32.dll",SetLastError=true)] private static extern uint SendInput(uint count,Input[] inputs,int size);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);

    private static T? FindVisual<T>(DependencyObject root) where T:DependencyObject
    {
        if(root is T item) return item;
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
            if(FindVisual<T>(VisualTreeHelper.GetChild(root,i)) is { } child) return child;
        return null;
    }
    private static void Require(bool condition,string message)
    {
        if(!condition) throw new InvalidOperationException(message);
    }
    private sealed class NoCredentials : ICredentialStore
    {
        public SecureString? ReadPassword(ConnectionProfile profile) => throw new InvalidOperationException("Shortcut test accessed vault.");
        public void SavePassword(ConnectionProfile profile,SecureString replacement) => throw new InvalidOperationException("Shortcut test wrote vault.");
        public void DeletePassword(Guid id,Guid revision) => throw new InvalidOperationException("Shortcut test deleted vault data.");
    }
}
