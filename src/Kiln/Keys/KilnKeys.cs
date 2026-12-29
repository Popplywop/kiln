using ConsoleForge.Core;

using Kiln.Explorer;

namespace Kiln.Keys;

/// <summary>The two panes of the main screen.</summary>
internal enum Pane
{
    /// <summary>The script editor.</summary>
    Editor,

    /// <summary>Result grids and messages.</summary>
    Results,

    /// <summary>The object explorer, on the left.</summary>
    Explorer,
}

/// <summary>What decides which bindings are active, derived from the model each time.</summary>
/// <param name="Focus">The focused pane.</param>
/// <param name="Running">A query is running.</param>
/// <param name="HasSelection">The editor has a selection.</param>
/// <param name="HasRows">The result set in view has rows.</param>
/// <param name="CanUndo">The editor has an edit to take back.</param>
/// <param name="CanRedo">The editor has an undone edit to bring back.</param>
/// <param name="Finding">The find bar is open and has the keyboard.</param>
/// <param name="Replacing">The find bar shows its replace row.</param>
/// <param name="Vim">The Vim mode, or null while Vim keys are off.</param>
/// <param name="VimBusy">Vim is in a mode other than Normal, or has half a command typed, so Esc is its to take.</param>
/// <param name="ExplorerShown">The object explorer is on screen.</param>
/// <param name="Node">What the explorer's cursor is on, or null when it is on nothing.</param>
/// <param name="ExplorerFiltering">The explorer's filter line has the keyboard.</param>
/// <param name="HasPlan">The last run collected an execution plan.</param>
/// <param name="OnPlan">The Plan tab is in front of the results pane.</param>
/// <param name="MissingIndex">The statement the Plan tab's cursor is in has a missing index suggestion.</param>
/// <param name="ActualPlan">Runs include their actual plan.</param>
/// <param name="Statistics">Runs include STATISTICS IO and TIME.</param>
/// <param name="HasStats">The last run collected statistics, so there is a Stats tab to show.</param>
/// <param name="Errors">The last run reported an error that names a script line, so next and previous error have somewhere to go.</param>
/// <param name="ErrorSelected">The Messages tab has the keys and its cursor is on such an error, so Enter goes to it.</param>
/// <param name="Completing">The completion list is open, so Up, Down, Enter, Tab and Esc are its.</param>
/// <param name="ExplorerAvailable">The window has room for the object explorer, shown or not, so the help bar can say how to toggle it.</param>
/// <param name="OnGrid">The Results tab (the grid) is in front of the results pane, so the grid's letter keys and Enter are its.</param>
/// <param name="GridFiltered">The result grid in view has a filter set, which Esc takes off.</param>
/// <param name="Debugging">A debug session is open, so F5 continues and Shift+F5 stops.</param>
/// <param name="NodeOffDatabase">The explorer's cursor is on something in no database of the server (a linked server, a trigger of the server), so there is nothing to <c>USE</c>.</param>
/// <param name="ExplorerFiltered">The explorer shows a filtered tree, which Esc undoes.</param>
/// <param name="OnWatch">The debugger's Watch tab is in front of the results pane.</param>
/// <param name="OnCallStack">The debugger's Call stack tab is in front of the results pane.</param>
/// <param name="OnReferences">The References tab is in front of the results pane.</param>
/// <param name="ReferenceSelected">Its cursor is on an object, which Enter opens, and not on a heading.</param>
/// <param name="Searching">The buffer is still looking for references, which Esc stops from the tab.</param>
/// <param name="Surface">What reads the keys: the window's panes, or a dialog or screen with commands of its own.</param>
/// <param name="Json">The buffer holds JSON, not a script, so running it is not suggested.</param>
internal readonly record struct KeyContext(
    Pane Focus, bool Running, bool HasSelection, bool HasRows, bool CanUndo = false, bool CanRedo = false,
    bool Finding = false, bool Replacing = false, VimMode? Vim = null, bool VimBusy = false,
    bool ExplorerShown = false, Explorer.ExplorerKind? Node = null, bool ExplorerFiltering = false,
    bool HasPlan = false, bool OnPlan = false, bool MissingIndex = false, bool ActualPlan = false, bool Completing = false,
    bool ExplorerAvailable = false, bool Errors = false, bool ErrorSelected = false, bool GridFiltered = false, bool OnGrid = false,
    bool Statistics = false, bool HasStats = false, bool Debugging = false, bool NodeOffDatabase = false,
    bool ExplorerFiltered = false, bool OnWatch = false, bool OnCallStack = false, bool OnReferences = false, bool ReferenceSelected = false, bool Searching = false, KeySurface Surface = KeySurface.Window, bool Json = false)
{
    /// <summary>The editor has the keyboard and Vim reads its keys. A dialog in front of it has the keyboard instead.</summary>
    public bool VimEditing => Vim is not null && Focus == Pane.Editor && !Finding && Surface == KeySurface.Window;

    /// <summary>
    /// Vim is in a mode that scrolls and pages (Normal, Visual, Visual line), so Ctrl+F, Ctrl+E and the
    /// rest are its keys. In Insert mode and on the <c>:</c> and <c>/</c> lines Vim has no use for them
    /// and Kiln's find and run keep theirs.
    /// </summary>
    public bool VimPaging => VimEditing && Vim is VimMode.Normal or VimMode.Visual or VimMode.VisualLine;

    /// <summary>
    /// Whether Vim has a use for <paramref name="chord"/> now, which comes before any command's: its paging and scrolling keys,
    /// its redo (typing <c>Ctrl+R</c> in Insert mode is nothing to it), Ctrl+U everywhere, and Esc while it is in the middle of
    /// something, so that a query is only cancelled by Esc once Vim is idle in Normal mode. Ctrl+W is Vim's in every pane: the
    /// window prefix, or the word before the cursor where text is typed.
    /// </summary>
    public bool VimReads(KeyChord chord)
    {
        if (Vim is not null && Surface == KeySurface.Window && chord == new KeyChord(default, 'w', Ctrl: true)) return true;
        if (Vim is not null && Focus != Pane.Editor && Surface == KeySurface.Window && !OnPlan && !OnReferences)
            return chord is { Character: 'd' or 'u', Ctrl: true, Shift: false, Alt: false };
        if (!VimEditing) return false;
        if (chord == new KeyChord(ConsoleKey.Escape)) return VimBusy;
        return chord is { Character: not '\0', Ctrl: true, Shift: false, Alt: false } && chord.Character switch
        {
            'f' or 'b' or 'e' or 'd' or 'y' => VimPaging,
            'r' => Vim != VimMode.Insert,
            'u' => true,
            _ => false,
        };
    }

    /// <summary>Whether what has the focus is typed in, so that a bare key is text or a movement of the cursor.</summary>
    public bool Typing => Surface is KeySurface.Window ? Focus == Pane.Editor : Surface is KeySurface.History or KeySurface.Connect;
}

