using System.Globalization;
using System.Text.RegularExpressions;

using Kiln.Data.Execution;

namespace Kiln.Results;

/// <summary>How a <see cref="RowFilter"/> compares a cell with its text.</summary>
internal enum FilterOp
{
    /// <summary>The cell's text contains it, ignoring case.</summary>
    Contains,

    /// <summary>The cell's text is it, ignoring case (numbers compare as numbers).</summary>
    Equals,

    /// <summary>Not <see cref="Equals"/>.</summary>
    NotEquals,
}

/// <summary>
/// The grid's filter line, parsed. The syntax is deliberately small:
/// <list type="bullet">
/// <item><c>text</c>: rows where any cell contains the text, ignoring case.</item>
/// <item><c>column:text</c>: that column's cell contains the text. <c>column=value</c>: it is the value. <c>column!=value</c>: it is not.</item>
/// <item>The column is matched by name ignoring case, or by a prefix when only one column starts with it; a name with spaces goes in brackets: <c>[Order ID]=5</c>.</item>
/// <item>A cell is compared as the grid shows it (NULL is <c>NULL</c>), so <c>Name=NULL</c> finds the empty ones; a value in double quotes keeps its spaces.</item>
/// <item>When the part before the <c>:</c> or <c>=</c> names no column, the whole line is plain text, so searching for a time like <c>12:30</c> works.</item>
/// </list>
/// </summary>
/// <param name="Column">Index into the result set's columns, or -1 for every column.</param>
/// <param name="Op">The comparison.</param>
/// <param name="Needle">The text to compare with.</param>
internal sealed record RowFilter(int Column, FilterOp Op, string Needle)
{
    private static readonly Regex Shape = new(@"^(?<col>\[[^\]]+\]|[^\s:=!\[\]]+)\s*(?<op>!=|=|:)\s*(?<value>.*)$", RegexOptions.Singleline | RegexOptions.CultureInvariant);

    /// <summary>The filter for what was typed, or null when it filters nothing (blank, or <c>column:</c> with nothing after it yet).</summary>
    public static RowFilter? Parse(string text, IReadOnlyList<ColumnInfo> columns)
    {
        var typed = text.Trim();
        if (typed.Length == 0) return null;

        if (Shape.Match(typed) is { Success: true } m)
        {
            var name = m.Groups["col"].Value;
            if (name.StartsWith('[')) name = name[1..^1];
            var column = Resolve(name, columns);
            if (column >= 0)
            {
                var value = Unquote(m.Groups["value"].Value.Trim());
                // While the value is still being typed the filter should not blank the grid.
                if (value.Length == 0) return null;
                var op = m.Groups["op"].Value switch { "=" => FilterOp.Equals, "!=" => FilterOp.NotEquals, _ => FilterOp.Contains };
                return new RowFilter(column, op, value);
            }
        }
        return new RowFilter(-1, FilterOp.Contains, typed);
    }

    private static string Unquote(string v) => v.Length >= 2 && v[0] == '"' && v[^1] == '"' ? v[1..^1] : v;

    // Exact name first, then a prefix that only one column has (so "prod:" does not guess between ProductID and ProductNumber).
    private static int Resolve(string name, IReadOnlyList<ColumnInfo> columns)
    {
        for (var i = 0; i < columns.Count; i++)
            if (string.Equals(columns[i].DisplayName, name, StringComparison.OrdinalIgnoreCase)) return i;
        var found = -1;
        for (var i = 0; i < columns.Count; i++)
        {
            if (!columns[i].DisplayName.StartsWith(name, StringComparison.OrdinalIgnoreCase)) continue;
            if (found >= 0) return -1;
            found = i;
        }
        return found;
    }

    /// <summary>Whether <paramref name="row"/> passes the filter.</summary>
    public bool Matches(object?[] row, IReadOnlyList<ColumnInfo> columns)
    {
        if (Column >= 0) return Test(Column < row.Length ? row[Column] : null, columns[Column]);
        for (var c = 0; c < columns.Count && c < row.Length; c++)
            if (Test(row[c], columns[c])) return true;
        return false;
    }

    private bool Test(object? value, ColumnInfo column)
    {
        switch (Op)
        {
            case FilterOp.Contains:
                return Text(value, column).Contains(Needle, StringComparison.OrdinalIgnoreCase);
            case FilterOp.Equals:
                return IsEqual(value, column);
            default:
                return !IsEqual(value, column);
        }
    }

    private bool IsEqual(object? value, ColumnInfo column)
    {
        if (CellComparer.IsNumber(value) && decimal.TryParse(Needle, NumberStyles.Float, CultureInfo.InvariantCulture, out var n))
            return CellComparer.CompareToDecimal(value!, n) == 0;
        return string.Equals(Text(value, column), Needle, StringComparison.OrdinalIgnoreCase);
    }

    // Text is searched as it is (not through the grid's formatter, which cuts it at 4096 characters and would copy a large
    // value for nothing); everything else as the grid shows it, so what the user sees is what matches.
    private static string Text(object? value, ColumnInfo column) =>
        value is string s ? s : CellFormatter.Format(value, column);
}
