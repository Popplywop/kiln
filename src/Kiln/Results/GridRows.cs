using System.Collections;

using Kiln.Data.Execution;

namespace Kiln.Results;

/// <summary>
/// A result set as the text <c>Table</c> wants it: row <c>i</c> is formatted only when the table asks
/// for it, and a cell only when the table reads it, so a 1M-row set costs what the screen shows.
/// Column 0 is the row number; the data columns follow.
/// </summary>
internal sealed class GridRows(
    RowStore rows,
    IReadOnlyList<ColumnInfo> columns,
    Func<object?, ColumnInfo, string>? format = null) : IReadOnlyList<IReadOnlyList<string>>
{
    private readonly Func<object?, ColumnInfo, string> _format = format ?? ((v, c) => CellFormatter.Format(v, c));
    private readonly IReadOnlyList<ColumnInfo> _columns = columns;

    /// <inheritdoc/>
    public int Count => rows.Count;

    /// <inheritdoc/>
    public IReadOnlyList<string> this[int index] => new Row(this, index, rows[index]);

    /// <inheritdoc/>
    public IEnumerator<IReadOnlyList<string>> GetEnumerator()
    {
        for (var i = 0; i < Count; i++) yield return this[i];
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    private sealed class Row(GridRows owner, int number, object?[] values) : IReadOnlyList<string>
    {
        public int Count => owner._columns.Count + 1;

        public string this[int index]
        {
            get
            {
                if (index == 0) return (number + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
                var column = index - 1;
                return column < values.Length ? owner._format(values[column], owner._columns[column]) : "";
            }
        }

        public IEnumerator<string> GetEnumerator()
        {
            for (var i = 0; i < Count; i++) yield return this[i];
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
