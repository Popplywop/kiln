using System.Collections.Immutable;

using ConsoleForge.Core;

using Kiln.Data.Execution;

namespace Kiln.Results;

/// <summary>One result set of a run: its columns, the rows so far, and where the grid is looking at them.</summary>
internal sealed record ResultSetState
{
    /// <summary>How many rows are looked at to size the columns; later rows never resize them.</summary>
    public const int WidthSampleRows = 100;

    /// <summary>Narrowest and widest a column's text gets, before padding.</summary>
    public const int MinColumnText = 4, MaxColumnText = 40;

    /// <summary><c>ResultSetIndex</c> from the runner.</summary>
    public required int Index { get; init; }

    /// <summary>Batch it came from.</summary>
    public int BatchIndex { get; init; }

    /// <summary>Column metadata.</summary>
    public IReadOnlyList<ColumnInfo> Columns { get; init; } = [];

    /// <summary>Rows so far.</summary>
    public RowStore Rows { get; init; } = RowStore.Empty;

    /// <summary>True once the runner reported the end of the set.</summary>
    public bool Completed { get; init; }

    /// <summary>
    /// Cell cursor and scroll in both directions. Column 0 is the row-number column, then the data
    /// columns; the row count follows <see cref="Rows"/> and the widths follow <see cref="ColumnWidths"/>.
    /// </summary>
    public TableState Grid { get; init; } = new();

    /// <summary>Sort and filter of the grid; the rows themselves stay as the server sent them.</summary>
    public GridView View { get; init; } = GridView.None;

    /// <summary>The filter line while it is open over the grid, null otherwise.</summary>
    public TextInputState? FilterInput { get; init; }

    /// <summary>Rows the grid shows: all of them, or those that pass the filter.</summary>
    public int ViewCount => View.Order?.Length ?? Rows.Count;

    /// <summary>The rows in the order and selection the grid shows, for copy and export; no copy is made.</summary>
    public IReadOnlyList<object?[]> Visible => View.Order is { } order ? new ViewRows(Rows, order) : Rows;

    /// <summary>The set looked at through another sort and filter; the cursor goes to the first row, and stays in its column.</summary>
    public ResultSetState WithView(int sortColumn, bool descending, string filterText)
    {
        var view = GridView.Build(Rows, Columns, sortColumn, descending, filterText);
        var count = view.Order?.Length ?? Rows.Count;
        return (this with { View = view, Grid = Grid.WithRowCount(count).MoveTo(0, Grid.SelectedColumn) }).WithMetrics();
    }

    /// <summary>Text width of each column (header and the first sampled rows), without padding.</summary>
    public ImmutableArray<int> ColumnWidths { get; init; } = [];

    // The store's rows through an index array. Row access is the store's (a search over its chunks), which is fine
    // for what reads it: a screenful, a copy, an export, none of them in a loop of millions per keystroke.
    private sealed class ViewRows(RowStore rows, int[] order) : IReadOnlyList<object?[]>
    {
        public int Count => order.Length;

        public object?[] this[int index] => rows[order[index]];

        public IEnumerator<object?[]> GetEnumerator()
        {
            for (var i = 0; i < order.Length; i++) yield return rows[order[i]];
        }

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private int Sampled { get; init; }

    /// <summary>A new, empty set for a <see cref="ResultSetStarted"/>.</summary>
    public static ResultSetState From(ResultSetStarted started, int viewport, int width)
    {
        var set = new ResultSetState
        {
            Index = started.ResultSetIndex,
            BatchIndex = started.BatchIndex,
            Columns = started.Columns,
            ColumnWidths = [.. started.Columns.Select(c => Math.Clamp(c.DisplayName.Length, MinColumnText, MaxColumnText))],
            // Start on the first data column, not the row number.
            Grid = new TableState(0, started.Columns.Count + 1, selectedColumn: 1, viewportHeight: viewport, viewportWidth: width),
        };
        return set.WithMetrics();
    }

