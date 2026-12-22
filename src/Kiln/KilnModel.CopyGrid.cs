using System.Globalization;

using ConsoleForge.Core;

using Kiln.Results;

namespace Kiln;

// Copying from the result grid beyond the one-key "copy row".
internal sealed partial record KilnModel
{
    private enum GridPart { Cell, Row, RowWithHeaders, Column, ColumnWithHeader }

    // The grid has one cell cursor, no range (TableState has no multi-row selection), so these copy the
    // cursor's cell, row or column, of the rows the sort and filter leave in view; the whole set goes through the export picker (TSV to clipboard).
    private Step CopyFromGrid(GridPart part)
    {
        if (Results.Tab != ResultsTab.Results || Results.CurrentSet is not { ViewCount: > 0 } set)
            return Say("Nothing in the grid to copy.");

        var row = Math.Clamp(set.Grid.SelectedIndex, 0, set.ViewCount - 1);
        // Column 0 of the grid is the row number; the data columns follow.
        var column = Math.Clamp(set.Grid.SelectedColumn - 1, 0, set.Columns.Count - 1);
        var onNumber = set.Grid.SelectedColumn == 0;
        var name = set.Columns[column].DisplayName;
        switch (part)
        {
            case GridPart.Cell when onNumber:
                return Copied((row + 1).ToString(CultureInfo.InvariantCulture), $"Copied row number {row + 1}");
            case GridPart.Cell:
                return Copied(GridCopy.Cell(set, row, column), $"Copied cell {name}, row {row + 1}");
            case GridPart.Row:
                return Copied(GridCopy.Row(set, row, headers: false), $"Copied row {row + 1}");
            case GridPart.RowWithHeaders:
                return Copied(GridCopy.Row(set, row, headers: true), $"Copied row {row + 1} with headers");
            case GridPart.Column:
                return Copied(GridCopy.Column(set, column, header: false), $"Copied column {name} ({set.ViewCount:N0} {(set.ViewCount == 1 ? "value" : "values")})");
            default:
                return Copied(GridCopy.Column(set, column, header: true), $"Copied column {name} with its header ({set.ViewCount:N0} {(set.ViewCount == 1 ? "value" : "values")})");
        }
    }

    private Step Copied(string text, string notice) =>
        text.Length > ClipboardLimit
            ? Say($"Too much for the clipboard ({text.Length:N0} characters); export to a file with Alt+E.", error: true)
            : (Say(notice), Cmd.SetClipboard(text));
}
