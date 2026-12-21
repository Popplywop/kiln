using ConsoleForge.Core;
using ConsoleForge.Styling;
using ConsoleForge.Widgets;

using Kiln.Results;

namespace Kiln.Views;

/// <summary>
/// The result grid: key handling and the <see cref="Table"/> for one result set. Selection and
/// scrolling are ConsoleForge's <see cref="TableState"/> (cell cursor, sideways scrolling); this file
/// only connects it to Kiln's data, and is the one place that would change if the grid did.
/// </summary>
internal static class ResultGrid
{
    /// <summary>Applies a navigation key; returns the same set when the key does nothing.</summary>
    public static ResultSetState HandleKey(ResultSetState set, KeyMsg key)
    {
        var grid = set.Grid.HandleKey(key);
        return ReferenceEquals(grid, set.Grid) ? set : set with { Grid = grid };
    }

    /// <summary>The grid for <paramref name="set"/>; rows are formatted as the table draws them.</summary>
    public static Table Build(ResultSetState set, bool focused)
    {
        var widths = set.CellWidths();
        var columns = new List<TableColumn> { new("#", widths[0], Theming.Muted) };
        for (var c = 0; c < set.Columns.Count; c++)
            columns.Add(new TableColumn(set.Columns[c].DisplayName, widths[c + 1]));

        var table = new Table(columns, new GridRows(set.Rows, set.Columns), set.Grid)
        {
            Separator = '│',
            HeaderStyle = Style.Default.Bold(true).Underline(),
        };
        // An unfocused grid shows no cursor, so it is clear which pane takes the keys.
        return focused ? table : table with { SelectedIndex = -1, SelectedColumn = -1 };
    }
}
