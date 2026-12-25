using ConsoleForge.Core;

using Kiln.Data.Debugging;
using Kiln.Debugging;

namespace Kiln.Keys;

// The debugger's keys are Visual Studio's and SSMS's, each with an Alt+letter twin: terminals take F10 (GNOME's menu),
// F11 (full screen) and Alt+F5 (GNOME's unmaximize) before Kiln sees them. They are registered ahead of everything
// else, because F5 and Shift+F5 mean something else (run) when they are not the debugger's.
internal static partial class KilnKeys
{
    /// <summary>Start debugging the script or the selection.</summary>
    public static readonly KeyBinding StartDebugging = new("alt+F5/alt+d", "debug script or selection",
        KeyPattern.WithAlt(ConsoleKey.F5), KeyPattern.WithAlt(ConsoleKey.D));

    /// <summary>Start debugging in a transaction that can be rolled back at the end.</summary>
    public static readonly KeyBinding StartDebuggingWithRollback = new("", "debug with rollback (dry run)");

    /// <summary>Toggle a breakpoint on the cursor's line, while the editor has the keys; in the other panes F9 does nothing. Plain F9 only: Shift+F9 is a watch, Ctrl+F9 maximizes.</summary>
    public static readonly KeyBinding ToggleBreakpoint = new("F9", "toggle breakpoint", KeyPattern.Plain(ConsoleKey.F9));

    /// <summary>Run the current statement and stop at the next one.</summary>
    public static readonly KeyBinding StepOver = new("F10/alt+n", "debug: step over",
        KeyPattern.Plain(ConsoleKey.F10), KeyPattern.WithAlt(ConsoleKey.N));

    /// <summary>Step into the procedure or scalar function the statement calls; otherwise the same as step over.</summary>
    public static readonly KeyBinding StepInto = new("F11/alt+i", "debug: step into",
        KeyPattern.Plain(ConsoleKey.F11), KeyPattern.WithAlt(ConsoleKey.I));

    /// <summary>Run to the end of the procedure or function and pause in its caller; in the script, run to the end.</summary>
    public static readonly KeyBinding StepOut = new("shift+F11/alt+o", "debug: step out",
        new KeyPattern(ConsoleKey.F11, Shift: true, Alt: false, Ctrl: false), KeyPattern.WithAlt(ConsoleKey.O));

    /// <summary>Run to the next breakpoint or the end.</summary>
    public static readonly KeyBinding Continue = new("F5", "debug: continue", new KeyPattern(ConsoleKey.F5, Shift: false, Alt: false));

    /// <summary>Stop debugging; asks whether to commit or roll back when a transaction is open.</summary>
    public static readonly KeyBinding StopDebugging = new("shift+F5", "debug: stop", new KeyPattern(ConsoleKey.F5, Shift: true, Alt: false, Ctrl: false));

    /// <summary>Add a watch expression.</summary>
    public static readonly KeyBinding AddWatch = new("shift+F9", "debug: add watch…", new KeyPattern(ConsoleKey.F9, Shift: true, Alt: false, Ctrl: false));

    /// <summary>Remove every breakpoint.</summary>
    public static readonly KeyBinding ClearBreakpoints = new("", "debug: clear all breakpoints");

    /// <summary>Bring up the Call stack tab.</summary>
    public static readonly KeyBinding ShowCallStack = new("", "debug: call stack");

    /// <summary>Remove every watch.</summary>
    public static readonly KeyBinding ClearWatches = new("", "debug: clear all watches");

    private static KeyMap DebugBindings(KeyMap map, KeyContext c)
    {
        return map
            .On(c.Debugging ? Continue : Continue with { Patterns = [] }, () => new DebugGoMsg(DebugMode.Continue))
            .On(StopDebugging with { Enabled = c.Debugging }, () => new StopDebugMsg())
            .On(StartDebugging with { Enabled = !c.Debugging }, () => new StartDebugMsg())
            .On(StartDebuggingWithRollback with { Enabled = !c.Debugging }, () => new StartDebugMsg(Rollback: true))
            .On(StepOver, () => new DebugGoMsg(DebugMode.StepOver))
            .On(StepInto, () => new DebugGoMsg(DebugMode.StepInto))
            .On(StepOut with { Enabled = c.Debugging }, () => new DebugGoMsg(DebugMode.StepOut))
            // The line it marks is the editor's, so elsewhere it has no key; the palette still has the command.
            .On(c.Focus == Pane.Editor ? ToggleBreakpoint : ToggleBreakpoint with { Patterns = [] }, () => new ToggleBreakpointMsg())
            .On(AddWatch, () => new AddWatchMsg())
            .On(ClearBreakpoints, () => new ClearBreakpointsMsg())
            .On(ShowCallStack with { Enabled = c.Debugging }, () => new ShowCallStackMsg())
            .On(ClearWatches, () => new RemoveWatchMsg(null));
    }

    // While debugging the help bar is the debugger's: these are the keys that matter, and the editor is read-only.
    private static IReadOnlyList<KeyBinding> DebugHelp(KeyContext c) =>
    [
        Continue with { HelpDescription = "continue" },
        StepOver with { HelpKey = "F10", HelpDescription = "step" },
        StepInto with { HelpKey = "F11", HelpDescription = "into" },
        StepOut with { HelpKey = "shift+F11", HelpDescription = "out" },
        StopDebugging with { HelpDescription = "stop" },
        ToggleBreakpoint with { Enabled = c.Focus == Pane.Editor, HelpDescription = "breakpoint" },
        AddWatch with { HelpDescription = "watch" },
        Cancel with { Enabled = c.Running, HelpDescription = "cancel step" },
        SwitchFocus with { HelpDescription = "pane" },
        ToggleTab with { HelpDescription = "tab" },
    ];
}