/// <summary>
/// Every key binding of the main screen, in one place. A binding is a value carrying both its keys and
/// its help text; <see cref="KeyCommands"/> gives it the name it has in the settings and says when it applies.
/// <see cref="For"/> returns the map for the current state; keys it does not handle fall through to the focused pane's own
/// editing (typing, arrows, paging).
/// </summary>
internal static partial class KilnKeys
{
    /// <summary>Run the selection, or the whole script.</summary>
    public static readonly KeyBinding Run = new("F5", "run script or selection", KeyPattern.Of(ConsoleKey.F5), KeyPattern.WithCtrl(ConsoleKey.E));

    /// <summary>Run the statement under the cursor. Ctrl+Enter needs a terminal with the Kitty keyboard protocol; F8 works everywhere.</summary>
    public static readonly KeyBinding RunStatement = new("F8", "run statement", KeyPattern.Of(ConsoleKey.F8), KeyPattern.WithCtrl(ConsoleKey.Enter));

    /// <summary>
    /// Show the estimated plan of the selection or the script, without running it. Ctrl+L is SSMS's key and
    /// nothing else here uses it.
    /// </summary>
    public static readonly KeyBinding EstimatedPlan = new("ctrl+l", "estimated plan", KeyPattern.WithCtrl(ConsoleKey.L));

    /// <summary>The estimated plan of the statement under the cursor; reachable from the palette only.</summary>
    public static readonly KeyBinding EstimatedStatementPlan = new("", "estimated plan for statement");

