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
internal readonly record struct KeyContext(
    Pane Focus, bool Running, bool HasSelection, bool HasRows, bool CanUndo = false, bool CanRedo = false,
    bool Finding = false, bool Replacing = false, VimMode? Vim = null, bool VimBusy = false,
    bool ExplorerShown = false, Explorer.ExplorerKind? Node = null, bool ExplorerFiltering = false,
    bool HasPlan = false, bool OnPlan = false, bool MissingIndex = false, bool ActualPlan = false, bool Completing = false,
    bool ExplorerAvailable = false, bool Errors = false, bool ErrorSelected = false, bool GridFiltered = false, bool OnGrid = false,
    bool Statistics = false, bool HasStats = false, bool Debugging = false, bool NodeOffDatabase = false)
{
    /// <summary>The editor has the keyboard and Vim reads its keys.</summary>
    public bool VimEditing => Vim is not null && Focus == Pane.Editor && !Finding;

    /// <summary>
    /// Vim is in a mode that scrolls and pages (Normal, Visual, Visual line), so Ctrl+F, Ctrl+E and the
    /// rest are its keys. In Insert mode and on the <c>:</c> and <c>/</c> lines Vim has no use for them
    /// and Kiln's find and run keep theirs.
    /// </summary>
    public bool VimPaging => VimEditing && Vim is VimMode.Normal or VimMode.Visual or VimMode.VisualLine;
}

