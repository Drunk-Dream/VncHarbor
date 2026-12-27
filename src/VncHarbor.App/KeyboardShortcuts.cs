using System.Windows.Input;

namespace VncHarbor.App;

/// <summary>One inventory for routing and the physical-key labels shown in the UI.</summary>
public static class KeyboardShortcuts
{
    internal readonly record struct Chord(Key Key, ModifierKeys Modifiers, string Hint)
    {
        internal bool Matches(Key key, ModifierKeys modifiers) => Key == key && Modifiers == modifiers;
    }

    internal static readonly Chord Search = new(Key.F, ModifierKeys.Control, "Ctrl+F");
    internal static readonly Chord New = new(Key.N, ModifierKeys.Control, "Ctrl+N");
    internal static readonly Chord Cards = new(Key.D1, ModifierKeys.Control, "Ctrl+1");
    internal static readonly Chord List = new(Key.D2, ModifierKeys.Control, "Ctrl+2");
    internal static readonly Chord Settings = new(Key.OemComma, ModifierKeys.Control, "Ctrl+,");
    internal static readonly Chord Connect = new(Key.Enter, ModifierKeys.None, "Enter");
    internal static readonly Chord Edit = new(Key.F2, ModifierKeys.None, "F2");
    internal static readonly Chord Delete = new(Key.Delete, ModifierKeys.None, "Delete");
    internal static readonly Chord ContextMenu = new(Key.F10, ModifierKeys.Shift, "Shift+F10");
    internal static readonly Chord SelectAll = new(Key.A, ModifierKeys.Control, "Ctrl+A");
    internal static readonly Chord ToggleBatch = new(Key.Space, ModifierKeys.None, "Space");
    internal static readonly Chord ExitBatch = new(Key.Escape, ModifierKeys.None, "Esc");

    public static string SearchHint => Search.Hint;
    public static string NewHint => New.Hint;
    public static string CardsHint => Cards.Hint;
    public static string ListHint => List.Hint;
    public static string SettingsHint => Settings.Hint;
    public static string ConnectHint => Connect.Hint;
    public static string EditHint => Edit.Hint;
    public static string DeleteHint => Delete.Hint;
    public static string ContextMenuHint => ContextMenu.Hint;
    public static string SelectAllHint => SelectAll.Hint;
    public static string ToggleBatchHint => ToggleBatch.Hint;
    public static string ExitBatchHint => ExitBatch.Hint;
}