    /// <summary>
    /// Include the actual plan with every run, or stop. SSMS's Ctrl+M is Enter to a terminal (both are
    /// carriage return), so it cannot be told apart; Alt+M is the nearest free key.
    /// </summary>
    public static KeyBinding ToggleActualPlan(bool on) =>
        new("alt+m", on ? "include actual plan (on)" : "include actual plan (off)", KeyPattern.WithAlt(ConsoleKey.M));

    /// <summary>Bring up the Plan tab; reachable from the palette only.</summary>
    public static readonly KeyBinding ShowPlan = new("", "show execution plan");

    /// <summary>Copy the plan's XML to the clipboard; reachable from the palette only.</summary>
    public static readonly KeyBinding CopyPlanXml = new("", "copy plan XML");

    /// <summary>Save the plan as a <c>.sqlplan</c> file next to the script; reachable from the palette only.</summary>
    public static readonly KeyBinding SavePlan = new("", "save plan as .sqlplan");

    /// <summary>Put the missing index suggestion of the plan's statement in a new buffer. A letter, so only while the Plan tab has the keys.</summary>
    public static readonly KeyBinding MissingIndexScript = new("m", "plan: missing index in new buffer", KeyPattern.OfChar('m'));

    /// <summary>Scroll the Plan tab's details down, when a node has more to say than fits. Ctrl+D and Ctrl+U are Vim's half pages.</summary>
    public static readonly KeyBinding PlanDetailsDown = new("ctrl+d", "plan and references: scroll the details down", KeyPattern.WithCtrl(ConsoleKey.D));

    /// <summary>Scroll the Plan tab's details up.</summary>
    public static readonly KeyBinding PlanDetailsUp = new("ctrl+u", "plan and references: scroll the details up", KeyPattern.WithCtrl(ConsoleKey.U));

    /// <summary>Cancel a running query.</summary>
    public static readonly KeyBinding Cancel = new("esc", "cancel query", KeyPattern.Of(ConsoleKey.Escape), KeyPattern.WithCtrl(ConsoleKey.C));

    /// <summary>Turn Vim keys on or off and remember it; reachable from the palette only.</summary>
    public static readonly KeyBinding ToggleVim = new("", "toggle Vim mode");

    /// <summary>Send Vim's yanks and deletes to the system clipboard, or stop; reachable from the palette and <c>:set clipboard</c>.</summary>
    public static readonly KeyBinding ToggleVimClipboard = new("", "toggle Vim clipboard");

    /// <summary>Save the buffer.</summary>
    public static readonly KeyBinding Save = new("ctrl+s", "save", KeyPattern.WithCtrl(ConsoleKey.S));

    /// <summary>Open a file.</summary>
    public static readonly KeyBinding OpenFile = new("ctrl+o", "open file", KeyPattern.WithCtrl(ConsoleKey.O));

    /// <summary>Open a new, empty buffer. Ctrl+T is the same, as in a browser.</summary>
    public static readonly KeyBinding NewBuffer = new("ctrl+n/ctrl+t", "new buffer", KeyPattern.WithCtrl(ConsoleKey.N), KeyPattern.WithCtrl(ConsoleKey.T));

    /// <summary>
    /// Close the buffer. Ctrl+W is a browser's key for it; with Vim keys on it is the window prefix instead
    /// (see <see cref="KeyContext.VimReads"/>), and Ctrl+W q closes.
    /// </summary>
    public static readonly KeyBinding CloseBuffer = new("ctrl+w", "close buffer", KeyPattern.WithCtrl(ConsoleKey.W));

    /// <summary>
    /// The next buffer. Ctrl+PageDown arrives in every terminal that sends modified keys; Ctrl+Tab only in one
    /// speaking the Kitty keyboard protocol (or xterm's modifyOtherKeys), so it is a bonus, not the way.
    /// </summary>
    public static readonly KeyBinding NextBuffer = new("ctrl+pgdn", "next buffer", KeyPattern.WithCtrl(ConsoleKey.PageDown), new KeyPattern(ConsoleKey.Tab, Shift: false, Alt: false, Ctrl: true));

