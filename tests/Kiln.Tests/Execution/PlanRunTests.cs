#pragma warning disable xUnit1051

using Kiln.Data.Execution;
using Kiln.Data.Plans;

namespace Kiln.Tests.Execution;

/// <summary>Plans from a real server: the estimated plan of a join, the actual plan with its counters, and the session left as it was.</summary>
public class PlanRunTests
{
    private const string Join =
        "select h.SalesOrderID, d.ProductID from AdventureWorks2022.Sales.SalesOrderHeader h join AdventureWorks2022.Sales.SalesOrderDetail d on d.SalesOrderID = h.SalesOrderID where h.SalesOrderID = 43659";

    private static List<string> PlanXml(IEnumerable<QueryEvent> events)
    {
        var planSets = events.OfType<ResultSetStarted>()
            .Where(s => s.Columns is [{ Name: ShowPlanParser.ResultColumn }]).Select(s => s.ResultSetIndex).ToHashSet();
        return [.. events.OfType<RowsReceived>().Where(r => planSets.Contains(r.ResultSetIndex)).SelectMany(r => r.Rows).Select(r => (string)r[0]!)];
    }

    private static async Task AssertSessionIsPlain(SqlSession session)
    {
        var events = await TestServer.RunAsync(session, "select 42 as answer");
        var set = Assert.Single(events.OfType<ResultSetStarted>());
        Assert.Equal("answer", set.Columns[0].Name);
        Assert.Equal(42, events.OfType<RowsReceived>().Single().Rows.Single()[0]);
    }

    [Fact]
    public async Task EstimatedPlanOfAJoinComesBackAsXmlAndRunsNothing()
    {
        await TestServer.SkipUnlessAdventureWorksAsync();
        await using var session = await TestServer.OpenAsync();
        var events = await TestServer.RunAsync(session, Join, new QueryRunOptions(Plan: PlanMode.Estimated));

        Assert.IsType<QueryCompleted>(events[^1]);
        Assert.DoesNotContain(events, e => e is QueryError);
        var xml = Assert.Single(PlanXml(events));
        var statement = ShowPlanParser.Parse(xml).Statements.Single();
        var ops = statement.Root!.Descendants().Select(o => o.PhysicalOp).ToList();
        Assert.Contains("Nested Loops", ops);
        Assert.Contains("Clustered Index Seek", ops);
        Assert.False(statement.IsActual);
        // Only the plan set came back: the query itself did not run.
        Assert.Single(events.OfType<ResultSetStarted>());
        await AssertSessionIsPlain(session);
    }

    [Fact]
    public async Task ActualPlanCarriesRowCountsNextToTheRows()
    {
        await TestServer.SkipUnlessAdventureWorksAsync();
        await using var session = await TestServer.OpenAsync();
        var events = await TestServer.RunAsync(session, Join, new QueryRunOptions(Plan: PlanMode.Actual));

        var sets = events.OfType<ResultSetStarted>().ToList();
        Assert.Equal(2, sets.Count);
        Assert.Equal("SalesOrderID", sets[0].Columns[0].Name);
        var statement = ShowPlanParser.Parse(Assert.Single(PlanXml(events))).Statements.Single();
        Assert.True(statement.IsActual);
        Assert.Equal(events.OfType<ResultSetCompleted>().First().RowCount, statement.Root!.ActualRows);
        await AssertSessionIsPlain(session);
    }

    [Fact]
    public async Task AnErrorInAnEstimatedRunStillSwitchesShowplanOff()
    {
        await using var session = await TestServer.OpenAsync();
        var events = await TestServer.RunAsync(session, "select * from dbo.NoSuchTableForPlans", new QueryRunOptions(Plan: PlanMode.Estimated));

        Assert.Contains(events, e => e is QueryError { Number: 208 });
        await AssertSessionIsPlain(session);
    }

    [Fact]
    public async Task CancellingAnActualRunStillSwitchesStatisticsXmlOff()
    {
        await using var session = await TestServer.OpenAsync();
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(400));
        var events = await TestServer.RunAsync(session, "waitfor delay '00:00:30'; select 1 as a", new QueryRunOptions(Plan: PlanMode.Actual), cts.Token);

        Assert.IsType<QueryCancelled>(events[^1]);
        await AssertSessionIsPlain(session);
    }

    [Fact]
    public async Task RunsWithoutAPlanModeDoNotSwitchAnything()
    {
        await using var session = await TestServer.OpenAsync();
        var events = await TestServer.RunAsync(session, "select 1 as a");
        Assert.Empty(PlanXml(events));
    }
}
