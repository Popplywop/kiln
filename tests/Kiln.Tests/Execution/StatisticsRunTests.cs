#pragma warning disable xUnit1051

using Kiln.Data.Execution;

namespace Kiln.Tests.Execution;

/// <summary>STATISTICS IO and TIME from a real server: the messages arrive parseable, and the session is left quiet.</summary>
public class StatisticsRunTests
{
    private const string Join =
        "select h.SalesOrderID, d.ProductID from AdventureWorks2022.Sales.SalesOrderHeader h join AdventureWorks2022.Sales.SalesOrderDetail d on d.SalesOrderID = h.SalesOrderID where h.SalesOrderID = 43659";

    private static async Task AssertSessionIsQuiet(SqlSession session)
    {
        var events = await TestServer.RunAsync(session, "select 42 as answer; select count(*) from sys.objects");
        Assert.DoesNotContain(events, e => e is InfoMessage m && StatisticsMessages.IsStatistics(m.Message));
        Assert.DoesNotContain(events, e => e is QueryError);
    }

    [Fact]
    public async Task AJoinReportsTheReadsOfBothTables()
    {
        await TestServer.SkipUnlessAdventureWorksAsync();
        await using var session = await TestServer.OpenAsync();
        var events = await TestServer.RunAsync(session, Join, new QueryRunOptions(Statistics: true));

        Assert.IsType<QueryCompleted>(events[^1]);
        var lines = events.OfType<InfoMessage>().Where(m => m.BatchIndex >= 0)
            .Select(m => StatisticsMessages.TryParse(m.Message, out var l) ? l : null).OfType<StatisticsLine>().ToList();
        var tables = lines.OfType<TableIoLine>().Select(l => l.Io).ToList();
        Assert.Contains(tables, t => t.Name == "SalesOrderHeader" && t.Logical > 0);
        Assert.Contains(tables, t => t.Name == "SalesOrderDetail" && t.Logical > 0);
        Assert.Single(lines.OfType<ExecutionTimeLine>());
        Assert.Single(lines.OfType<CompileTimeLine>());
        await AssertSessionIsQuiet(session);
    }

    [Fact]
    public async Task EveryStatementHasItsOwnExecutionTime()
    {
        await using var session = await TestServer.OpenAsync();
        var events = await TestServer.RunAsync(session, "select 1 as a; select 2 as b; select 3 as c", new QueryRunOptions(Statistics: true));

        var times = events.OfType<InfoMessage>().Where(m => m.BatchIndex >= 0 && StatisticsMessages.TryParse(m.Message, out var l) && l is ExecutionTimeLine).ToList();
        Assert.Equal(3, times.Count);
    }

    [Fact]
    public async Task ATempTableIsNamedWithoutThePaddingTheServerAdds()
    {
        await using var session = await TestServer.OpenAsync();
        var events = await TestServer.RunAsync(session, "select top 5 name into #found from sys.objects; select count(*) from #found", new QueryRunOptions(Statistics: true));

        var tables = events.OfType<InfoMessage>().Select(m => StatisticsMessages.TryParse(m.Message, out var l) ? l : null).OfType<TableIoLine>().Select(l => l.Io.Name).ToList();
        Assert.Contains("#found", tables);
    }

    [Fact]
    public async Task AnErrorStillSwitchesStatisticsOff()
    {
        await using var session = await TestServer.OpenAsync();
        var events = await TestServer.RunAsync(session, "select * from dbo.NoSuchTableForStatistics", new QueryRunOptions(Statistics: true));

        Assert.Contains(events, e => e is QueryError { Number: 208 });
        await AssertSessionIsQuiet(session);
    }

    [Fact]
    public async Task CancellingStillSwitchesStatisticsOff()
    {
        await using var session = await TestServer.OpenAsync();
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(400));
        var events = await TestServer.RunAsync(session, "waitfor delay '00:00:30'; select 1 as a", new QueryRunOptions(Statistics: true), cts.Token);

        Assert.IsType<QueryCancelled>(events[^1]);
        await AssertSessionIsQuiet(session);
    }

    [Fact]
    public async Task TheSwitchingItselfIsInTheHiddenBatchOnly()
    {
        await using var session = await TestServer.OpenAsync();
        var events = await TestServer.RunAsync(session, "select 1 as a", new QueryRunOptions(Statistics: true));

        // The SET statements' own times arrive outside any batch of the script, so nothing in the run's statements counts them.
        var inScript = events.OfType<InfoMessage>().Where(m => m.BatchIndex >= 0 && StatisticsMessages.IsStatistics(m.Message)).ToList();
        Assert.Single(inScript, m => StatisticsMessages.TryParse(m.Message, out var l) && l is ExecutionTimeLine);
    }

    [Fact]
    public async Task AnEstimatedPlanRunsNoStatistics()
    {
        await using var session = await TestServer.OpenAsync();
        var events = await TestServer.RunAsync(session, "select 1 as a", new QueryRunOptions(Plan: PlanMode.Estimated, Statistics: true));

        Assert.DoesNotContain(events, e => e is InfoMessage m && StatisticsMessages.IsStatistics(m.Message));
    }
}
