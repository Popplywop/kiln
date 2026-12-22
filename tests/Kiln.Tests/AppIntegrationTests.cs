using ConsoleForge.Core;

using Kiln.Connection;
using Kiln.Data.Execution;
using Kiln.Editor;
using Kiln.Results;
using Kiln.Tests.Execution;

namespace Kiln.Tests;

/// <summary>
/// The app against a real server: the model's own subscription and commands, with their messages
/// fed back into <c>Update</c> as the loop would. Skipped without <c>KILN_TEST_CONNECTION</c>.
/// </summary>
public class AppIntegrationTests
{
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

    /// <summary>
    /// Plays the loop for a started run: starts the subscription the model asks for and feeds every
    /// message it produces to <c>Update</c> until the run ends. <paramref name="onMessage"/> may answer
    /// with a command's message, as a key press would.
    /// </summary>
    private static async Task<KilnModel> PlayAsync(KilnModel model, Func<KilnModel, IMsg, IMsg?>? onMessage = null)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var (key, sub) = Assert.Single(model.Subscriptions(), s => s.Key.StartsWith("kiln/run/", StringComparison.Ordinal));
        Assert.Contains(model.Subscriptions(), s => s.Key == "kiln/clock");
        await foreach (var msg in sub(timeout.Token))
        {
            var pending = new Queue<IMsg>([msg]);
            while (pending.Count > 0)
            {
                var next = pending.Dequeue();
                var (updated, cmd) = model.Update(next);
                model = (KilnModel)updated;
                if (onMessage?.Invoke(model, next) is { } reply) pending.Enqueue(reply);
                if (cmd is not null && next is CancelRunMsg) await cmd(); // the cancel command is the only one the test runs
            }
        }
        Assert.Null(model.Run);
        Assert.Empty(model.Subscriptions());
        return model;
    }

    [Fact]
    public async Task Running_the_script_streams_results_and_messages_into_the_model()
    {
        var m = await ConnectedAsync("PRINT 'hello';\nSELECT 1 AS a, 'x' AS b;\nSELECT 2 AS c;\nRAISERROR('boom', 16, 1);");
        m = (KilnModel)m.Update(new RunScriptMsg()).Model;
        Assert.NotNull(m.Run);
        m = await PlayAsync(m);

        Assert.Equal(2, m.Results.Sets.Count);
        Assert.Equal(["a", "b"], m.Results.Sets[0].Columns.Select(c => c.Name));
        Assert.Equal(1, m.Results.Sets[0].Rows[0][0]);
        Assert.Contains(m.Results.Log, l => l.Text == "hello");
        Assert.Contains(m.Results.Log, l => l.Text.StartsWith("Msg 50000, Level 16", StringComparison.Ordinal) && l.Text.EndsWith("Line 4", StringComparison.Ordinal));
        Assert.Equal(1, m.Last!.Errors);
        Assert.Equal(2, m.Last.Rows);
        Assert.False(m.Last.Cancelled);
        Assert.Equal(ResultsTab.Results, m.Results.Tab);
    }

    [Fact]
    public async Task Running_a_statement_runs_only_that_statement_with_its_line_numbers()
    {
        var m = await ConnectedAsync("SELECT 1 AS first;\n\nRAISERROR('second', 16, 1);\nSELECT 3 AS third;");
        m = m with { Editor = m.Editor.With(new TextAreaState(m.Editor.Text.Lines, 2, 3), out _) };
        m = (KilnModel)m.Update(new RunStatementMsg()).Model;
        m = await PlayAsync(m);

        Assert.Empty(m.Results.Sets);
        Assert.Equal(ResultsTab.Messages, m.Results.Tab);
        Assert.Contains(m.Results.Log, l => l.Text.EndsWith("Line 3", StringComparison.Ordinal));
        Assert.Contains(m.Results.Log, l => l.Text == "second");
    }

    [Fact]
    public async Task A_large_result_streams_in_while_updates_keep_flowing()
    {
        var m = await ConnectedAsync("SELECT TOP (150000) a.object_id, a.name FROM sys.all_objects a CROSS JOIN sys.all_objects b;");
        m = (KilnModel)m.Update(new RunScriptMsg()).Model;
        var updates = 0;
        m = await PlayAsync(m, (_, msg) => { if (msg is QueryEventMsg { Event: RowsReceived }) updates++; return null; });

        Assert.Equal(150_000, m.Results.Sets[0].Rows.Count);
        Assert.True(updates > 1, "rows should arrive in several batches");
        Assert.Equal(150_000, m.Results.Sets[0].Grid.RowCount);
    }

    [Fact]
    public async Task Cancelling_stops_a_waiting_query_and_the_session_is_free_afterwards()
    {
        var m = await ConnectedAsync("WAITFOR DELAY '00:00:30'; SELECT 1;");
        m = (KilnModel)m.Update(new RunScriptMsg()).Model;
        var started = System.Diagnostics.Stopwatch.StartNew();
        m = await PlayAsync(m, (_, msg) => msg is RunStartedMsg ? new CancelRunMsg() : null);

        Assert.True(started.Elapsed < TimeSpan.FromSeconds(15), "cancel should not wait for the WAITFOR");
        Assert.True(m.Last!.Cancelled);
        Assert.Equal(ResultsTab.Messages, m.Results.Tab);

        // The same session runs again.
        m = m with { Editor = EditorState.Open(null, "SELECT 7 AS n") };
        m = (KilnModel)m.Update(new RunScriptMsg()).Model;
        m = await PlayAsync(m);
        Assert.Equal(7, m.Results.Sets[0].Rows[0][0]);
    }

    [Fact]
    public async Task Use_changes_the_database_shown_in_the_status_bar()
    {
        var m = await ConnectedAsync("USE tempdb;");
        m = (KilnModel)m.Update(new RunScriptMsg()).Model;
        m = await PlayAsync(m);
        Assert.Equal("tempdb", m.Info!.Database);
    }

    [Fact]
    public async Task The_connect_command_opens_a_session_or_reports_the_servers_message()
    {
        var connection = Environment.GetEnvironmentVariable("KILN_TEST_CONNECTION");
        Assert.SkipWhen(string.IsNullOrWhiteSpace(connection), "KILN_TEST_CONNECTION is not set; integration tests need a SQL Server.");

        var good = ConnectionTarget.FromConnectionString(connection!);
        var ok = Assert.IsType<ConnectedMsg>(await Commands.Connect(good, 3)());
        Assert.Equal(3, ok.Attempt);
        Assert.True(ok.Info.Spid > 0);
        await ok.Session.DisposeAsync();

        var bad = ConnectionTarget.FromConnectionString(connection!).WithPassword("definitely-not-the-password");
        var failed = Assert.IsType<ConnectFailedMsg>(await Commands.Connect(bad, 4)());
        Assert.Contains("Login failed", failed.Error);
        Assert.DoesNotContain("definitely-not-the-password", failed.Error);
    }

    private const string AdventureWorksJoin =
        "SELECT p.Name, SUM(d.LineTotal) AS Total FROM AdventureWorks2022.Sales.SalesOrderHeader h "
        + "JOIN AdventureWorks2022.Sales.SalesOrderDetail d ON d.SalesOrderID = h.SalesOrderID "
        + "JOIN AdventureWorks2022.Production.Product p ON p.ProductID = d.ProductID GROUP BY p.Name";

    private static async Task AssertPlainSessionAsync(KilnModel m)
    {
        var events = await TestServer.RunAsync(m.Session!, "select 7 as seven");
        Assert.Equal(7, Assert.Single(events.OfType<RowsReceived>()).Rows.Single()[0]);
    }

    [Fact]
    public async Task The_estimated_plan_of_a_join_lands_in_the_plan_tab_and_the_session_is_left_alone()
    {
        await TestServer.SkipUnlessAdventureWorksAsync();
        var m = await ConnectedAsync(AdventureWorksJoin);
        m = (KilnModel)m.Update(new EstimatedPlanMsg()).Model;
        m = await PlayAsync(m);

        Assert.Empty(m.Results.Sets);
        Assert.Equal(ResultsTab.Plan, m.Results.Tab);
        var statement = Assert.Single(m.Results.Plan.Documents.Single().Statements);
        var ops = statement.Root!.Descendants().Select(o => o.PhysicalOp).ToList();
        Assert.Contains(ops, o => o.StartsWith("Hash Match", StringComparison.Ordinal) || o.StartsWith("Merge Join", StringComparison.Ordinal) || o.StartsWith("Nested Loops", StringComparison.Ordinal));
        Assert.Contains(ops, o => o.Contains("Scan", StringComparison.Ordinal));
        Assert.Equal(100, statement.Root.Descendants().Sum(o => o.CostPercent), 6);
        Assert.False(statement.IsActual);
        Assert.DoesNotContain(m.Results.Log, l => l.Text.Contains("row affected", StringComparison.Ordinal));
        await AssertPlainSessionAsync(m);
    }

    [Fact]
    public async Task The_actual_plan_comes_with_the_rows_and_the_runtime_counts()
    {
        await TestServer.SkipUnlessAdventureWorksAsync();
        var m = await ConnectedAsync(AdventureWorksJoin);
        m = (KilnModel)m.Update(new ToggleActualPlanMsg()).Model;
        m = (KilnModel)m.Update(new RunScriptMsg()).Model;
        m = await PlayAsync(m);

        var set = Assert.Single(m.Results.Sets);
        Assert.Equal(266, set.Rows.Count);
        Assert.Equal(ResultsTab.Results, m.Results.Tab);
        var statement = Assert.Single(m.Results.Plan.Documents.Single().Statements);
        Assert.True(statement.IsActual);
        Assert.Equal(266, statement.Root!.ActualRows);
        Assert.All(statement.Root.Descendants().Where(o => o.HasActual), o => Assert.True(o.ActualExecutions >= 1));
        // Still on: the next run brings its own plan. And a run without the setting leaves the session as it was.
        Assert.True(m.IncludeActualPlan);
        m = (KilnModel)m.Update(new ToggleActualPlanMsg()).Model;
        await AssertPlainSessionAsync(m);
    }

    [Fact]
    public async Task Cancelling_an_actual_plan_run_straight_after_it_started_leaves_the_session_out_of_showplan_mode()
    {
        var m = await ConnectedAsync("waitfor delay '00:00:20'; " + AdventureWorksJoin);
        m = (KilnModel)m.Update(new ToggleActualPlanMsg()).Model;
        m = (KilnModel)m.Update(new RunScriptMsg()).Model;
        m = await PlayAsync(m, (model, msg) => msg is RunStartedMsg ? new CancelRunMsg() : null);

        Assert.True(m.Last!.Cancelled);
        await AssertPlainSessionAsync(m);
    }
}
