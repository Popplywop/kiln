using ConsoleForge.Core;

namespace Kiln.Keys;

// Bindings of the editor's highlights, kept apart from the main list.
internal static partial class KilnKeys
{
    /// <summary>Whether the editor tints the cursor's line, as Vim's <c>cursorline</c>; reachable from the palette and <c>:set</c> only.</summary>
    public static readonly KeyBinding ToggleCursorLine = new("", "toggle cursor line");

    private static void HighlightBindings(KeyMap map) =>
        map.On(ToggleCursorLine, () => new ToggleCursorLineMsg());
}
