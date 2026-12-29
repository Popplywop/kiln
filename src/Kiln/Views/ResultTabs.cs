using ConsoleForge.Layout;

using Kiln.Results;

namespace Kiln.Views;

/// <summary>The results pane's tab bar: its labels, and which tab a column of it belongs to.</summary>
internal static class ResultTabs
{
    /// <summary>The tabs there are, in the order they are drawn: Results, Messages, and Plan and Stats once a run has brought them, and References once asked for.</summary>
    public static IReadOnlyList<ResultsTab> Order(ResultsState r) =>
    [
        ResultsTab.Results,
        ResultsTab.Messages,
        .. r.Plan.HasPlan ? [ResultsTab.Plan] : Array.Empty<ResultsTab>(),
        .. r.Stats.HasData ? [ResultsTab.Stats] : Array.Empty<ResultsTab>(),
        .. r.References.HasTarget ? [ResultsTab.References] : Array.Empty<ResultsTab>(),
        .. r.Debugging ? [ResultsTab.Locals, ResultsTab.Watch, ResultsTab.CallStack] : Array.Empty<ResultsTab>(),
    ];

    /// <summary>The labels in the order of <see cref="Order"/>.</summary>
    public static IReadOnlyList<string> Labels(ResultsState r) => [.. Order(r).Select(tab => tab switch
    {
        ResultsTab.Results => r.Sets.Count > 0 ? $"Results ({r.Sets.Count})" : "Results",
        ResultsTab.Messages => r.ErrorCount > 0 ? $"Messages ({r.ErrorCount} error{(r.ErrorCount == 1 ? "" : "s")})" : "Messages",
        ResultsTab.Plan => "Plan",
        ResultsTab.References => "References",
        ResultsTab.Locals => "Locals",
        ResultsTab.Watch => "Watch",
        ResultsTab.CallStack => "Call stack",
        _ => "Stats",
    })];

    /// <summary>The tab drawn at position <paramref name="index"/> of <see cref="Order"/>, or null past the last.</summary>
    public static ResultsTab? At(ResultsState r, int index) => index >= 0 && index < Order(r).Count ? Order(r)[index] : null;

    /// <summary>The position in <see cref="Order"/> of the tab in front; the first when that tab is no longer there.</summary>
    public static int ActiveIndex(ResultsState r) => Math.Max(0, Order(r).ToList().IndexOf(r.Tab));

    /// <summary>
    /// The index of the tab drawn at column <paramref name="x"/> of the bar (0 is its first column): each label is
    /// padded by a space either side, with a one column separator between tabs, as <c>Tabs</c> draws them.
    /// -1 on a separator or past the last tab.
    /// </summary>
    public static int TabAt(IReadOnlyList<string> labels, int x)
    {
        var col = 0;
        for (var i = 0; i < labels.Count; i++)
        {
            if (i > 0) col++;
            var width = TextUtils.VisualWidth(labels[i]) + 2;
            if (x >= col && x < col + width) return i;
            col += width;
        }
        return -1;
    }
}