/// <summary>
/// Every key binding of the main screen, in one place. A binding is a value carrying both its keys and
/// its help text, so the keymap, the help bar and the command palette (which is built from the
/// keymap) cannot disagree. <see cref="For"/> returns the map for the current state; keys it does not
/// handle fall through to the focused pane's own editing (typing, arrows, paging).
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
    public static readonly KeyBinding PlanDetailsDown = new("ctrl+d", "plan: scroll details down", KeyPattern.WithCtrl(ConsoleKey.D));

    /// <summary>Scroll the Plan tab's details up.</summary>
    public static readonly KeyBinding PlanDetailsUp = new("ctrl+u", "plan: scroll details up", KeyPattern.WithCtrl(ConsoleKey.U));

    /// <summary>Cancel a running query.</summary>
    public static readonly KeyBinding Cancel = new("esc", "cancel query", KeyPattern.Of(ConsoleKey.Escape), KeyPattern.WithCtrl(ConsoleKey.C));

    // With Vim half-way through something, Esc is Vim's (back to Normal, drop the pending keys) and
    // only Ctrl+C cancels: a query is cancelled by Esc once Vim is idle in Normal mode.
    private static readonly KeyBinding CancelWithCtrlC = new("ctrl+c", "cancel query", KeyPattern.WithCtrl(ConsoleKey.C));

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
    /// Close the buffer. Ctrl+W is a browser's key for it; Vim's own Ctrl+W (the window prefix) has nothing to do
    /// here, since Kiln has no splits.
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

    private static readonly KeyBinding ReplaceCtrlH = new("ctrl+h", "replace", KeyPattern.WithCtrl(ConsoleKey.H));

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

    // Shown in the help bar only: the bar reads these keys itself.
    private static readonly KeyBinding EnterNext = new("enter", "next");
    private static readonly KeyBinding ShiftEnterPrevious = new("shift+enter", "previous");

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

    // Shown in the help bar while the list is open: it reads these keys itself.
    private static readonly KeyBinding PickHelp = new("↑/↓", "choose");
    private static readonly KeyBinding AcceptHelp = new("enter/tab", "accept");
    private static readonly KeyBinding CloseListHelp = new("esc", "close list");

    /// <summary>Save the connection in use as a profile; reachable from the palette only.</summary>
    public static readonly KeyBinding SaveConnection = new("", "save connection as profile");

    /// <summary>Move focus between editor and results.</summary>
    public static readonly KeyBinding SwitchFocus = new("F6", "switch pane", KeyPattern.Of(ConsoleKey.F6));

    /// <summary>
    /// Maximize the focused pane. F9 itself is the debugger's breakpoint and never this, so a key does not change meaning with the
    /// focus; Alt+Z ("zoom") is for terminals that keep Ctrl+F9.
    /// </summary>
    public static readonly KeyBinding Maximize = new("ctrl+F9/alt+z", "maximize pane", KeyPattern.WithCtrl(ConsoleKey.F9), KeyPattern.WithAlt(ConsoleKey.Z));

    /// <summary>Rows the divider moves per press.</summary>
    public const int ResizeStep = 2;

    /// <summary>
    /// Give the editor more rows. Alt+Down is the same: Ctrl+Arrow is taken by the window manager in some
    /// desktop terminals (macOS Mission Control) and Alt+Arrow by some terminal multiplexers, so either may fail.
    /// </summary>
    public static readonly KeyBinding GrowEditor = new("ctrl+↓", "taller editor", KeyPattern.WithCtrl(ConsoleKey.DownArrow), KeyPattern.WithAlt(ConsoleKey.DownArrow));

    /// <summary>Give the results more rows; Alt+Up is the same.</summary>
    public static readonly KeyBinding ShrinkEditor = new("ctrl+↑", "taller results", KeyPattern.WithCtrl(ConsoleKey.UpArrow), KeyPattern.WithAlt(ConsoleKey.UpArrow));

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

    /// <summary>Narrow the explorer, with it focused. Alt+Arrow is the same, for terminals that swallow Ctrl+Arrow.</summary>
    public static readonly KeyBinding NarrowExplorer = new("ctrl+←", "explorer: narrower", KeyPattern.WithCtrl(ConsoleKey.LeftArrow), KeyPattern.WithAlt(ConsoleKey.LeftArrow));

    /// <summary>Widen the explorer, with it focused.</summary>
    public static readonly KeyBinding WidenExplorer = new("ctrl+→", "explorer: wider", KeyPattern.WithCtrl(ConsoleKey.RightArrow), KeyPattern.WithAlt(ConsoleKey.RightArrow));

    // The explorer's one-letter keys: no chord, so each is only the letter while it is focused. They are
    // also in the palette (under "explorer:") for when it is not.
    private static readonly KeyBinding ExplorerSelect = new("s", "explorer: SELECT TOP 1000", KeyPattern.OfChar('s'));
    private static readonly KeyBinding ExplorerSelectRun = new("S", "explorer: SELECT TOP 1000 and run", KeyPattern.OfChar('S'));
    private static readonly KeyBinding ExplorerScript = new("c", "explorer: script CREATE", KeyPattern.OfChar('c'));
    private static readonly KeyBinding ExplorerModify = new("m", "explorer: open as CREATE OR ALTER", KeyPattern.OfChar('m'));
    private static readonly KeyBinding ExplorerNewQuery = new("n", "explorer: new query here", KeyPattern.OfChar('n'));
    private static readonly KeyBinding ExplorerInsert = new("i", "explorer: insert name", KeyPattern.OfChar('i'));
    private static readonly KeyBinding ExplorerUse = new("u", "explorer: USE database", KeyPattern.OfChar('u'));
    private static readonly KeyBinding ExplorerRefresh = new("r", "explorer: refresh", KeyPattern.OfChar('r'));
    private static readonly KeyBinding ExplorerFilter = new("/", "explorer: filter", KeyPattern.OfChar('/'));

    private static bool CanName(ExplorerKind? node) => node is ExplorerKind.Database or ExplorerKind.Table or ExplorerKind.View or ExplorerKind.Procedure
        or ExplorerKind.Function or ExplorerKind.Column or ExplorerKind.Index or ExplorerKind.Parameter or ExplorerKind.Trigger
        or ExplorerKind.LinkedServer or ExplorerKind.LinkedDatabase or ExplorerKind.LinkedTable or ExplorerKind.LinkedView;

    private static bool CanSelect(ExplorerKind? node) => node is ExplorerKind.Table or ExplorerKind.View or ExplorerKind.LinkedTable or ExplorerKind.LinkedView;

    private static bool CanScript(ExplorerKind? node) => node is ExplorerKind.Table || CanModify(node);

    // A table's definition is a CREATE TABLE, which there is no altering with.
    private static bool CanModify(ExplorerKind? node) => node is ExplorerKind.View or ExplorerKind.Procedure or ExplorerKind.Function or ExplorerKind.Trigger;

    // Everything below the databases belongs to one; the server, its folders and what is on a linked server do not.
    private static bool CanUse(KeyContext c) => c.Node is not null and not (ExplorerKind.Server or ExplorerKind.Databases) && !c.NodeOffDatabase;

    // An explorer action: in the palette whenever the explorer is on screen and the node allows it, and
    // on its letter only while the explorer has the keys.
    private static KeyBinding InExplorer(KeyBinding b, KeyContext c, bool allowed)
    {
        var keys = c.Focus == Pane.Explorer && !c.ExplorerFiltering;
        return b with { Enabled = c.ExplorerShown && allowed, Patterns = keys ? b.Patterns : [], HelpKey = keys ? b.HelpKey : "" };
    }

    /// <summary>Open the palette.</summary>
    public static readonly KeyBinding Palette = new("ctrl+p", "commands", KeyPattern.WithCtrl(ConsoleKey.P), KeyPattern.Of(ConsoleKey.F1));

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

    private static KeyBinding Copy(Pane focus, bool onPlan = false) => focus == Pane.Results
        ? new KeyBinding("ctrl+c", onPlan ? "copy details" : "copy row", KeyPattern.WithCtrl(ConsoleKey.C))
        : new KeyBinding("ctrl+c", "copy selection", KeyPattern.WithCtrl(ConsoleKey.C));

    private static KeyBinding PreviousSet(Pane focus) => focus == Pane.Results
        ? new KeyBinding("[", "previous result set", KeyPattern.OfChar('['), KeyPattern.WithAlt(ConsoleKey.LeftArrow))
        : new KeyBinding("alt+←", "previous result set", KeyPattern.WithAlt(ConsoleKey.LeftArrow));

    private static KeyBinding NextSet(Pane focus) => focus == Pane.Results
        ? new KeyBinding("]", "next result set", KeyPattern.OfChar(']'), KeyPattern.WithAlt(ConsoleKey.RightArrow))
        : new KeyBinding("alt+→", "next result set", KeyPattern.WithAlt(ConsoleKey.RightArrow));

    /// <summary>The keymap for <paramref name="c"/>, listing everything the palette offers.</summary>
    public static KeyMap For(KeyContext c)
    {
        // The debugger's keys come first: F5 and Shift+F5 have another meaning further down (run).
        var map = DebugBindings(new KeyMap(), c)
            // Cancel is disabled when idle, so Ctrl+C then reaches Copy.
            .On((c.VimEditing && c.VimBusy ? CancelWithCtrlC : Cancel) with { Enabled = c.Running }, () => new CancelRunMsg())
            // Ctrl+E is Vim's scroll-by-line in Normal and Visual mode; F5 and :run still run.
            .On(c.VimPaging ? Run with { Patterns = [KeyPattern.Of(ConsoleKey.F5)] } : Run, () => new RunScriptMsg())
            .On(RunStatement, () => new RunStatementMsg())
            .On(EstimatedPlan with { Enabled = !c.Running }, () => new EstimatedPlanMsg())
            .On(EstimatedStatementPlan with { Enabled = !c.Running }, () => new EstimatedStatementPlanMsg())
            .On(ToggleActualPlan(c.ActualPlan), () => new ToggleActualPlanMsg())
            .On(ShowPlan with { Enabled = c.HasPlan }, () => new ShowPlanMsg())
            .On(CopyPlanXml with { Enabled = c.HasPlan }, () => new CopyPlanXmlMsg())
            .On(SavePlan with { Enabled = c.HasPlan }, () => new SavePlanMsg())
            .On(PlanDetailsDown with { Enabled = c.Focus == Pane.Results && c.OnPlan }, () => new ScrollPlanDetailsMsg(1))
            .On(PlanDetailsUp with { Enabled = c.Focus == Pane.Results && c.OnPlan }, () => new ScrollPlanDetailsMsg(-1))
            .On(MissingIndexScript with
            {
                Enabled = c.MissingIndex,
                // A bare letter only while the tab has the keys; elsewhere it is a palette entry.
                Patterns = c.Focus == Pane.Results && c.OnPlan ? MissingIndexScript.Patterns : [],
                HelpKey = c.Focus == Pane.Results && c.OnPlan ? "m" : "",
            }, () => new MissingIndexMsg())
            // Registered ahead of Find: that one is Ctrl+F with Alt a wildcard, which F4 and Shift+Alt+F are not, but
            // keeping the formatter first means no later pattern can shadow it.
            .On(Format with { Enabled = c.Focus == Pane.Editor && !c.Finding, HelpDescription = c.HasSelection ? "format selection" : "format document" }, () => new FormatMsg())
            .On(FormatDocument with { Enabled = c.Focus == Pane.Editor && c.HasSelection && !c.Finding }, () => new FormatDocumentMsg())
            .On(Save, () => new SaveMsg())
            .On(SaveConnection, () => new SaveConnectionMsg())
            .On(OpenFile, () => new OpenFileMsg())
            .On(NewBuffer, () => new NewBufferMsg())
            .On(CloseBuffer, () => new CloseBufferMsg())
            .On(NextBuffer, () => new MoveBufferMsg(1))
            .On(PreviousBuffer, () => new MoveBufferMsg(-1))
            .On(Buffers, () => new BuffersMsg())
            .On(SwitchFocus, () => new SwitchFocusMsg())
            .On(c.VimPaging ? ToggleExplorer with { Patterns = [KeyPattern.Of(ConsoleKey.F2)], HelpKey = "F2" } : ToggleExplorer, () => new ToggleExplorerMsg())
            .On(NarrowExplorer with { Enabled = c.Focus == Pane.Explorer }, () => new ResizeExplorerMsg(-ExplorerResizeStep))
            .On(WidenExplorer with { Enabled = c.Focus == Pane.Explorer }, () => new ResizeExplorerMsg(ExplorerResizeStep))
            .On(InExplorer(ExplorerSelect, c, CanSelect(c.Node)), () => new ExplorerSelectMsg(false))
            .On(InExplorer(ExplorerSelectRun, c, CanSelect(c.Node)), () => new ExplorerSelectMsg(true))
            .On(InExplorer(ExplorerScript, c, CanScript(c.Node)), () => new ExplorerScriptMsg())
            .On(InExplorer(ExplorerModify, c, CanModify(c.Node)), () => new ExplorerModifyMsg())
            .On(InExplorer(ExplorerNewQuery, c, c.Node is not null), () => new ExplorerNewQueryMsg())
            .On(InExplorer(ExplorerInsert, c, CanName(c.Node)), () => new ExplorerInsertNameMsg())
            .On(InExplorer(ExplorerUse, c, CanUse(c)), () => new ExplorerUseMsg())
            .On(InExplorer(ExplorerRefresh, c, c.Node is not null), () => new ExplorerRefreshMsg())
            .On(InExplorer(ExplorerFilter, c, true), () => new ExplorerFilterMsg())
            .On(Maximize with { Enabled = c.Focus != Pane.Explorer }, () => new ToggleMaximizeMsg())
            .On(GrowEditor, () => new ResizeSplitMsg(ResizeStep))
            .On(ShrinkEditor, () => new ResizeSplitMsg(-ResizeStep))
            .On(ResetSplit, () => new ResetSplitMsg())
            .On(ToggleTab, () => new ToggleResultsTabMsg())
            // Alt+Left and Right size the explorer while it has the keys.
            .On(PreviousSet(c.Focus) with { Enabled = c.Focus != Pane.Explorer }, () => new MoveResultSetMsg(-1))
            .On(NextSet(c.Focus) with { Enabled = c.Focus != Pane.Explorer }, () => new MoveResultSetMsg(1))
            .On(Copy(c.Focus, c.OnPlan) with { Enabled = c.Focus switch { Pane.Editor => c.HasSelection && !c.Finding, Pane.Results => c.HasRows, _ => false } }, () => new CopyMsg())
            .On(Cut with { Enabled = c.Focus == Pane.Editor && c.HasSelection && !c.Finding }, () => new CutMsg())
            // Vim has its own undo (u, Ctrl+R) and no select-all; its keys are the editor's while it is on.
            .On(Undo with { Enabled = c.Focus == Pane.Editor && c.CanUndo && c.Vim is null }, () => new UndoMsg())
            .On(Redo with { Enabled = c.Focus == Pane.Editor && c.CanRedo && c.Vim is null }, () => new RedoMsg())
            .On(SelectAll with { Enabled = c.Focus == Pane.Editor && !c.Finding && c.Vim is null }, () => new SelectAllMsg())
            // Ctrl+F is Vim's page-down in Normal and Visual mode; the palette and F3 open the bar there.
            .On(c.VimPaging ? Find with { Patterns = [], HelpKey = "" } : Find, () => new FindMsg())
            // Ctrl+R is Vim's redo outside Insert mode, so replace keeps only Ctrl+H there.
            .On(c.VimEditing && c.Vim != VimMode.Insert ? ReplaceCtrlH : Replace, () => new ReplaceMsg())
            .On(FindNext, () => new FindNextMsg())
            .On(FindPrevious, () => new FindPreviousMsg())
            .On(MatchCase with { Enabled = c.Finding }, () => new ToggleMatchCaseMsg())
            .On(WholeWord with { Enabled = c.Finding }, () => new ToggleWholeWordMsg())
            .On(ReplaceAll with { Enabled = c.Finding && c.Replacing }, () => new ReplaceAllMsg())
            .On(ReplaceOne with { Enabled = c.Finding && c.Replacing }, () => new ReplaceOneMsg())
            .On(CloseFind with { Enabled = c.Finding }, () => new CloseFindMsg())
            // Insert mode only with Vim: elsewhere in Vim these keys are not typing.
            .On(Complete with { Enabled = c.Focus == Pane.Editor && !c.Finding && (c.Vim is null || c.Vim == VimMode.Insert) }, () => new CompleteMsg())
            .On(RefreshSchema, () => new RefreshSchemaMsg())
            .On(ToggleAutocomplete, () => new ToggleAutocompleteMsg())
            .On(ToggleVim, () => new ToggleVimMsg())
            .On(ToggleVimClipboard, () => new ToggleVimClipboardMsg())
            .On(Palette, () => new OpenPaletteMsg())
            .On(Quit, () => new QuitRequestedMsg());

        ExtraBindings(map, c);
        WorkflowBindings(map, c);
        LimitBindings(map);
        SnippetBindings(map, c);
        DiagnosticsBindings(map, c);
        AssistBindings(map, c);
        HighlightBindings(map);
        SettingsBindings(map);

        // Alt+1 to Alt+9: the buffer at that position. Unlisted, like the other families of keys.
        for (var i = 0; i < 9; i++)
        {
            var index = i;
            map.On(new KeyPattern(ConsoleKey.D1 + i, Shift: false, Alt: true, Ctrl: false), () => new SwitchBufferMsg(index));
        }

        // Unlisted: in the grid Tab is the way back to the editor; in the editor it indents.
        if (c.Focus is Pane.Results or Pane.Explorer)
        {
            map.On(KeyPattern.Plain(ConsoleKey.Tab), () => new FocusPaneMsg(Pane.Editor));
            map.On(KeyPattern.WithShift(ConsoleKey.Tab), () => new FocusPaneMsg(Pane.Editor));
        }
        return map;
    }

    /// <summary>The short list the help bar shows: what is useful right now, most important first, in few words.</summary>
    public static IReadOnlyList<KeyBinding> Help(KeyContext c)
    {
        var results = c.Focus == Pane.Results;
        // The bar reads its own keys, so while it is open the help bar lists those.
        if (c.Finding && !results)
        {
            return
            [
                EnterNext, ShiftEnterPrevious,
                MatchCase with { HelpDescription = "case" }, WholeWord with { HelpDescription = "word" },
                .. c.Replacing ? [ReplaceAll with { HelpDescription = "all" }] : Array.Empty<KeyBinding>(),
                CloseFind with { HelpDescription = "close" },
            ];
        }
        if (c.Completing && !results) return [PickHelp, AcceptHelp, CloseListHelp];
        if (c.Debugging) return DebugHelp(c);
        if (c.VimEditing) return VimHelp(c);
        if (c.Focus == Pane.Explorer) return ExplorerHelp(c);
        return
        [
            .. new[] { Cancel with { Enabled = c.Running, HelpDescription = "cancel" } }.Where(b => b.Enabled),
            .. GridHelp(c),
            .. new[]
            {
                Run with { HelpDescription = "run" },
                RunStatement with { HelpDescription = "run statement" },
                Save,
                Undo with { Enabled = c.Focus == Pane.Editor && c.CanUndo, HelpDescription = "undo" },
                SwitchFocus with { HelpDescription = "pane" },
                ExplorerToggleHelp(c),
                MissingIndexScript with { Enabled = results && c.OnPlan && c.MissingIndex, HelpDescription = "index script" },
                JumpToError with { Enabled = results && c.ErrorSelected, HelpDescription = "go to line" },
                NextError with { Enabled = c.Errors && !results, HelpDescription = "next error" },
                results ? ToggleTab with { HelpDescription = c.OnPlan ? "tab" : "messages" } : Maximize with { HelpKey = "ctrl+F9", HelpDescription = "maximize" },
                results ? PreviousSet(c.Focus) with { HelpKey = "[ ]", HelpDescription = "set" } : Palette,
                results ? Palette : Quit,
                Quit,
            }.Where(b => b.Enabled).Distinct(),
        ];
    }

    // The explorer's key is in the palette, but a user who never opened the palette would not know the pane is there to
    // be shown: so the help bar says it wherever the window has room for the pane. F2, since Ctrl+B is Vim's page-up.
    private static KeyBinding ExplorerToggleHelp(KeyContext c) =>
        ToggleExplorer with { Enabled = c.ExplorerAvailable, HelpKey = "F2", HelpDescription = c.ExplorerShown ? "hide explorer" : "explorer" };

    private static IReadOnlyList<KeyBinding> ExplorerHelp(KeyContext c)
    {
        return
        [
            .. new[]
            {
                Cancel with { Enabled = c.Running, HelpDescription = "cancel" },
                InExplorer(ExplorerSelect, c, CanSelect(c.Node)) with { HelpDescription = "select" },
                InExplorer(ExplorerSelectRun, c, CanSelect(c.Node)) with { HelpDescription = "select + run" },
                InExplorer(ExplorerScript, c, CanScript(c.Node)) with { HelpDescription = "script" },
                InExplorer(ExplorerModify, c, CanModify(c.Node)) with { HelpDescription = "modify" },
                InExplorer(ExplorerNewQuery, c, c.Node is not null) with { HelpDescription = "new query" },
                InExplorer(ExplorerInsert, c, CanName(c.Node)) with { HelpDescription = "insert name" },
                InExplorer(ExplorerUse, c, CanUse(c)) with { HelpDescription = "use" },
                InExplorer(ExplorerRefresh, c, c.Node is not null) with { HelpDescription = "refresh" },
                InExplorer(ExplorerFilter, c, true) with { HelpDescription = "filter" },
                SwitchFocus with { HelpDescription = "pane" },
                Quit,
            }.Where(b => b.Enabled),
        ];
    }

    // What a Vim mode reads, in few words. The Vim keys are not Kiln bindings (VimState reads them), so
    // these are help text only.
    private static readonly KeyBinding VimInsert = new("i", "insert");
    private static readonly KeyBinding VimCommand = new(":", "command");
    private static readonly KeyBinding VimSearch = new("/", "search");
    private static readonly KeyBinding VimUndo = new("u", "undo");
    private static readonly KeyBinding VimNormal = new("esc", "normal");
    private static readonly KeyBinding VimDelete = new("d", "delete");
    private static readonly KeyBinding VimYank = new("y", "yank");

    private static IReadOnlyList<KeyBinding> VimHelp(KeyContext c)
    {
        var cancel = (c.VimBusy ? CancelWithCtrlC : Cancel) with { Enabled = c.Running, HelpDescription = "cancel" };
        KeyBinding[] mode = c.Vim switch
        {
            VimMode.Insert => [VimNormal],
            VimMode.Visual or VimMode.VisualLine => [VimNormal, VimDelete, VimYank],
            // The `:` line itself is drawn in place of the help bar, so this is not shown for it.
            VimMode.CommandLine or VimMode.Search => [VimNormal],
            _ => [VimInsert, VimCommand, VimSearch, VimUndo],
        };
        return
        [
            .. new[] { cancel }.Where(b => b.Enabled),
            .. mode,
            Run with { HelpDescription = "run" }, Save, SwitchFocus with { HelpDescription = "pane" },
            .. new[] { ExplorerToggleHelp(c) }.Where(b => b.Enabled),
            Palette, Quit,
        ];
    }
}
