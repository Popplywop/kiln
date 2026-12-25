using ConsoleForge.Layout;
using ConsoleForge.Styling;
using ConsoleForge.Widgets;

using Kiln.Keys;
using Kiln.Stats;

namespace Kiln.Views;

/// <summary>The Stats tab: per statement, what it read and how long it took, as <c>SET STATISTICS IO, TIME</c> reported it.</summary>
internal static class StatsView
{
    /// <summary>The box's top edge.</summary>
    public static string Title(StatsState stats)
    {
        var n = stats.Statements.Count();
        return $" Statistics · {n} {(n == 1 ? "statement" : "statements")} ";
    }

    /// <summary>The tab's body: the lines from the scroll position, as many as fit.</summary>
    public static IWidget Body(KilnModel m, StatsState stats)
    {
        var lines = stats.Lines;
        if (lines.Count == 0) return new TextBlock($"No statistics. {m.Press(KeyCommands.ToggleStatistics)} includes STATISTICS IO and TIME with every run.", Theming.Muted);

        var first = Math.Clamp(stats.Top, 0, lines.Count - 1);
        var count = Math.Min(Math.Max(1, stats.Viewport), lines.Count - first);
        var spans = new List<StyledSpan>(count);
        for (var i = 0; i < count; i++)
        {
            var line = lines[first + i];
            spans.Add(new StyledSpan(line.Text + (i < count - 1 ? "\n" : ""), LineStyle(line.Kind)));
        }
        return new TextBlock(new StyledText(spans)) { Wrap = false };
    }

    private static Style LineStyle(StatsLineKind kind) => kind switch
    {
        StatsLineKind.Heading => Theming.Accent,
        StatsLineKind.ColumnHeader => Theming.Muted,
        StatsLineKind.Total => Style.Default.Bold(),
        _ => Style.Default,
    };
}
