using ConsoleForge.Core;

namespace Kiln.Keys;

// Bindings of the features added after the first release, kept apart from the main list.
internal static partial class KilnKeys
{
    /// <summary>
    /// Open the query history. Ctrl+Shift+H cannot be told from Ctrl+H (Backspace) in most terminals, so
    /// Alt+H, which nothing else uses; Vim has no Alt keys.
    /// </summary>
    public static readonly KeyBinding History = new("alt+h", "query history…", KeyPattern.WithAlt(ConsoleKey.H));

    private static void ExtraBindings(KeyMap map, KeyContext c)
    {
        map.On(History, () => new HistoryMsg());
    }
}
