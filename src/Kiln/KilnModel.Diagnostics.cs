using ConsoleForge.Core;

using Kiln.Keys;
using Kiln.Results;

namespace Kiln;

// Diagnostics: STATISTICS IO and TIME for runs, and the activity monitor.
internal sealed partial record KilnModel
{
    private Step ToggleStatistics()
    {
        var on = !IncludeStatistics;
        return (this with { IncludeStatistics = on }).Say(on
            ? "Runs now include STATISTICS IO and TIME (the numbers show in the Stats tab)."
            : "Runs no longer include STATISTICS IO and TIME.");
    }

    private Step ShowStats()
    {
        if (!Results.Stats.HasData) return Say($"No statistics yet: {Press(KeyCommands.ToggleStatistics)} includes them with every run.");
        return (this with { Results = Results.WithTab(ResultsTab.Stats), Focus = Pane.Results, Maximized = Maximized == Pane.Editor ? null : Maximized }).Relayout();
    }
}