    /// <summary>The previous buffer; Ctrl+Shift+Tab has the same caveat as Ctrl+Tab.</summary>
    public static readonly KeyBinding PreviousBuffer = new("ctrl+pgup", "previous buffer", KeyPattern.WithCtrl(ConsoleKey.PageUp), new KeyPattern(ConsoleKey.Tab, Shift: true, Alt: false, Ctrl: true));

    /// <summary>The list of buffers. Alt+1 to Alt+9 go straight to one; they are not listed, since nine entries would fill the palette.</summary>
    public static readonly KeyBinding Buffers = new("alt+b", "buffers…", KeyPattern.WithAlt(ConsoleKey.B));

    /// <summary>
    /// Format the selection, or the whole script when nothing is selected. Shift+Alt+F is VS Code's key and
    /// arrives as Esc F from a legacy terminal (Alt) with a capital (Shift); F4 is the same command for
    /// a terminal or multiplexer that swallows Alt chords.
    /// </summary>
    public static readonly KeyBinding Format = new("shift+alt+f/F4", "format document",
        new KeyPattern(ConsoleKey.F, Shift: true, Alt: true, Ctrl: false),
        new KeyPattern(ConsoleKey.F4, Shift: false, Alt: false, Ctrl: false));

    /// <summary>Format the whole script even with a selection; reachable from the palette only.</summary>
    public static readonly KeyBinding FormatDocument = new("", "format document");

    /// <summary>Open the find bar.</summary>
    public static readonly KeyBinding Find = new("ctrl+f", "find", KeyPattern.WithCtrl(ConsoleKey.F));

    /// <summary>
    /// Open the find bar with its replace row. A terminal that does not tell Ctrl+H from Backspace
    /// sends Backspace for it, so Ctrl+R is the same command.
    /// </summary>
    public static readonly KeyBinding Replace = new("ctrl+h", "replace", KeyPattern.WithCtrl(ConsoleKey.H), KeyPattern.WithCtrl(ConsoleKey.R));

    /// <summary>The next match.</summary>
    public static readonly KeyBinding FindNext = new("F3", "find next", new KeyPattern(ConsoleKey.F3, Shift: false));

    /// <summary>The previous match.</summary>
    public static readonly KeyBinding FindPrevious = new("shift+F3", "find previous", KeyPattern.WithShift(ConsoleKey.F3));

    /// <summary>Case-sensitive search on or off, while the find bar is open.</summary>
    public static readonly KeyBinding MatchCase = new("alt+c", "match case", KeyPattern.WithAlt(ConsoleKey.C));

    /// <summary>Whole-word search on or off, while the find bar is open.</summary>
    public static readonly KeyBinding WholeWord = new("alt+w", "whole word", KeyPattern.WithAlt(ConsoleKey.W));

    /// <summary>Replace every match in one undo step. Enter in the replace field replaces one; that and Esc are handled by the bar itself.</summary>
    public static readonly KeyBinding ReplaceAll = new("alt+a", "replace all", KeyPattern.WithAlt(ConsoleKey.A));

    /// <summary>Palette entry for Enter in the replace field.</summary>
    public static readonly KeyBinding ReplaceOne = new("enter", "replace match");

    /// <summary>Palette entry for Esc in the find bar.</summary>
    public static readonly KeyBinding CloseFind = new("esc", "close find bar");

    /// <summary>
    /// Open the completion list. A terminal sends Ctrl+Space as NUL (Ctrl+@), which the input decoder reports as
    /// Ctrl+2, or as Ctrl+Space itself under the Kitty keyboard protocol; both are bound. Some desktops and input
    /// methods take Ctrl+Space for themselves (switching input source), so Alt+/ does the same.
    /// </summary>
    public static readonly KeyBinding Complete = new("ctrl+space/alt+/", "complete",
        KeyPattern.WithCtrl(ConsoleKey.Spacebar), KeyPattern.WithCtrl(ConsoleKey.D2), KeyPattern.WithAlt(ConsoleKey.Divide));

    /// <summary>Read the schema of the buffer's database again; reachable from the palette only.</summary>
    public static readonly KeyBinding RefreshSchema = new("", "Refresh IntelliSense cache");

