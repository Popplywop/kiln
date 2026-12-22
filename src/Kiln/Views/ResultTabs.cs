using ConsoleForge.Layout;

using Kiln.Results;

namespace Kiln.Views;

/// <summary>The results pane's tab bar: its labels, and which tab a column of it belongs to.</summary>
internal static class ResultTabs
{
    /// <summary>The labels in order: Results, Messages, and Plan once a run has collected one.</summary>
    public static IReadOnlyList<string> Labels(ResultsState r)
    {
        var results = r.Sets.Count > 0 ? $"Results ({r.Sets.Count})" : "Results";
        var messages = r.ErrorCount > 0 ? $"Messages ({r.ErrorCount} error{(r.ErrorCount == 1 ? "" : "s")})" : "Messages";
        return r.Plan.HasPlan ? [results, messages, "Plan"] : [results, messages];
    }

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
