using Kiln.Data.Execution;
using Kiln.Results;
using Kiln.Tests.Execution;

namespace Kiln.Tests.Results;

/// <summary>Sorting and filtering what a real server sent: AdventureWorks2022's Sales.SalesOrderDetail, 121,317 rows.</summary>
public class GridSortIntegrationTests
{
    private const string Query =
        "select SalesOrderID, SalesOrderDetailID, ProductID, UnitPrice, LineTotal, ModifiedDate from AdventureWorks2022.Sales.SalesOrderDetail";

    private static async Task<ResultSetState> RunAsync()
    {
        await TestServer.SkipUnlessAdventureWorksAsync();
        await using var session = await TestServer.OpenAsync();
        var results = new ResultsState().WithGridViewport(20, 120);
        foreach (var e in await TestServer.RunAsync(session, Query)) results = results.Apply(e);
        return results.Sets.Single();
    }

    [Fact]
    public async Task Sorting_by_LineTotal_descending_puts_the_largest_first_and_never_moves_a_row()
    {
        var set = await RunAsync();
        Assert.Equal(121_317, set.Rows.Count);
        var total = Array.FindIndex([.. set.Columns], c => c.Name == "LineTotal");

        var sorted = set.WithView(total, descending: true, "");

        Assert.Equal(121_317, sorted.ViewCount);
        // LineTotal is numeric(38,6), which arrives as SqlDecimal, not decimal.
        Assert.IsType<System.Data.SqlTypes.SqlDecimal>(sorted.Visible[0][total]);
        var largest = set.Rows.Select(r => (System.Data.SqlTypes.SqlDecimal)r[total]!).Max();
        Assert.Equal(largest, (System.Data.SqlTypes.SqlDecimal)sorted.Visible[0][total]!);
        object? previous = null;
        foreach (var row in sorted.Visible)
        {
            if (previous is not null) Assert.True(CellComparer.Compare(row[total], previous) <= 0);
            previous = row[total];
        }
        // The rows are still in the server's order underneath.
        Assert.Equal(1, Convert.ToInt32(set.Rows[0][1]));
        Assert.Equal(sorted.Rows[0], set.Rows[0]);
    }

    [Fact]
    public async Task Filtering_by_ProductID_equals_707_matches_what_the_server_would_count()
    {
        var set = await RunAsync();
        var expected = set.Rows.Count(r => Convert.ToInt32(r[2]) == 707);
        Assert.True(expected > 0);

        var filtered = set.WithView(-1, false, "ProductID=707");

        Assert.Equal(expected, filtered.ViewCount);
        Assert.All(filtered.Visible, r => Assert.Equal(707, Convert.ToInt32(r[2])));
    }
}
