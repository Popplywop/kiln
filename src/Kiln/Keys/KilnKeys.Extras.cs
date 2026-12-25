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

    public static readonly KeyBinding CopyCell = new("y", "grid: copy cell", KeyPattern.OfChar('y'));
    public static readonly KeyBinding CopyRowWithHeaders = new("Y", "grid: copy row with headers", KeyPattern.OfChar('Y'));
    public static readonly KeyBinding CopyColumn = new("c", "grid: copy column", KeyPattern.OfChar('c'));
    public static readonly KeyBinding CopyColumnWithHeader = new("C", "grid: copy column with header", KeyPattern.OfChar('C'));

    /// <summary>Open the grid's cell in the cell viewer. Enter or <c>v</c>, only while the grid has the keys.</summary>
    public static readonly KeyBinding ViewCell = new("enter", "grid: view cell", KeyPattern.Of(ConsoleKey.Enter), KeyPattern.OfChar('v'));

    /// <summary>Sort the grid by the cell's column: ascending, descending, off.</summary>
    public static readonly KeyBinding SortColumn = new("s", "grid: sort by column (ascending, descending, off)", KeyPattern.OfChar('s'));

    public static readonly KeyBinding ClearSort = new("", "grid: clear sort");

    /// <summary>Filter the grid's rows. Vim's search key, but Vim keys are for the editor only.</summary>
    public static readonly KeyBinding FilterRows = new("/", "grid: filter rows…", KeyPattern.OfChar('/'));

    /// <summary>Take the filter off. Esc: below Cancel, which has it while a query runs.</summary>
    public static readonly KeyBinding ClearFilter = new("esc", "grid: clear filter", KeyPattern.Of(ConsoleKey.Escape));

    public static readonly KeyBinding CopyAll = new("", "grid: copy all rows with headers (TSV)");
}