    /// <summary>The completion list opening by itself on or off; reachable from the palette only.</summary>
    public static readonly KeyBinding ToggleAutocomplete = new("", "toggle autocomplete");

    /// <summary>Save the connection in use as a profile; reachable from the palette only.</summary>
    public static readonly KeyBinding SaveConnection = new("", "save connection as profile");

    /// <summary>Move focus between editor and results.</summary>
    public static readonly KeyBinding SwitchFocus = new("F6", "switch pane", KeyPattern.Of(ConsoleKey.F6));

    // KeyPattern.WithAlt leaves the other modifiers open, and here Shift is what tells moving from resizing.
    private static KeyPattern Alt(ConsoleKey key) => new(key, Shift: false, Alt: true, Ctrl: false);
    private static KeyPattern AltShift(ConsoleKey key) => new(key, Shift: true, Alt: true, Ctrl: false);

    /// <summary>To the explorer, which is shown when it was hidden.</summary>
    public static readonly KeyBinding FocusLeft = new("alt+←", "focus explorer", Alt(ConsoleKey.LeftArrow));

    /// <summary>From the explorer back to the editor or the results, whichever had the focus last.</summary>
    public static readonly KeyBinding FocusRight = new("alt+→", "focus pane right of the explorer", Alt(ConsoleKey.RightArrow));

    /// <summary>From the results to the editor above them.</summary>
    public static readonly KeyBinding FocusUp = new("alt+↑", "focus pane above", Alt(ConsoleKey.UpArrow));

    /// <summary>From the editor to the results below it.</summary>
    public static readonly KeyBinding FocusDown = new("alt+↓", "focus pane below", Alt(ConsoleKey.DownArrow));

    /// <summary>
    /// Maximize the focused pane. F9 itself is the debugger's breakpoint and never this, so a key does not change meaning with the
    /// focus; Alt+Z ("zoom") is for terminals that keep Ctrl+F9.
    /// </summary>
    public static readonly KeyBinding Maximize = new("ctrl+F9/alt+z", "maximize pane", KeyPattern.WithCtrl(ConsoleKey.F9), KeyPattern.WithAlt(ConsoleKey.Z));

    /// <summary>Rows the divider moves per press.</summary>
    public const int ResizeStep = 2;

    /// <summary>
    /// Give the editor more rows. Alt+Shift+Down is the same: Ctrl+Arrow is taken by the window manager in some
    /// desktop terminals (macOS Mission Control). Alt+Arrow alone moves the focus, so both are exact.
    /// </summary>
    public static readonly KeyBinding GrowEditor = new("ctrl+↓", "taller editor", KeyPattern.WithCtrl(ConsoleKey.DownArrow), AltShift(ConsoleKey.DownArrow));

    /// <summary>Give the results more rows; Alt+Shift+Up is the same.</summary>
    public static readonly KeyBinding ShrinkEditor = new("ctrl+↑", "taller results", KeyPattern.WithCtrl(ConsoleKey.UpArrow), AltShift(ConsoleKey.UpArrow));

    /// <summary>Back to the default proportion; reachable from the palette only.</summary>
    public static readonly KeyBinding ResetSplit = new("", "reset pane sizes");

    /// <summary>Swap Results and Messages.</summary>
    public static readonly KeyBinding ToggleTab = new("F7", "results / messages", KeyPattern.Of(ConsoleKey.F7));

    /// <summary>
    /// Show or hide the object explorer. Ctrl+B is Vim's page-up in Normal and Visual mode, where Vim keeps it
    /// and F2 is the way; elsewhere both work.
    /// </summary>
    public static readonly KeyBinding ToggleExplorer = new("ctrl+b/F2", "toggle object explorer", KeyPattern.WithCtrl(ConsoleKey.B), KeyPattern.Of(ConsoleKey.F2));

    /// <summary>Columns the explorer's edge moves per press.</summary>
    public const int ExplorerResizeStep = 2;

    /// <summary>Narrow the explorer, with it focused. Alt+Shift+Arrow is the same, for terminals that swallow Ctrl+Arrow.</summary>
    public static readonly KeyBinding NarrowExplorer = new("ctrl+←", "explorer: narrower", KeyPattern.WithCtrl(ConsoleKey.LeftArrow), AltShift(ConsoleKey.LeftArrow));

