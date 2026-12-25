using ConsoleForge.Core;

namespace Kiln.Keys;

// Keys of one tab, dialog or screen. They are not in the palette, which cannot be opened there or would say little; their
// place shows them in its own key line.
internal static partial class KilnKeys
{
    /// <summary>Back to the editor from the results or the explorer. Shift+Tab too: there is nothing to go backwards through.</summary>
    public static readonly KeyBinding FocusEditor = new("tab", "back to the editor", KeyPattern.Plain(ConsoleKey.Tab), KeyPattern.WithShift(ConsoleKey.Tab));

    /// <summary>Straight to the buffer at a position.</summary>
    public static KeyBinding GoToBuffer(int number) =>
        new("alt+" + number, "go to buffer " + number, new KeyPattern(ConsoleKey.D0 + number, Shift: false, Alt: true, Ctrl: false));

    /// <summary>Show the whole tree again. Esc: below cancel, which has it while a query runs.</summary>
    public static readonly KeyBinding ExplorerClearFilter = new("esc", "explorer: clear filter", KeyPattern.Of(ConsoleKey.Escape));

    /// <summary>Remove the watch the Watch tab's cursor is on.</summary>
    public static readonly KeyBinding RemoveWatch = new("d", "watch tab: remove the watch", KeyPattern.OfChar('d'), KeyPattern.OfChar('x'), KeyPattern.Of(ConsoleKey.Delete));

    /// <summary>Open the rows of the watch the Watch tab's cursor is on.</summary>
    public static readonly KeyBinding ShowWatchRows = new("enter", "watch tab: open a table's rows", new KeyPattern(ConsoleKey.Enter, Alt: false, Ctrl: false));

    /// <summary>Show the frame the Call stack tab's cursor is on, in the editor and the Locals tab.</summary>
    public static readonly KeyBinding ShowFrame = new("enter", "call stack tab: show the frame", KeyPattern.Of(ConsoleKey.Enter));

    public static readonly KeyBinding CellWrap = new("w", "cell viewer: wrap lines, or not", KeyPattern.OfChar('w'));
    public static readonly KeyBinding CellCopy = new("y", "cell viewer: copy what is shown", KeyPattern.OfChar('y'), KeyPattern.WithCtrl(ConsoleKey.C));
    public static readonly KeyBinding CellCopyRaw = new("Y", "cell viewer: copy the value as the server sent it", KeyPattern.OfChar('Y'));
    public static readonly KeyBinding CellClose = new("q", "cell viewer: close", KeyPattern.OfChar('q'));

    public static readonly KeyBinding ActivityRefresh = new("r", "activity monitor: refresh");
    public static readonly KeyBinding ActivityKill = new("k", "activity monitor: kill the session");
    public static readonly KeyBinding ActivitySleeping = new("s", "activity monitor: show or hide sleeping sessions");
    public static readonly KeyBinding ActivitySystem = new("x", "activity monitor: show or hide the server's own sessions");
    public static readonly KeyBinding ActivityBack = new("backspace", "activity monitor: back to the list", KeyPattern.Of(ConsoleKey.Backspace));

    /// <summary>Put an old query in the editor. Tab and not Alt+Enter: the dialog has one text line, so Tab has nothing else to do.</summary>
    public static readonly KeyBinding HistoryInsert = new("tab", "history: insert the query at the cursor", KeyPattern.Of(ConsoleKey.Tab));

    public static readonly KeyBinding ConnectionNew = new("n", "connect screen: new connection");
    public static readonly KeyBinding ConnectionEdit = new("e", "connect screen: edit the connection");
    public static readonly KeyBinding ConnectionDelete = new("d", "connect screen: delete the connection");
}
