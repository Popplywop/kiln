using ConsoleForge.Core;

namespace Kiln.Keys;

// Bindings of the editor assists: definitions, expanding *, hover. F12 and Alt+F12 are Visual Studio's and VS Code's go to
// definition and peek; the Alt letters are for terminals that do not pass F12 on (and for the palette to show something typeable).
internal static partial class KilnKeys
{
    /// <summary>
    /// Open the definition of the name under the cursor in a new buffer. F12 is the usual key (it is ConsoleForge's inspector only when
    /// <c>CONSOLEFORGE_INSPECT=1</c> is set); Alt+G is the same for a terminal or multiplexer that keeps F12.
    /// </summary>
    public static readonly KeyBinding GoToDefinition = new("F12/alt+g", "go to definition", KeyPattern.Plain(ConsoleKey.F12), KeyPattern.WithAlt(ConsoleKey.G));

    /// <summary>Show the definition of the name under the cursor in a read-only box. Alt+P where a terminal does not pass Alt+F12.</summary>
    public static readonly KeyBinding PeekDefinition = new("alt+F12/alt+p", "peek definition", KeyPattern.WithAlt(ConsoleKey.F12), KeyPattern.WithAlt(ConsoleKey.P));

    /// <summary>What refers to the name under the cursor, and what it uses. Shift+F12 is Visual Studio's and VS Code's; Alt+R for a terminal that keeps it.</summary>
    public static readonly KeyBinding FindReferences = new("shift+F12/alt+r", "find references", new KeyPattern(ConsoleKey.F12, Shift: true, Alt: false, Ctrl: false), KeyPattern.WithAlt(ConsoleKey.R));

    /// <summary>Open the object the References tab's cursor is on.</summary>
    public static readonly KeyBinding OpenReference = new("enter", "references: open the object", KeyPattern.Plain(ConsoleKey.Enter));

    /// <summary>
    /// Replace the <c>*</c> under the cursor with the columns it stands for. Alt+8 (the <c>*</c> key) is the buffer switch's
    /// Alt+1 to Alt+9, so Alt+X ("expand").
    /// </summary>
    public static readonly KeyBinding ExpandStar = new("alt+x", "expand * to columns", KeyPattern.WithAlt(ConsoleKey.X));

    /// <summary>What is known of the name under the cursor, in a small box; Vim's Normal mode has <c>K</c> for it too.</summary>
    public static readonly KeyBinding Hover = new("alt+k", "hover info", KeyPattern.WithAlt(ConsoleKey.K));
}
