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
}
