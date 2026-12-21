using Kiln.Data.Execution;
using Kiln.Results;

namespace Kiln.Tests.Results;

public class GridRowsTests
{
    private static readonly ColumnInfo[] Columns =
    [
        new(0, "id", "int", 4, 10, 0, false),
        new(1, "name", "nvarchar", 20, null, null, true),
    ];

    private static RowStore Store(int rows) => RowStore.Empty.Append(
        [.. Enumerable.Range(0, rows).Select(i => new object?[] { i, i % 2 == 0 ? "even" : null })]);

    [Fact]
    public void Row_number_then_formatted_cells()
    {
        var grid = new GridRows(Store(3), Columns);
        Assert.Equal(3, grid.Count);
        Assert.Equal(["1", "0", "even"], grid[0]);
        Assert.Equal(["2", "1", "NULL"], grid[1]);
        Assert.Equal(3, grid[0].Count);
    }

    [Fact]
    public void Formats_only_the_rows_and_cells_that_are_read()
    {
        var calls = 0;
        var grid = new GridRows(Store(100_000), Columns, (v, c) => { calls++; return CellFormatter.Format(v, c); });

        Assert.Equal(100_000, grid.Count);
        Assert.Equal(0, calls);

        var cell = grid[99_999][1];
        Assert.Equal("99999", cell);
        Assert.Equal(1, calls);
    }
}
