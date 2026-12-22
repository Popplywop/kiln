using ConsoleForge.Core;

namespace Kiln.Keys;

// Bindings of the error-jumping and session features, kept apart from the main list.
internal static partial class KilnKeys
{
    /// <summary>
    /// Go to the script line an error in the Messages tab points at. Enter does it with the Messages tab focused and its
    /// cursor on an error; from anywhere else it is the palette's command and goes to the next error.
    /// </summary>
    public static readonly KeyBinding JumpToError = new("enter", "go to error", KeyPattern.Plain(ConsoleKey.Enter));

    /// <summary>
    /// The next error of the last run in the editor, wrapping, as Vim's <c>:cn</c>. Alt+. and Alt+, are free in every
    /// terminal that sends Alt as an escape prefix, and Vim has no Alt keys; F8 is run statement and F4 is format.
    /// </summary>
    public static readonly KeyBinding NextError = new("alt+.", "next error", KeyPattern.WithAlt(ConsoleKey.OemPeriod));

    /// <summary>The previous error of the last run in the editor, as Vim's <c>:cp</c>.</summary>
    public static readonly KeyBinding PreviousError = new("alt+,", "previous error", KeyPattern.WithAlt(ConsoleKey.OemComma));

    /// <summary>Whether the open buffers and their unsaved text are written for the next launch; reachable from the palette only.</summary>
    public static readonly KeyBinding ToggleRestoreSession = new("", "toggle session restore");

    private static void WorkflowBindings(KeyMap map, KeyContext c)
    {
        // Enter only goes to an error while the Messages tab has the keys and its cursor is on one; the palette
        // entry (no keys) is there whenever the run left an error to go to.
        map.On(JumpToError with { Enabled = c.Errors, Patterns = c.ErrorSelected ? JumpToError.Patterns : [], HelpKey = c.ErrorSelected ? "enter" : "" }, () => new JumpToErrorMsg());
        map.On(NextError with { Enabled = c.Errors && !c.Finding }, () => new StepErrorMsg(1));
        map.On(PreviousError with { Enabled = c.Errors && !c.Finding }, () => new StepErrorMsg(-1));
        map.On(ToggleRestoreSession, () => new ToggleRestoreSessionMsg());
    }
}
