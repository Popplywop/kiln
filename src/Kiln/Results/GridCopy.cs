using System.Text;

using Kiln.Data.Export;

namespace Kiln.Results;

/// <summary>
/// What copying from the result grid puts on the clipboard: tab separated text that pastes into a spreadsheet,
/// cells whole (the grid cuts long text; the clipboard does not), a NULL spelled <c>NULL</c> as the grid shows it.
/// A cell with a tab, a line break or a quote is quoted the way a spreadsheet quotes it on copy, so it
/// stays one cell on paste.
/// </summary>
internal static class GridCopy
{
    /// <summary>The cell at data column <paramref name="column"/> (0-based) of <paramref name="row"/>.</summary>
    public static string Cell(ResultSetState set, int row, int column) =>
        Text(set.Visible[row], set, column);

    /// <summary>One row as a line; with <paramref name="headers"/>, the column names above it.</summary>
    public static string Row(ResultSetState set, int row, bool headers)
    {
        var sb = new StringBuilder();
        if (headers) Line(sb, set.Columns.Select(c => c.DisplayName));
        Line(sb, Enumerable.Range(0, set.Columns.Count).Select(c => Text(set.Visible[row], set, c)));
        return sb.ToString().TrimEnd('\n');
    }

    /// <summary>A column's values, one per line; with <paramref name="header"/>, its name first.</summary>
    public static string Column(ResultSetState set, int column, bool header)
    {
        var sb = new StringBuilder();
        if (header) Line(sb, [set.Columns[column].DisplayName]);
        foreach (var row in set.Visible) Line(sb, [Text(row, set, column)]);
        return sb.ToString().TrimEnd('\n');
    }

    private static string Text(object?[] row, ResultSetState set, int column) =>
        column >= row.Length || row[column] is null or DBNull ? Data.Execution.CellFormatter.Null : ResultExporter.Text(row[column], set.Columns[column]);

    private static void Line(StringBuilder sb, IEnumerable<string> cells)
    {
        var first = true;
        foreach (var cell in cells)
        {
            if (!first) sb.Append('\t');
            first = false;
            // A cell the grid shows as NULL and a text that says NULL look the same on paste; that is the trade for no empty cells.
            sb.Append(cell.AsSpan().IndexOfAny((ReadOnlySpan<char>)['\t', '"', '\r', '\n']) < 0 ? cell : "\"" + cell.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"");
        }
        sb.Append('\n');
    }
}
