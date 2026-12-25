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
}
