using ConsoleForge.Core;
using ConsoleForge.Styling;
using ConsoleForge.Widgets;

using Kiln.Results;

namespace Kiln.Views;

/// <summary>
/// The result grid: key handling and the <see cref="Table"/> for one result set. Selection and
/// scrolling are ConsoleForge's <see cref="TableState"/> (cell cursor, sideways scrolling); this file
/// only connects it to Kiln's data, and is the one place that would change if the grid did.
/// Keys go to the state, not to <c>Table.Update</c>: the model holds states, never the widget.
/// </summary>
internal static class ResultGrid
{
    /// <summary>
    /// The table's <c>FocusKey</c>. One key for every set: only the set in view is drawn, so only one
    /// table exists at a time and its region is the viewport of whichever set that is.
    /// </summary>
    public const string Key = "results-grid";

    /// <summary>Applies a navigation key; returns the same set when the key does nothing.</summary>
    public static ResultSetState HandleKey(ResultSetState set, KeyMsg key)
    {
        var grid = set.Grid.HandleKey(key);
        return ReferenceEquals(grid, set.Grid) ? set : set with { Grid = grid };
    }

    /// <summary>A column's header; the sorted one ends in ▲ (ascending) or ▼, which wins the last column over the name when it is cut.</summary>
    internal static string Header(ResultSetState set, int column, int room)
    {
        var name = set.Columns[column].DisplayName;
        if (set.View.SortColumn != column) return name;
        var arrow = set.View.Descending ? '▼' : '▲';
        return name.Length + 2 <= room ? name + " " + arrow : name[..Math.Max(0, Math.Min(name.Length, room - 1))] + arrow;
    }

    /// <summary>
    /// The grid for <paramref name="set"/>; rows are formatted as the table draws them. A second grid on screen (a popup's)
    /// needs a <paramref name="key"/> of its own, or its region would be taken for the results pane's.
    /// </summary>
    public static Table Build(ResultSetState set, bool focused, string key = Key)
    {
        var widths = set.CellWidths();
        var columns = new List<TableColumn> { new("#", widths[0], Theming.Muted) };
        for (var c = 0; c < set.Columns.Count; c++)
            columns.Add(new TableColumn(Header(set, c, widths[c + 1] - ResultSetState.CellPadding), widths[c + 1]));

        var table = new Table(columns, new GridRows(set.Rows, set.Columns, order: set.View.Order), set.Grid)
        {
            Separator = '│',
            HeaderStyle = Style.Default.Bold(true).Underline(),
            // The key makes the framework report the table's region (the viewport), and draw the selected row in the
            // theme's dimmer inactive style while it does not have the keys, so the place is kept but the pane with the
            // keys stands out; Kiln's Focus, not ConsoleForge's, decides who has it.
            FocusKey = key,
            HasFocus = focused,
        };
        return table;
    }
}
