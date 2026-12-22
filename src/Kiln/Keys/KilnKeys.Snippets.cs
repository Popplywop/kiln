using ConsoleForge.Core;

namespace Kiln.Keys;

// Bindings of the snippet feature, kept apart from the main list. Tab and Shift+Tab move between a snippet's stops but are
// not bindings: they are the editor's own keys, read by the model while a snippet is being filled in.
internal static partial class KilnKeys
{
    /// <summary>Pick a snippet to insert at the cursor; reachable from the palette (and <c>:snippet</c>), since typing its name and Tab does the same.</summary>
    public static readonly KeyBinding InsertSnippet = new("", "insert snippet…");

    private static void SnippetBindings(KeyMap map, KeyContext c) =>
        map.On(InsertSnippet with { Enabled = c.Focus == Pane.Editor && !c.Finding }, () => new OpenSnippetsMsg());
}
