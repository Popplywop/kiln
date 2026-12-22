#pragma warning disable xUnit1051

using ConsoleForge.Core;

using Kiln.Connection;
using Kiln.Data.Execution;
using Kiln.Editor;
using Kiln.Results;
using Kiln.Stats;
using Kiln.Tests.Execution;

namespace Kiln.Tests.Stats;

/// <summary>The Stats tab from a real server, through the model's own subscription. Skipped without <c>KILN_TEST_CONNECTION</c>.</summary>
public class StatsIntegrationTests
{
    private const string Join =
        "select h.SalesOrderID, d.ProductID from AdventureWorks2022.Sales.SalesOrderHeader h join AdventureWorks2022.Sales.SalesOrderDetail d on d.SalesOrderID = h.SalesOrderID where h.SalesOrderID = 43659;\n" +
        "select count(*) from AdventureWorks2022.Production.Product";

    private static async Task<KilnModel> ConnectedAsync(string script)
    {
        var session = await TestServer.OpenAsync();
        return (KilnModel.Start(new ConnectState(), EditorState.Open(null, script)) with
        {
            Screen = Screen.Main,
            Session = session,
            Info = new SessionInfo(session.Server, session.Database, session.Spid),
        }).Relayout();
    }

    private static async Task<KilnModel> PlayAsync(KilnModel model, Func<KilnModel, IMsg, IMsg?>? onMessage = null)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var (_, sub) = Assert.Single(model.Subscriptions(), s => s.Key.StartsWith("kiln/run/", StringComparison.Ordinal));
        await foreach (var msg in sub(timeout.Token))
        {
            var pending = new Queue<IMsg>([msg]);
            while (pending.Count > 0)
            {
                var next = pending.Dequeue();
                var (updated, cmd) = model.Update(next);
                model = (KilnModel)updated;
                if (onMessage?.Invoke(model, next) is { } reply) pending.Enqueue(reply);
                if (cmd is not null && next is CancelRunMsg) await cmd();
            }
        }
        Assert.Null(model.Run);
        return model;
    }

    // The session is the buffer's own: whatever a run leaves on it shows in the next one.
    private static async Task AssertQuietAsync(KilnModel m)
    {
        var next = (KilnModel)m.Update(new RunScriptMsg()).Model;
        next = next with { Editor = EditorState.Open(null, "select 1 as a") };
        next = (KilnModel)next.Update(new RunScriptMsg()).Model;
        next = await PlayAsync(next);
        Assert.False(next.Results.Stats.HasData);
        Assert.DoesNotContain(next.Results.Log, l => l.Kind == LogKind.Stats);
    }

    [Fact]
    public async Task A_join_with_statistics_on_fills_the_stats_tab_with_both_tables_and_the_times()
    {
        await TestServer.SkipUnlessAdventureWorksAsync();
        var m = await ConnectedAsync(Join);
        m = (KilnModel)m.Update(new ToggleStatisticsMsg()).Model;
        m = (KilnModel)m.Update(new RunScriptMsg()).Model;
        m = await PlayAsync(m);

        Assert.Equal(2, m.Results.Sets.Count);
        var statements = m.Results.Stats.Statements.ToList();
        Assert.Equal(2, statements.Count);
        var first = statements[0];
        Assert.Contains(first.Tables, t => t.Name == "SalesOrderHeader" && t.Logical > 0);
        Assert.Contains(first.Tables, t => t.Name == "SalesOrderDetail" && t.Logical > 0);
        Assert.NotNull(first.Execution);
        Assert.Contains(statements[1].Tables, t => t.Name == "Product");
        Assert.Equal(first.Tables.Sum(t => t.Logical), first.Total.Logical);
        Assert.Contains(m.Results.Stats.Lines, l => l.Kind == StatsLineKind.Total);
        Assert.Contains(m.Results.Log, l => l.Kind == LogKind.Stats && l.Text.StartsWith("Table 'SalesOrderHeader'", StringComparison.Ordinal));
        // Still on for the next run; off, the session is as it was.
        Assert.True(m.IncludeStatistics);
        m = (KilnModel)m.Update(new ToggleStatisticsMsg()).Model;
        await AssertQuietAsync(m);
    }

    [Fact]
    public async Task A_run_that_fails_still_leaves_the_session_without_statistics()
    {
        var m = await ConnectedAsync("select * from dbo.NoSuchTableForStats");
        m = (KilnModel)m.Update(new ToggleStatisticsMsg()).Model;
        m = (KilnModel)m.Update(new RunScriptMsg()).Model;
        m = await PlayAsync(m);

        Assert.Equal(1, m.Last!.Errors);
        m = (KilnModel)m.Update(new ToggleStatisticsMsg()).Model;
        await AssertQuietAsync(m);
    }

    [Fact]
    public async Task Cancelling_a_run_with_statistics_still_switches_them_off()
    {
        var m = await ConnectedAsync("waitfor delay '00:00:20'; select 1");
        m = (KilnModel)m.Update(new ToggleStatisticsMsg()).Model;
        m = (KilnModel)m.Update(new RunScriptMsg()).Model;
        m = await PlayAsync(m, (_, msg) => msg is RunStartedMsg ? new CancelRunMsg() : null);

        Assert.True(m.Last!.Cancelled);
        m = (KilnModel)m.Update(new ToggleStatisticsMsg()).Model;
        await AssertQuietAsync(m);
    }
}
