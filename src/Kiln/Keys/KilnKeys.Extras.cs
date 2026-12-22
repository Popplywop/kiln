using ConsoleForge.Core;

namespace Kiln.Keys;

// Bindings of the features added after the first release, kept apart from the main list.
internal static partial class KilnKeys
{
    /// <summary>
    /// Open the query history. Ctrl+Shift+H cannot be told from Ctrl+H (Backspace) in most terminals, so
    /// Alt+H, which nothing else uses; Vim has no Alt keys.
    /// </summary>
    public static readonly KeyBinding History = new("alt+h", "query history…", KeyPattern.WithAlt(ConsoleKey.H));

    /// <summary>Export the result set in view as CSV, TSV, JSON or INSERT statements, to the clipboard or a file. Alt+E: Ctrl+E is run.</summary>
    public static readonly KeyBinding Export = new("alt+e", "export results…", KeyPattern.WithAlt(ConsoleKey.E));

    // The grid's copy keys are bare letters, so they exist as keys only while the grid has the keyboard; from
    // anywhere else (and in the palette) they are the same commands without one.
    /// <summary>
    /// Switch the buffer's database. Ctrl+U is SSMS's key; Vim keeps it for half a page up, and the Plan tab for
    /// scrolling its details, so there it is a palette entry (and Vim has <c>:use</c>).
    /// </summary>
    public static readonly KeyBinding SwitchDatabase = new("ctrl+u", "switch database…", KeyPattern.WithCtrl(ConsoleKey.U));

    /// <summary>
    /// Point the buffer at another connection (SSMS's Change Connection). Alt+C is also "match case" while the find
    /// bar is open, which has the keys then; Vim has no Alt keys, so nothing there competes.
    /// </summary>
    public static readonly KeyBinding ChangeConnection = new("alt+c", "change connection…", KeyPattern.WithAlt(ConsoleKey.C));

    private static readonly KeyBinding CopyCell = new("y", "grid: copy cell", KeyPattern.OfChar('y'));
    private static readonly KeyBinding CopyRowWithHeaders = new("Y", "grid: copy row with headers", KeyPattern.OfChar('Y'));
    private static readonly KeyBinding CopyColumn = new("c", "grid: copy column", KeyPattern.OfChar('c'));
    private static readonly KeyBinding CopyColumnWithHeader = new("C", "grid: copy column with header", KeyPattern.OfChar('C'));

    private static readonly KeyBinding CopyAll = new("", "grid: copy all rows with headers (TSV)");

    private static KeyBinding InGrid(KeyBinding b, KeyContext c)
    {
        var keys = c.Focus == Pane.Results;
        return b with { Enabled = c.HasRows && !c.OnPlan, Patterns = keys ? b.Patterns : [], HelpKey = keys ? b.HelpKey : "" };
    }

    private static void ExtraBindings(KeyMap map, KeyContext c)
    {
        map.On(InGrid(CopyCell, c), () => new CopyCellMsg());
        map.On(InGrid(CopyRowWithHeaders, c), () => new CopyRowMsg(true));
        map.On(InGrid(CopyColumn, c), () => new CopyColumnMsg(false));
        map.On(InGrid(CopyColumnWithHeader, c), () => new CopyColumnMsg(true));
        map.On(CopyAll with { Enabled = c.HasRows && !c.OnPlan }, () => new ExportChosenMsg(Data.Export.ExportFormat.Tsv, ToFile: false));
        map.On(History, () => new HistoryMsg());
        // The find bar reads Alt+C as "match case" while it is open; the palette still offers the command.
        map.On(c.Finding ? ChangeConnection with { Patterns = [], HelpKey = "" } : ChangeConnection, () => new ConnectionsMsg());
        var ctrlUTaken = c.VimEditing || c is { Focus: Pane.Results, OnPlan: true };
        map.On(ctrlUTaken ? SwitchDatabase with { Patterns = [], HelpKey = "" } : SwitchDatabase, () => new DatabasesMsg());
        map.On(Export with { Enabled = c.HasRows && !c.OnPlan }, () => new ExportMsg());
    }
}
