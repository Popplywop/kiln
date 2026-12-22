#pragma warning disable xUnit1051

using System.Diagnostics;

using ConsoleForge.Core;

using Kiln.Connection;
using Kiln.Data.Execution;
using Kiln.Editor;
using Kiln.Results;
using Kiln.Running;
using Kiln.Settings;

namespace Kiln.Tests.Execution;

/// <summary>The timeout and the row cap against a real server. Skipped without <c>KILN_TEST_CONNECTION</c>.</summary>
public class RunLimitsIntegrationTests
{
    private const string BigSelect = "SELECT TOP (5000) a.object_id AS id FROM sys.all_objects a CROSS JOIN sys.all_objects b";

    // ── The runner ───────────────────────────────────────────────────────────

    [Fact]
    public async Task A_timeout_is_reported_as_that_within_about_the_time_it_was_given()
    {
        await using var session = await TestServer.OpenAsync();
        var watch = Stopwatch.StartNew();
        var events = await TestServer.RunAsync(session, "WAITFOR DELAY '00:00:10'; SELECT 1 AS never;", new QueryRunOptions(CommandTimeoutSeconds: 1));
        watch.Stop();

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(4), $"took {watch.Elapsed}");
        var error = Assert.Single(events.OfType<QueryError>());
        Assert.Equal("Query timed out after 1 s.", error.Message);
        Assert.Empty(events.OfType<ResultSetStarted>());
        Assert.IsType<QueryCompleted>(events[^1]);
        Assert.Equal(1, ((QueryCompleted)events[^1]).ErrorCount);
    }

    [Fact]
    public async Task A_later_batch_still_runs_after_one_timed_out_and_the_session_is_usable()
    {
        await using var session = await TestServer.OpenAsync();
        var events = await TestServer.RunAsync(session, "WAITFOR DELAY '00:00:10'\nGO\nSELECT 2 AS after", new QueryRunOptions(CommandTimeoutSeconds: 1));
        Assert.Single(events.OfType<QueryError>());
        Assert.Equal(2, events.OfType<RowsReceived>().Single().Rows.Single()[0]);

        // And on its own afterwards, with no limit.
        var again = await TestServer.RunAsync(session, "SELECT 3");
        Assert.Equal(3, again.OfType<RowsReceived>().Single().Rows.Single()[0]);
    }

    [Fact]
    public async Task A_query_that_finishes_in_time_is_not_touched()
    {
        await using var session = await TestServer.OpenAsync();
        var events = await TestServer.RunAsync(session, "WAITFOR DELAY '00:00:01'; SELECT 1", new QueryRunOptions(CommandTimeoutSeconds: 30));
        Assert.Empty(events.OfType<QueryError>());
        Assert.Single(events.OfType<RowsReceived>());
    }

    [Fact]
    public async Task The_cap_keeps_that_many_rows_and_says_it_cut_the_set()
    {
        await using var session = await TestServer.OpenAsync();
        var events = await TestServer.RunAsync(session, BigSelect, new QueryRunOptions(MaxRows: 1000));

        Assert.Equal(1000, events.OfType<RowsReceived>().Sum(r => r.Rows.Count));
        var truncated = Assert.Single(events.OfType<ResultSetTruncated>());
        Assert.Equal(1000, truncated.Limit);
        Assert.Equal(1000L, Assert.Single(events.OfType<ResultSetCompleted>()).RowCount);
        // The server counted all of them, and said so.
        Assert.Equal(5000L, Assert.Single(events.OfType<RecordsAffected>()).Count);
        Assert.Empty(events.OfType<QueryError>());
        Assert.IsType<QueryCompleted>(events[^1]);
    }

    [Fact]
    public async Task A_set_exactly_the_size_of_the_cap_is_not_cut()
    {
        await using var session = await TestServer.OpenAsync();
        var events = await TestServer.RunAsync(session, "SELECT TOP (10) a.object_id FROM sys.all_objects a", new QueryRunOptions(MaxRows: 10));
        Assert.Equal(10, events.OfType<RowsReceived>().Sum(r => r.Rows.Count));
        Assert.Empty(events.OfType<ResultSetTruncated>());
    }

    [Fact]
    public async Task Statements_after_the_cut_one_still_run_and_the_cap_is_per_result_set()
    {
        await using var session = await TestServer.OpenAsync();
        var script = BigSelect + "; SELECT 'after' AS x; " + BigSelect + "; PRINT 'printed after';";
        var events = await TestServer.RunAsync(session, script, new QueryRunOptions(MaxRows: 50));

        var sets = events.OfType<ResultSetCompleted>().ToList();
        Assert.Equal([50L, 1L, 50L], sets.Select(s => s.RowCount));
        Assert.Equal([0, 2], events.OfType<ResultSetTruncated>().Select(t => t.ResultSetIndex));
        Assert.Contains(events.OfType<InfoMessage>(), m => m.Message == "printed after");
    }

    [Fact]
    public async Task A_cut_does_not_cancel_a_following_write()
    {
        await using var session = await TestServer.OpenAsync();
        var script = BigSelect + "; CREATE TABLE #kept (n int); INSERT #kept VALUES (1); SELECT COUNT(*) AS n FROM #kept;";
        var events = await TestServer.RunAsync(session, script, new QueryRunOptions(MaxRows: 5));
        var last = events.OfType<RowsReceived>().Last();
        Assert.Equal(1, last.Rows.Single()[0]);
    }

    [Fact]
    public async Task Adventure_works_sales_order_detail_is_cut_to_a_thousand_rows()
    {
        await TestServer.SkipUnlessAdventureWorksAsync();
        await using var session = await TestServer.OpenAsync();
        var events = await TestServer.RunAsync(session,
            "SELECT * FROM AdventureWorks2022.Sales.SalesOrderDetail; SELECT 'next' AS marker;", new QueryRunOptions(MaxRows: 1000));

        Assert.Equal(1000, events.OfType<RowsReceived>().Where(r => r.ResultSetIndex == 0).Sum(r => r.Rows.Count));
        Assert.Single(events.OfType<ResultSetTruncated>());
        Assert.Equal("next", events.OfType<RowsReceived>().Single(r => r.ResultSetIndex == 1).Rows.Single()[0]);
        Assert.True(events.OfType<RecordsAffected>().First().Count > 1000);
    }

    // ── The app: the model's own subscription ────────────────────────────────

    private static async Task<KilnModel> RunAsync(KilnSettings settings, string script, RunLimits? buffer = null)
    {
        var session = await TestServer.OpenAsync();
        var m = (KilnModel.Start(new ConnectState(), EditorState.Open(null, script) with { Limits = buffer }) with
        {
            Screen = Screen.Main,
            Session = session,
            Info = new SessionInfo(session.Server, session.Database, session.Spid),
            StoredSettings = settings,
        }).Relayout();
        m = (KilnModel)m.Update(new RunScriptMsg()).Model;
        Assert.NotNull(m.Run);

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var (_, sub) = Assert.Single(m.Subscriptions(), s => s.Key.StartsWith("kiln/run/", StringComparison.Ordinal));
        await foreach (var msg in sub(timeout.Token)) m = (KilnModel)m.Update(msg).Model;
        Assert.Null(m.Run);
        return m;
    }

    [Fact]
    public async Task The_settings_cap_reaches_the_grid_and_the_messages_tab()
    {
        var m = await RunAsync(new KilnSettings { MaxRows = 200 }, BigSelect + "; SELECT 7 AS n;");
        Assert.Equal(200, m.Results.Sets[0].Rows.Count);
        Assert.Equal(7, m.Results.Sets[1].Rows[0][0]);
        Assert.Contains(m.Results.Log, l => l.Text == "Showing first 200 rows of result set 1 (maxRows); the rest were not loaded.");
        Assert.Equal(0, m.Last!.Errors);
    }

    [Fact]
    public async Task The_buffers_own_cap_beats_the_settings()
    {
        var m = await RunAsync(new KilnSettings { MaxRows = 200 }, BigSelect, new RunLimits(MaxRows: 10));
        Assert.Equal(10, m.Results.Sets[0].Rows.Count);
        var unlimited = await RunAsync(new KilnSettings { MaxRows = 200 }, BigSelect, new RunLimits(MaxRows: 0));
        Assert.Equal(5000, unlimited.Results.Sets[0].Rows.Count);
    }

    [Fact]
    public async Task A_timeout_from_the_settings_shows_in_the_messages_and_counts_as_an_error()
    {
        var watch = Stopwatch.StartNew();
        var m = await RunAsync(new KilnSettings { QueryTimeoutSeconds = 1 }, "WAITFOR DELAY '00:00:10'");
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5), $"took {watch.Elapsed}");
        Assert.Contains(m.Results.Log, l => l.Text == "Query timed out after 1 s.");
        Assert.Equal(1, m.Last!.Errors);
        Assert.Equal(ResultsTab.Messages, m.Results.Tab);
    }
}
