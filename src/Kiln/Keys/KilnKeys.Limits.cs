using ConsoleForge.Core;

namespace Kiln.Keys;

// Bindings of the run limits, kept apart from the main list.
internal static partial class KilnKeys
{
    /// <summary>How long a query may run in this buffer before it is stopped; reachable from the palette and <c>:set timeout=</c>.</summary>
    public static readonly KeyBinding SetQueryTimeout = new("", "set query timeout…");

    /// <summary>How many rows of each result set this buffer keeps; reachable from the palette and <c>:set maxrows=</c>.</summary>
    public static readonly KeyBinding SetMaxRows = new("", "set max rows…");

    private static void LimitBindings(KeyMap map)
    {
        map.On(SetQueryTimeout, () => new PromptTimeoutMsg());
        map.On(SetMaxRows, () => new PromptMaxRowsMsg());
    }
}
