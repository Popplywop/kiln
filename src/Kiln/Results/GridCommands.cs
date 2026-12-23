using System.Globalization;

using ConsoleForge.Core;

namespace Kiln.Results;

/// <summary>Which part of a grid is copied: the cursor's cell, row or column.</summary>
internal enum GridPart
{
    /// <summary>The cell.</summary>
    Cell,

    /// <summary>The row.</summary>
    Row,

    /// <summary>The row, with the column names above it.</summary>
    RowWithHeaders,

    /// <summary>The column.</summary>
    Column,

    /// <summary>The column, with its name first.</summary>
    ColumnWithHeader,
}

/// <summary>
/// Sorting, filtering and copying a result set, each with the notice that says what it did: pure, so the results pane and
/// the watch popup work the same way.
/// </summary>
internal static class GridCommands
{
    /// <summary>
    /// Most rows a set can have for the filter to be applied as it is typed. Past it the filter is applied at Enter: each
    /// keystroke would look at every cell of a set that size.
    /// </summary>
    public const int LiveFilterRows = 20_000;

    /// <summary>Sorts by the cursor's column: ascending, then descending, then off; another column starts over at ascending. The same set when there is nothing to sort by.</summary>
    public static (ResultSetState Set, string Notice) Sort(ResultSetState set)
    {
        if (set.Rows.Count == 0) return (set, "Nothing in the grid to sort.");
        if (set.Grid.SelectedColumn < 1) return (set, "Move to a data column to sort by it.");
        var column = set.Grid.SelectedColumn - 1;
        var name = set.Columns[column].DisplayName;
        var view = set.View;
        if (view.SortColumn != column) return (set.WithView(column, false, view.FilterText), $"Sorted by {name}, ascending");
        if (!view.Descending) return (set.WithView(column, true, view.FilterText), $"Sorted by {name}, descending");
        return Unsorted(set);
    }

    /// <summary>Takes the sort off.</summary>
    public static (ResultSetState Set, string Notice) Unsorted(ResultSetState set) => (set.WithView(-1, false, set.View.FilterText), "Sort off");

    /// <summary>Opens the filter line, holding the filter in force.</summary>
    public static ResultSetState OpenFilter(ResultSetState set) => set with { FilterInput = new TextInputState(set.View.FilterText) };

    /// <summary>Filters by <paramref name="text"/> (empty takes the filter off) and closes the filter line.</summary>
    public static (ResultSetState Set, string Notice) Filter(ResultSetState set, string text)
    {
        var next = (set with { FilterInput = null }).WithView(set.View.SortColumn, set.View.Descending, text);
        if (text.Length == 0) return (next, "Filter cleared");
        return (next, next.View.Filter is null
            ? "Nothing to filter by yet: give some text, or column:text, column=value."
            : $"{next.ViewCount.ToString("N0", CultureInfo.InvariantCulture)} of {next.Rows.Count.ToString("N0", CultureInfo.InvariantCulture)} rows");
    }

    /// <summary>The filter line edited; the filter follows it while the set is small enough that a keystroke is cheap.</summary>
    public static ResultSetState FilterEdited(ResultSetState set, TextInputState input)
    {
        if (ReferenceEquals(input, set.FilterInput)) return set;
        var edited = set with { FilterInput = input };
        return set.Rows.Count <= LiveFilterRows && input.Value.Trim() != set.View.FilterText
            ? edited.WithView(set.View.SortColumn, set.View.Descending, input.Value.Trim())
            : edited;
    }

    /// <summary>The text of a part of the grid at its cursor, and what to say about copying it; null when it shows no rows.</summary>
    public static (string Text, string Notice)? Copy(ResultSetState set, GridPart part)
    {
        if (set.ViewCount == 0) return null;
        var row = Math.Clamp(set.Grid.SelectedIndex, 0, set.ViewCount - 1);
        // Column 0 of the grid is the row number; the data columns follow.
        var column = Math.Clamp(set.Grid.SelectedColumn - 1, 0, set.Columns.Count - 1);
        var name = set.Columns[column].DisplayName;
        var values = $"({set.ViewCount:N0} {(set.ViewCount == 1 ? "value" : "values")})";
        return part switch
        {
            GridPart.Cell when set.Grid.SelectedColumn == 0 => ((row + 1).ToString(CultureInfo.InvariantCulture), $"Copied row number {row + 1}"),
            GridPart.Cell => (GridCopy.Cell(set, row, column), $"Copied cell {name}, row {row + 1}"),
            GridPart.Row => (GridCopy.Row(set, row, headers: false), $"Copied row {row + 1}"),
            GridPart.RowWithHeaders => (GridCopy.Row(set, row, headers: true), $"Copied row {row + 1} with headers"),
            GridPart.Column => (GridCopy.Column(set, column, header: false), $"Copied column {name} {values}"),
            _ => (GridCopy.Column(set, column, header: true), $"Copied column {name} with its header {values}"),
        };
    }
}
