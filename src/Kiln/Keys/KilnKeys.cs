using ConsoleForge.Core;

namespace Kiln.Keys;

/// <summary>The two panes of the main screen.</summary>
internal enum Pane
{
    /// <summary>The script editor.</summary>
    Editor,

    /// <summary>Result grids and messages.</summary>
    Results,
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
internal readonly record struct KeyContext(
    Pane Focus, bool Running, bool HasSelection, bool HasRows, bool CanUndo = false, bool CanRedo = false,
    bool Finding = false, bool Replacing = false, VimMode? Vim = null, bool VimBusy = false)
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
internal static class KilnKeys
{
    /// <summary>Run the selection, or the whole script.</summary>
    public static readonly KeyBinding Run = new("F5", "run script or selection", KeyPattern.Of(ConsoleKey.F5), KeyPattern.WithCtrl(ConsoleKey.E));

    /// <summary>Run the statement under the cursor. Ctrl+Enter needs a terminal with the Kitty keyboard protocol; F8 works everywhere.</summary>
    public static readonly KeyBinding RunStatement = new("F8", "run statement", KeyPattern.Of(ConsoleKey.F8), KeyPattern.WithCtrl(ConsoleKey.Enter));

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

    /// <summary>Start an empty buffer.</summary>
    public static readonly KeyBinding NewFile = new("ctrl+n", "new file", KeyPattern.WithCtrl(ConsoleKey.N));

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

    /// <summary>Save the connection in use as a profile; reachable from the palette only.</summary>
    public static readonly KeyBinding SaveConnection = new("", "save connection as profile");

    /// <summary>Move focus between editor and results.</summary>
    public static readonly KeyBinding SwitchFocus = new("F6", "switch pane", KeyPattern.Of(ConsoleKey.F6));

    /// <summary>Maximize the focused pane.</summary>
    public static readonly KeyBinding Maximize = new("F9", "maximize pane", KeyPattern.Of(ConsoleKey.F9));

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

    private static KeyBinding Copy(Pane focus) => focus == Pane.Editor
        ? new KeyBinding("ctrl+c", "copy selection", KeyPattern.WithCtrl(ConsoleKey.C))
        : new KeyBinding("ctrl+c", "copy row", KeyPattern.WithCtrl(ConsoleKey.C));

    private static KeyBinding PreviousSet(Pane focus) => focus == Pane.Results
        ? new KeyBinding("[", "previous result set", KeyPattern.OfChar('['), KeyPattern.WithAlt(ConsoleKey.LeftArrow))
        : new KeyBinding("alt+←", "previous result set", KeyPattern.WithAlt(ConsoleKey.LeftArrow));

    private static KeyBinding NextSet(Pane focus) => focus == Pane.Results
        ? new KeyBinding("]", "next result set", KeyPattern.OfChar(']'), KeyPattern.WithAlt(ConsoleKey.RightArrow))
        : new KeyBinding("alt+→", "next result set", KeyPattern.WithAlt(ConsoleKey.RightArrow));

    /// <summary>The keymap for <paramref name="c"/>, listing everything the palette offers.</summary>
    public static KeyMap For(KeyContext c)
    {
        var map = new KeyMap()
            // Cancel is disabled when idle, so Ctrl+C then reaches Copy.
            .On((c.VimEditing && c.VimBusy ? CancelWithCtrlC : Cancel) with { Enabled = c.Running }, () => new CancelRunMsg())
            // Ctrl+E is Vim's scroll-by-line in Normal and Visual mode; F5 and :run still run.
            .On(c.VimPaging ? Run with { Patterns = [KeyPattern.Of(ConsoleKey.F5)] } : Run, () => new RunScriptMsg())
            .On(RunStatement, () => new RunStatementMsg())
            // Registered ahead of Find: that one is Ctrl+F with Alt a wildcard, which F4 and Shift+Alt+F are not, but
            // keeping the formatter first means no later pattern can shadow it.
            .On(Format with { Enabled = c.Focus == Pane.Editor && !c.Finding, HelpDescription = c.HasSelection ? "format selection" : "format document" }, () => new FormatMsg())
            .On(FormatDocument with { Enabled = c.Focus == Pane.Editor && c.HasSelection && !c.Finding }, () => new FormatDocumentMsg())
            .On(Save, () => new SaveMsg())
            .On(SaveConnection, () => new SaveConnectionMsg())
            .On(OpenFile, () => new OpenFileMsg())
            .On(NewFile, () => new NewFileMsg())
            .On(SwitchFocus, () => new SwitchFocusMsg())
            .On(Maximize, () => new ToggleMaximizeMsg())
            .On(GrowEditor, () => new ResizeSplitMsg(ResizeStep))
            .On(ShrinkEditor, () => new ResizeSplitMsg(-ResizeStep))
            .On(ResetSplit, () => new ResetSplitMsg())
            .On(ToggleTab, () => new ToggleResultsTabMsg())
            .On(PreviousSet(c.Focus), () => new MoveResultSetMsg(-1))
            .On(NextSet(c.Focus), () => new MoveResultSetMsg(1))
            .On(Copy(c.Focus) with { Enabled = c.Focus == Pane.Editor ? c.HasSelection && !c.Finding : c.HasRows }, () => new CopyMsg())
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
            .On(ToggleVim, () => new ToggleVimMsg())
            .On(ToggleVimClipboard, () => new ToggleVimClipboardMsg())
            .On(Palette, () => new OpenPaletteMsg())
            .On(Quit, () => new QuitRequestedMsg());

        // Unlisted: in the grid Tab is the way back to the editor; in the editor it indents.
        if (c.Focus == Pane.Results)
        {
            map.On(KeyPattern.Plain(ConsoleKey.Tab), () => new SwitchFocusMsg());
            map.On(KeyPattern.WithShift(ConsoleKey.Tab), () => new SwitchFocusMsg());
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
        if (c.VimEditing) return VimHelp(c);
        return
        [
            .. new[]
            {
                Cancel with { Enabled = c.Running, HelpDescription = "cancel" },
                Run with { HelpDescription = "run" },
                RunStatement with { HelpDescription = "run statement" },
                Save,
                Undo with { Enabled = c.Focus == Pane.Editor && c.CanUndo, HelpDescription = "undo" },
                SwitchFocus with { HelpDescription = "pane" },
                results ? ToggleTab with { HelpDescription = "messages" } : Maximize with { HelpDescription = "maximize" },
                results ? PreviousSet(c.Focus) with { HelpKey = "[ ]", HelpDescription = "set" } : Palette,
                results ? Palette : Quit,
                Quit,
            }.Where(b => b.Enabled).Distinct(),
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
            Run with { HelpDescription = "run" }, Save, SwitchFocus with { HelpDescription = "pane" }, Palette, Quit,
        ];
    }
}
