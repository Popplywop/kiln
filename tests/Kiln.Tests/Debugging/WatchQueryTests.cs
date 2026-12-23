using Kiln.Data.Debugging;

namespace Kiln.Tests.Debugging;

/// <summary>Which watches ask for rows, and what is sent for them.</summary>
public class WatchQueryTests
{
    private static readonly DebugState State = DebugState.Start(DebugCompiler.Compile("DECLARE @i int = 1;\nSELECT @i;").Program!).State;

    private static DebugRequest Request(string watch, long maxRows = 10)
    {
        var request = State.WatchRequest(watch, out var error, maxRows);
        Assert.Null(error);
        return request!;
    }

    [Theory]
    [InlineData("SELECT * FROM #t", "SELECT TOP (11) * FROM #t")]
    [InlineData("#t", "SELECT TOP (11) * FROM #t")]
    [InlineData("[#my t]", "SELECT TOP (11) * FROM [#my t]")]
    [InlineData("SELECT DISTINCT a FROM #t", "SELECT DISTINCT TOP (11) a FROM #t")]
    [InlineData("select all a from #t", "select all TOP (11) a from #t")]
    [InlineData("WITH x AS (SELECT 1 AS a) SELECT a FROM x", "WITH x AS (SELECT 1 AS a) SELECT TOP (11) a FROM x")]
    // Where a TOP cannot be added, or is there, the query goes as it is.
    [InlineData("SELECT TOP 5 * FROM #t", "SELECT TOP 5 * FROM #t")]
    [InlineData("SELECT 1 UNION SELECT 2", "SELECT 1 UNION SELECT 2")]
    [InlineData("SELECT a FROM #t ORDER BY a OFFSET 1 ROWS", "SELECT a FROM #t ORDER BY a OFFSET 1 ROWS")]
    [InlineData("SELECT a FROM #t FOR JSON PATH", "SELECT a FROM #t FOR JSON PATH")]
    public void A_query_asks_for_rows_one_past_the_limit(string watch, string sql)
    {
        var request = Request(watch);
        Assert.Equal(DebugRequestKind.WatchRows, request.Kind);
        Assert.Equal(sql, request.Sql);
        Assert.Equal(10, request.MaxRows);
    }

    [Theory]
    [InlineData("@i * 2")]
    [InlineData("(SELECT COUNT(*) FROM #t)")]
    [InlineData("@i")]
    public void An_expression_still_asks_for_a_value(string watch) => Assert.Equal(DebugRequestKind.Watch, Request(watch).Kind);

    [Theory]
    [InlineData("SELECT * INTO #copy FROM #t")]
    [InlineData("SELECT @i = 5")]
    [InlineData("SELECT 1; DELETE #t")]
    [InlineData("WITH x AS (SELECT * FROM #t) DELETE x")]
    public void A_watch_that_would_change_something_is_refused(string watch)
    {
        Assert.Null(State.WatchRequest(watch, out var error));
        Assert.Contains("changes nothing", error, StringComparison.Ordinal);
    }
}
