using ConsoleForge.Core;

namespace Kiln.Keys;

// Bindings of the diagnostics features: statistics and the activity monitor.
internal static partial class KilnKeys
{
    /// <summary>
    /// Include STATISTICS IO and TIME with every run, or stop; the numbers go to the Stats tab. Alt+S: SSMS has no key
    /// for it (it is a toolbar toggle), and Alt+M, the nearest neighbour in meaning, is the actual plan's.
    /// </summary>
    public static KeyBinding ToggleStatistics(bool on) =>
        new("alt+s", on ? "include statistics IO/TIME (on)" : "include statistics IO/TIME (off)", KeyPattern.WithAlt(ConsoleKey.S));

    /// <summary>Bring up the Stats tab; reachable from the palette only.</summary>
    public static readonly KeyBinding ShowStats = new("", "show statistics");

    /// <summary>
    /// The activity monitor: sessions, what blocks them, kill. Alt+T: SSMS's Activity Monitor is Ctrl+Alt+A, which a terminal
    /// does not deliver as one chord.
    /// </summary>
    public static readonly KeyBinding Activity = new("alt+t", "activity monitor…", KeyPattern.WithAlt(ConsoleKey.T));

    private static void DiagnosticsBindings(KeyMap map, KeyContext c)
    {
        map.On(ToggleStatistics(c.Statistics), () => new ToggleStatisticsMsg());
        map.On(Activity, () => new ActivityMsg());
        map.On(ShowStats with { Enabled = c.HasStats }, () => new ShowStatsMsg());
    }
}