    /// <summary>The cell widths the grid is drawn with (padding included): row number, then each data column.</summary>
    public IReadOnlyList<int> CellWidths()
    {
        var widths = new List<int>(ColumnWidths.Length + 1)
        {
            Math.Max(3, Rows.Count.ToString(System.Globalization.CultureInfo.InvariantCulture).Length) + CellPadding,
        };
        // The sorted column's header gets two more cells for its arrow, so a sort never cuts the name.
        widths.AddRange(ColumnWidths.Select((w, c) => w + CellPadding + (c == View.SortColumn ? 2 : 0)));
        return widths;
    }

    /// <summary>Spaces <c>Table</c> adds around a cell's text (its default padding).</summary>
    public const int CellPadding = 2;

    private ResultSetState WithMetrics() => this with { Grid = Grid.WithColumnWidths(CellWidths(), gap: 1) };

    /// <summary>The set with the grid laid out in a region of this size.</summary>
    public ResultSetState WithViewport(int rows, int width) => this with { Grid = Grid.WithViewport(rows, width) };

    /// <summary>The set with a batch of rows appended. Cost does not depend on how many rows came before.</summary>
    public ResultSetState AddRows(IReadOnlyList<object?[]> batch)
    {
        if (batch.Count == 0) return this;
        var rows = Rows.Append(batch);
        var view = View.Extend(batch, Columns);
        var next = this with { Rows = rows, View = view, Grid = Grid.WithRowCount(view.Order?.Length ?? rows.Count) };
        return (Sampled < WidthSampleRows ? next.Sample(batch) : next).WithMetrics();
    }

    private ResultSetState Sample(IReadOnlyList<object?[]> batch)
    {
        var take = Math.Min(batch.Count, WidthSampleRows - Sampled);
        var widths = ColumnWidths.ToBuilder();
        for (var r = 0; r < take; r++)
        {
            var row = batch[r];
            for (var c = 0; c < widths.Count && c < row.Length; c++)
            {
                var text = CellFormatter.Format(row[c], Columns[c], SampleOptions);
                widths[c] = Math.Max(widths[c], Math.Min(text.Length, MaxColumnText));
            }
        }
        return this with { ColumnWidths = widths.ToImmutable(), Sampled = Sampled + take };
    }

    private static readonly CellFormatOptions SampleOptions = new(MaxTextLength: MaxColumnText + 1);

    /// <summary>A finished set of rows that did not come from a run (a watch's).</summary>
    public static ResultSetState Of(IReadOnlyList<ColumnInfo> columns, IReadOnlyList<object?[]> rows) =>
        From(new ResultSetStarted(0, 0, columns), 0, 0).AddRows(rows).Complete();

    /// <summary>
    /// The same query's rows read again: with the same columns the cursor, scroll, sort and filter stay; with others there is
    /// nothing they could mean, and the grid starts over.
    /// </summary>
    public ResultSetState Refreshed(IReadOnlyList<ColumnInfo> columns, IReadOnlyList<object?[]> rows)
    {
        var fresh = Of(columns, rows).WithViewport(Grid.ViewportHeight, Grid.ViewportWidth);
        if (!Columns.Select(c => (c.Name, c.TypeName)).SequenceEqual(columns.Select(c => (c.Name, c.TypeName)))) return fresh;
        var view = GridView.Build(fresh.Rows, columns, View.SortColumn, View.Descending, View.FilterText);
        var grid = Grid.WithRowCount(view.Order?.Length ?? rows.Count);
        // An empty table that has rows now: the cursor had no row to be on.
        if (grid is { RowCount: > 0, SelectedIndex: < 0 }) grid = grid.MoveTo(0, grid.SelectedColumn);
        return (fresh with { View = view, FilterInput = FilterInput, Grid = grid }).WithMetrics();
    }

    /// <summary>The set after the runner reported its end.</summary>
    public ResultSetState Complete() => this with { Completed = true };
}
