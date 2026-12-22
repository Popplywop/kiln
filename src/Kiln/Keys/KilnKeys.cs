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
internal readonly record struct KeyContext(Pane Focus, bool Running, bool HasSelection, bool HasRows, bool CanUndo = false, bool CanRedo = false);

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

    /// <summary>Save the buffer.</summary>
    public static readonly KeyBinding Save = new("ctrl+s", "save", KeyPattern.WithCtrl(ConsoleKey.S));

    /// <summary>Open a file.</summary>
    public static readonly KeyBinding OpenFile = new("ctrl+o", "open file", KeyPattern.WithCtrl(ConsoleKey.O));

    /// <summary>Start an empty buffer.</summary>
    public static readonly KeyBinding NewFile = new("ctrl+n", "new file", KeyPattern.WithCtrl(ConsoleKey.N));

    /// <summary>Move focus between editor and results.</summary>
    public static readonly KeyBinding SwitchFocus = new("F6", "switch pane", KeyPattern.Of(ConsoleKey.F6));

    /// <summary>Maximize the focused pane.</summary>
    public static readonly KeyBinding Maximize = new("F9", "maximize pane", KeyPattern.Of(ConsoleKey.F9));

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
            .On(Cancel with { Enabled = c.Running }, () => new CancelRunMsg())
            .On(Run, () => new RunScriptMsg())
            .On(RunStatement, () => new RunStatementMsg())
            .On(Save, () => new SaveMsg())
            .On(OpenFile, () => new OpenFileMsg())
            .On(NewFile, () => new NewFileMsg())
            .On(SwitchFocus, () => new SwitchFocusMsg())
            .On(Maximize, () => new ToggleMaximizeMsg())
            .On(ToggleTab, () => new ToggleResultsTabMsg())
            .On(PreviousSet(c.Focus), () => new MoveResultSetMsg(-1))
            .On(NextSet(c.Focus), () => new MoveResultSetMsg(1))
            .On(Copy(c.Focus) with { Enabled = c.Focus == Pane.Editor ? c.HasSelection : c.HasRows }, () => new CopyMsg())
            .On(Cut with { Enabled = c.Focus == Pane.Editor && c.HasSelection }, () => new CutMsg())
            .On(Undo with { Enabled = c.Focus == Pane.Editor && c.CanUndo }, () => new UndoMsg())
            .On(Redo with { Enabled = c.Focus == Pane.Editor && c.CanRedo }, () => new RedoMsg())
            .On(SelectAll with { Enabled = c.Focus == Pane.Editor }, () => new SelectAllMsg())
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
}
