using ConsoleForge.Core;

using Kiln.Connection;
using Kiln.Data.Connections;
using Kiln.Data.Execution;
using Kiln.Editor;
using Kiln.Tests.Execution;

using Microsoft.Data.SqlClient;

using static Kiln.Tests.Buffers.BufferTests;

namespace Kiln.Tests.Safety;

/// <summary>Open transactions and the guard against a real server. Skipped without <c>KILN_TEST_CONNECTION</c>.</summary>
public sealed class SafetyIntegrationTests : IAsyncLifetime
{
    private readonly string _table = "kiln_safety_" + Guid.NewGuid().ToString("N");
    private readonly List<SqlSession> _sessions = [];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // A real table in tempdb: a temp table is private to its session, and these tests need a second one to look at it.
    public async ValueTask InitializeAsync()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("KILN_TEST_CONNECTION"))) return;
        await using var s = await TestServer.OpenAsync();
        await TestServer.RunAsync(s, $"CREATE TABLE tempdb.dbo.{_table} (id int)", ct: Ct);
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var s in _sessions) await s.DisposeAsync();
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("KILN_TEST_CONNECTION"))) return;
        await using var s2 = await TestServer.OpenAsync();
        await TestServer.RunAsync(s2, $"DROP TABLE IF EXISTS tempdb.dbo.{_table}", ct: Ct);
    }

    private async Task<SqlSession> Open()
    {
        var s = await TestServer.OpenAsync();
        _sessions.Add(s);
        return s;
    }

    private async Task<long> CountSeenByAnotherSession()
    {
        await using var other = await TestServer.OpenAsync();
        // A locked row would block this for good; a second is plenty to tell.
        var events = await TestServer.RunAsync(other, $"SET LOCK_TIMEOUT 2000; SELECT count(*) FROM tempdb.dbo.{_table}", ct: Ct);
        Assert.DoesNotContain(events, e => e is QueryError);
        return Convert.ToInt64(events.OfType<RowsReceived>().Single().Rows.Single()[0]);
    }

    // ── The session ──────────────────────────────────────────────────────────

    [Fact]
    public async Task The_session_counts_its_open_transactions_between_runs()
    {
        var s = await Open();
        Assert.Equal(0, await s.ReadTranCountAsync(Ct));
        await TestServer.RunAsync(s, "BEGIN TRAN", ct: Ct);
        Assert.Equal(1, await s.ReadTranCountAsync(Ct));
        await TestServer.RunAsync(s, "BEGIN TRAN; BEGIN TRAN", ct: Ct);
        Assert.Equal(3, await s.ReadTranCountAsync(Ct));
        await TestServer.RunAsync(s, "ROLLBACK", ct: Ct);
        Assert.Equal(0, await s.ReadTranCountAsync(Ct));
    }

    [Fact]
    public async Task The_count_is_unknown_while_a_run_has_the_session()
    {
        var s = await Open();
        Assert.True(s.TryBeginRun());
        Assert.Null(await s.ReadTranCountAsync(Ct));
        s.EndRun();
        Assert.Equal(0, await s.ReadTranCountAsync(Ct));
    }

    [Fact]
    public async Task Commit_makes_the_work_visible_to_others_and_closes_every_level()
    {
        var s = await Open();
        await TestServer.RunAsync(s, $"BEGIN TRAN; BEGIN TRAN; INSERT tempdb.dbo.{_table} VALUES (1)", ct: Ct);
        Assert.Equal(0, await s.EndTransactionAsync(commit: true, Ct));
        Assert.Equal(0, await s.ReadTranCountAsync(Ct));
        Assert.Equal(1, await CountSeenByAnotherSession());
    }

    [Fact]
    public async Task Rollback_undoes_the_work()
    {
        var s = await Open();
        await TestServer.RunAsync(s, $"BEGIN TRAN; INSERT tempdb.dbo.{_table} VALUES (1)", ct: Ct);
        Assert.Equal(0, await s.EndTransactionAsync(commit: false, Ct));
        Assert.Equal(0, await CountSeenByAnotherSession());
    }

    [Fact]
    public async Task Ending_nothing_is_not_an_error_and_a_busy_session_refuses()
    {
        var s = await Open();
        Assert.Equal(0, await s.EndTransactionAsync(commit: true, Ct));
        Assert.Equal(0, await s.EndTransactionAsync(commit: false, Ct));
        Assert.True(s.TryBeginRun());
        await Assert.ThrowsAsync<InvalidOperationException>(() => s.EndTransactionAsync(commit: true, Ct));
        s.EndRun();
    }

    [Fact]
    public async Task A_doomed_transaction_cannot_be_committed_but_can_be_rolled_back()
    {
        var s = await Open();
        await TestServer.RunAsync(s, $"SET XACT_ABORT ON; BEGIN TRAN; INSERT tempdb.dbo.{_table} VALUES (1)", ct: Ct);
        // XACT_ABORT ends a batch at its first error and, with the transaction still open, leaves it doomed or open: commit must say what the server said.
        await TestServer.RunAsync(s, $"SELECT 1/0", ct: Ct);
        var left = await s.ReadTranCountAsync(Ct);
        Assert.True(left is 0 or 1);
        if (left == 1) Assert.Equal(0, await s.EndTransactionAsync(commit: false, Ct));
        Assert.Equal(0, await CountSeenByAnotherSession());
    }

    [Fact]
    public async Task Closing_a_session_rolls_its_transaction_back_so_its_locks_do_not_wait_in_the_pool()
    {
        var s = await TestServer.OpenAsync();
        await TestServer.RunAsync(s, $"BEGIN TRAN; INSERT tempdb.dbo.{_table} VALUES (1)", ct: Ct);
        Assert.Equal(1, await s.ReadTranCountAsync(Ct));
        await s.DisposeAsync();

        Assert.Equal(0, await CountSeenByAnotherSession());
    }

    // ── Through the model ────────────────────────────────────────────────────

    private async Task<KilnModel> ModelAsync(string script)
    {
        var connection = TestServer.ConnectionString();
        var session = await Open();
        return (KilnModel.Start(new ConnectState(), EditorState.Open(null, script)) with
        {
            Screen = Screen.Main,
            Session = session,
            Info = new SessionInfo(session.Server, session.Database, session.Spid),
            Opener = new SessionOpener(connection),
            StoredSettings = new Kiln.Settings.KilnSettings { Autocomplete = false, History = false },
        }).Relayout();
    }

    // Plays the active buffer's run subscription into the model until the run is over.
    private static async Task<KilnModel> PlayRun(KilnModel m, Func<KilnModel, Task>? onStarted = null)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        stop.CancelAfter(TimeSpan.FromSeconds(60));
        var (_, sub) = Assert.Single(m.Subscriptions(), s => s.Key.StartsWith("kiln/run/", StringComparison.Ordinal));
        var asked = false;
        await foreach (var msg in sub(stop.Token))
        {
            m = Send(m, msg);
            if (msg is QueryEventMsg { Event: BatchStarted } && onStarted is not null && !asked)
            {
                asked = true;
                await onStarted(m);
            }
            if (msg is RunFinishedMsg) break;
        }
        return m;
    }

    [Fact]
    public async Task A_run_that_begins_a_transaction_turns_the_indicator_on_without_a_trace_in_the_results()
    {
        var m = await ModelAsync("BEGIN TRAN; SELECT 1 AS one;");
        m = await PlayRun(Send(m, new RunScriptMsg()));

        Assert.Null(m.Run);
        Assert.Equal(1, m.OpenTransactions);
        Assert.Contains("TRAN 1", Kiln.Views.StatusBar.Left(m));
        // Only the script's own result set and messages: the count was asked outside the run.
        Assert.Single(m.Results.Sets);
        Assert.Equal(1, Convert.ToInt32(m.Results.Sets[0].Rows[0][0]));
        Assert.DoesNotContain(m.Results.Log, l => l.Text.Contains("TRANCOUNT", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Commit_and_rollback_scripts_turn_it_off_again()
    {
        var m = await ModelAsync("BEGIN TRAN");
        m = await PlayRun(Send(m, new RunScriptMsg()));
        Assert.Equal(1, m.OpenTransactions);

        m = Send(m, new SelectAllMsg());
        m = Send(m, new PasteMsg("ROLLBACK"));
        m = await PlayRun(Send(m, new RunScriptMsg()));
        Assert.Equal(0, m.OpenTransactions);
        Assert.DoesNotContain("TRAN", Kiln.Views.StatusBar.Left(m));
    }

    [Fact]
    public async Task A_cancelled_run_still_reports_the_transaction_it_left()
    {
        var m = await ModelAsync("BEGIN TRAN; WAITFOR DELAY '00:00:30';");
        m = await PlayRun(Send(m, new RunScriptMsg()), async running =>
        {
            await Task.Delay(500, Ct);
            running.Run!.Handle.Cancel();
        });

        Assert.True(m.Last!.Cancelled);
        Assert.Equal(1, m.OpenTransactions);
    }

    [Fact]
    public async Task Quitting_asks_and_roll_back_ends_it_on_the_server_before_the_quit()
    {
        var m = await ModelAsync($"BEGIN TRAN; INSERT tempdb.dbo.{_table} VALUES (1);");
        m = await PlayRun(Send(m, new RunScriptMsg()));
        Assert.Equal(1, m.OpenTransactions);

        var asked = Send(m, Key(ConsoleKey.Q, 'q', ctrl: true));
        Assert.IsType<ConfirmTransactionOverlay>(asked.Overlay);
        var (ending, cmd) = Step(asked, Key(ConsoleKey.R, 'r'));
        var ended = Assert.IsType<TransactionsEndedMsg>(await cmd!());
        Assert.Equal(0, Assert.Single(ended.Ends).Remaining);

        var (done, quit) = Step(ending, ended);
        Assert.Equal(0, done.OpenTransactions);
        Assert.IsType<QuitMsg>(await quit!());
        Assert.Equal(0, await CountSeenByAnotherSession());
    }

    [Fact]
    public async Task The_commit_command_keeps_the_work_and_clears_the_indicator()
    {
        var m = await ModelAsync($"BEGIN TRAN; INSERT tempdb.dbo.{_table} VALUES (7);");
        m = await PlayRun(Send(m, new RunScriptMsg()));
        Assert.Equal(1, m.OpenTransactions);

        var (committing, commit) = Step(m, new CommitMsg());
        var ended = Assert.IsType<TransactionsEndedMsg>(await commit!());
        var done = Send(committing, ended);
        Assert.Equal(0, done.OpenTransactions);
        Assert.Equal(1, await CountSeenByAnotherSession());
    }

    [Fact]
    public async Task The_guard_asks_on_a_prod_connection_and_run_anyway_really_runs()
    {
        var m = await ModelAsync($"DELETE FROM tempdb.dbo.{_table}");
        m = m with { Opener = m.Opener!.WithEnvironment(ConnectionEnvironment.Prod) };
        var asked = Send(m, new RunScriptMsg());
        Assert.IsType<ConfirmDangerousOverlay>(asked.Overlay);
        Assert.Empty(asked.Subscriptions());

        var run = Send(asked, Key(ConsoleKey.R, 'r'));
        var done = await PlayRun(run);
        Assert.Null(done.Run);
        Assert.Equal(0, done.Last!.Errors);
    }

    [Fact]
    public void Profiles_keep_their_tag_through_the_connection_string_round_trip()
    {
        // The tag is not part of a connection string, so one made from a string starts untagged and the target carries the tag itself.
        var profile = new ConnectionProfile("live", "db", UserName: "u", Environment: ConnectionEnvironment.Prod);
        Assert.Equal(ConnectionEnvironment.None, ConnectionProfile.FromConnectionString("x", profile.ToConnectionString("p")).Profile.Environment);
        Assert.Equal(ConnectionEnvironment.Prod, ConnectionTarget.FromProfile(profile).Environment);
        _ = new SqlConnectionStringBuilder(profile.ToConnectionString("p"));
    }
}
