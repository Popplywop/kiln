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

    /// <summary>Export the result set in view as CSV, TSV, JSON or INSERT statements, to the clipboard or a file. Alt+E: Ctrl+E is run.</summary>
    public static readonly KeyBinding Export = new("alt+e", "export results…", KeyPattern.WithAlt(ConsoleKey.E));

    private static void ExtraBindings(KeyMap map, KeyContext c)
    {
        map.On(History, () => new HistoryMsg());
        map.On(Export with { Enabled = c.HasRows && !c.OnPlan }, () => new ExportMsg());
    }
}