    /// <summary>Widen the explorer, with it focused.</summary>
    public static readonly KeyBinding WidenExplorer = new("ctrl+→", "explorer: wider", KeyPattern.WithCtrl(ConsoleKey.RightArrow), AltShift(ConsoleKey.RightArrow));

    // The explorer's one-letter keys: no chord, so each is only the letter while it is focused. They are
    // also in the palette (under "explorer:") for when it is not.
    public static readonly KeyBinding ExplorerSelect = new("s", "explorer: SELECT TOP 1000", KeyPattern.OfChar('s'));
    public static readonly KeyBinding ExplorerSelectRun = new("S", "explorer: SELECT TOP 1000 and run", KeyPattern.OfChar('S'));
    public static readonly KeyBinding ExplorerScript = new("c", "explorer: script CREATE", KeyPattern.OfChar('c'));
    public static readonly KeyBinding ExplorerModify = new("m", "explorer: open as CREATE OR ALTER", KeyPattern.OfChar('m'));
    public static readonly KeyBinding ExplorerReferences = new("d", "explorer: find references", KeyPattern.OfChar('d'));
    public static readonly KeyBinding ExplorerNewQuery = new("n", "explorer: new query here", KeyPattern.OfChar('n'));
    public static readonly KeyBinding ExplorerInsert = new("i", "explorer: insert name", KeyPattern.OfChar('i'));
    public static readonly KeyBinding ExplorerUse = new("u", "explorer: USE database", KeyPattern.OfChar('u'));
    public static readonly KeyBinding ExplorerRefresh = new("r", "explorer: refresh", KeyPattern.OfChar('r'));
    public static readonly KeyBinding ExplorerFilter = new("/", "explorer: filter", KeyPattern.OfChar('/'));

    /// <summary>Open the palette.</summary>
    public static readonly KeyBinding Palette = new("ctrl+p", "commands", KeyPattern.WithCtrl(ConsoleKey.P), KeyPattern.Of(ConsoleKey.F1));

    /// <summary>Every command with its name in the settings and its keys, in a new buffer; reachable from the palette and <c>:keys</c>.</summary>
    public static readonly KeyBinding ListKeys = new("", "list every key");

    /// <summary>Quit.</summary>
    public static readonly KeyBinding Quit = new("ctrl+q", "quit", KeyPattern.WithCtrl(ConsoleKey.Q));

    /// <summary>Cut the selection.</summary>
    public static readonly KeyBinding Cut = new("ctrl+x", "cut", KeyPattern.WithCtrl(ConsoleKey.X));

    /// <summary>Select the whole buffer.</summary>
    public static readonly KeyBinding SelectAll = new("ctrl+a", "select all", KeyPattern.WithCtrl(ConsoleKey.A));

    /// <summary>
    /// Undo the last edit. Bound here, not left to the editor's own Ctrl+Z, so it shows in the palette and
    /// help bar; Kiln never binds Ctrl+Z to suspend.
    /// </summary>
    public static readonly KeyBinding Undo = new("ctrl+z", "undo", new KeyPattern(ConsoleKey.Z, Shift: false, Ctrl: true));

    /// <summary>Redo. Ctrl+Shift+Z needs a terminal that reports Shift with Ctrl, such as one speaking the Kitty protocol.</summary>
    public static readonly KeyBinding Redo = new("ctrl+y", "redo", KeyPattern.WithCtrl(ConsoleKey.Y), new KeyPattern(ConsoleKey.Z, Shift: true, Ctrl: true));

    /// <summary>Copy what the focus is on: the editor's selection, the grid's row or the plan's details. Ctrl+C is the running query's first (it cancels).</summary>
    public static readonly KeyBinding Copy = new("ctrl+c", "copy selection", KeyPattern.WithCtrl(ConsoleKey.C));

    /// <summary>The previous result set. The bracket is a letter key, so only while the results have the keys.</summary>
    public static readonly KeyBinding PreviousSet = new("[", "previous result set", KeyPattern.OfChar('['));

    /// <summary>The next result set.</summary>
    public static readonly KeyBinding NextSet = new("]", "next result set", KeyPattern.OfChar(']'));
}