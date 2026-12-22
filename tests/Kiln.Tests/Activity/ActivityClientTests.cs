// Integration tests against a real server; they pass their own tokens, see QueryRunnerTests.
#pragma warning disable xUnit1051

using Kiln.Data.Activity;
using Kiln.Tests.Execution;

using Microsoft.Data.SqlClient;

namespace Kiln.Tests.Activity;

/// <summary>
/// The activity monitor's queries against a real server, with sessions of the test's own: one holds a lock in an open
/// transaction, another waits for it. Every session is closed at the end, and the lock lives in a global temp table of its
/// own name, so nothing else on the server is touched.
/// </summary>
public class ActivityClientTests
{
    private static ActivityClient Client() => new(TestServer.ConnectionString());

    private static async Task<SqlConnection> OpenAsync(string? connectionString = null, string app = "Kiln activity test")
    {
        var b = new SqlConnectionStringBuilder(connectionString ?? TestServer.ConnectionString()) { ApplicationName = app, Pooling = false };
        var connection = new SqlConnection(b.ConnectionString);
        await connection.OpenAsync();
        return connection;
    }

    private static async Task<int> SpidOf(SqlConnection c)
    {
        await using var command = new SqlCommand("select @@spid", c);
        return Convert.ToInt32(await command.ExecuteScalarAsync());
    }

    private static async Task Exec(SqlConnection c, string sql)
    {
        await using var command = new SqlCommand(sql, c);
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<ActivitySession?> WaitForAsync(ActivityClient client, int spid, Func<ActivitySession?, bool> done)
    {
        var until = DateTime.UtcNow.AddSeconds(20);
        ActivitySession? found = null;
        while (DateTime.UtcNow < until)
        {
            found = (await client.LoadAsync()).Sessions.FirstOrDefault(s => s.Spid == spid);
            if (done(found)) return found;
            await Task.Delay(100);
        }
        return found;
    }

    /// <summary>A blocker holding an exclusive lock in an open transaction, and a session that waits for it.</summary>
    private sealed class BlockedPair : IAsyncDisposable
    {
        public required SqlConnection Blocker { get; init; }
        public required SqlConnection Waiter { get; init; }
        public required int BlockerSpid { get; init; }
        public required int WaiterSpid { get; init; }
        public required Task<object?> Waiting { get; init; }

        public static async Task<BlockedPair> StartAsync(string table)
        {
            var blocker = await OpenAsync(app: "Kiln activity test blocker");
            var waiter = await OpenAsync(app: "Kiln activity test waiter");
            // Asked before the transaction: the last batch the blocker runs must be the one that took the lock.
            var blockerSpid = await SpidOf(blocker);
            await Exec(blocker, $"create table {table} (id int primary key, v int); insert {table} values (1, 10); begin transaction; update {table} set v = 11 where id = 1;");
            // Two statements, so what the monitor shows is the second one, cut from the batch by the request's offsets.
            var command = new SqlCommand($"set lock_timeout 30000; select 1 as first_statement; select v from {table} with (readcommittedlock) where id = 1;", waiter);
            var waiting = command.ExecuteScalarAsync();
            // (ExecuteScalar returns the first column of the first result set; the lock wait is in the second, which the batch runs through.)
            return new BlockedPair
            {
                Blocker = blocker, Waiter = waiter, BlockerSpid = blockerSpid, WaiterSpid = await SpidOf2(waiter, waiting), Waiting = waiting,
            };
        }

        // The waiter's connection is busy; its spid is read from the server by its application name instead.
        private static async Task<int> SpidOf2(SqlConnection waiter, Task waiting)
        {
            _ = waiting;
            await using var look = await OpenAsync(app: "Kiln activity test look");
            await using var command = new SqlCommand("select session_id from sys.dm_exec_sessions where program_name = 'Kiln activity test waiter' and login_name = SUSER_SNAME() and session_id <> @@spid order by login_time desc", look);
            var until = DateTime.UtcNow.AddSeconds(10);
            while (DateTime.UtcNow < until)
            {
                if (await command.ExecuteScalarAsync() is { } spid) return Convert.ToInt32(spid);
                await Task.Delay(50);
            }
            throw new TimeoutException("The waiting session never showed up.");
        }

        public async ValueTask DisposeAsync()
        {
            try { await Waiting.WaitAsync(TimeSpan.FromSeconds(1)); } catch { /* it ends with the lock timeout or the kill */ }
            await Blocker.DisposeAsync();
            await Waiter.DisposeAsync();
        }
    }

    [Fact]
    public async Task ToStringNeverShowsTheConnectionString() => Assert.Equal("ActivityClient", Client().ToString());

    [Fact]
    public async Task ASessionWaitingOnALockIsListedWithItsBlockerAndTheStatementItIsRunning()
    {
        var client = Client();
        var table = "##kiln_activity_" + Guid.NewGuid().ToString("N");
        await using var pair = await BlockedPair.StartAsync(table);

        var waiter = await WaitForAsync(client, pair.WaiterSpid, s => s?.BlockedBy == pair.BlockerSpid);
        Assert.NotNull(waiter);
        Assert.Equal(pair.BlockerSpid, waiter.BlockedBy);
        Assert.StartsWith("LCK_", waiter.WaitType);
        Assert.True(waiter.WaitMs >= 0);
        Assert.True(waiter.IsUserProcess);
        Assert.Equal("Kiln activity test waiter", waiter.Program);
        Assert.NotNull(waiter.Login);
        Assert.NotNull(waiter.Database);
        // Offsets: the second statement of the batch, not the first nor the whole text.
        // (the server may show the simple-parameterised form, "SELECT [v] FROM [##…] WHERE [id]=@1", so only what must be there is checked)
        Assert.StartsWith("select", waiter.Statement, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(table, waiter.Statement);
        Assert.DoesNotContain("first_statement", waiter.Statement);
        Assert.DoesNotContain("lock_timeout", waiter.Statement, StringComparison.OrdinalIgnoreCase);

        var blocker = (await client.LoadAsync()).Sessions.Single(s => s.Spid == pair.BlockerSpid);
        Assert.Equal(0, blocker.BlockedBy);
        Assert.True(blocker.OpenTransactions >= 1);
        Assert.True(blocker.IsSleeping);
        // A sleeping session shows the batch it ran last, which is how an abandoned transaction is recognised.
        Assert.Contains("update " + table, blocker.Statement, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ItsOwnConnectionIsNotInTheList()
    {
        await using var mine = await OpenAsync(app: "Kiln activity test mine");
        var spid = await SpidOf(mine);
        // The monitor connects for itself, so its own session is never there; this one is another connection and is.
        var sessions = (await Client().LoadAsync()).Sessions;
        Assert.Contains(sessions, s => s.Spid == spid);
        Assert.DoesNotContain(sessions, s => s.Program == "Kiln activity");
    }

    [Fact]
    public async Task KillingTheBlockerLetsTheWaiterThroughAndTheSessionGoes()
    {
        var client = Client();
        var table = "##kiln_activity_" + Guid.NewGuid().ToString("N");
        await using var pair = await BlockedPair.StartAsync(table);
        Assert.NotNull(await WaitForAsync(client, pair.WaiterSpid, s => s?.BlockedBy == pair.BlockerSpid));

        await client.KillAsync(pair.BlockerSpid);

        // Its transaction rolled back, so the waiter reads the value from before the update.
        Assert.Equal(1, await pair.Waiting.WaitAsync(TimeSpan.FromSeconds(20)));
        Assert.Null(await WaitForAsync(client, pair.BlockerSpid, s => s is null));
    }

    [Fact]
    public async Task KillRefusesWhatIsNotASessionIdWithoutAskingTheServer()
    {
        var client = Client();
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => client.KillAsync(0));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => client.KillAsync(-5));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => client.KillAsync(40_000));
    }

    [Fact]
    public async Task KillingASessionThatIsNotThereIsTheServersError()
    {
        var e = await Assert.ThrowsAsync<SqlException>(() => Client().KillAsync(short.MaxValue));
        Assert.Contains("not an active process ID", e.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task TheInputBufferIsTheBatchTheSessionSentLast()
    {
        await using var other = await OpenAsync(app: "Kiln activity test input");
        await Exec(other, "select 'kiln_input_marker_7' as m");
        var text = await Client().InputBufferAsync(await SpidOf(other));
        Assert.Contains("select @@spid", text ?? "");
    }

    [Fact]
    public async Task ALoginWithoutViewServerStateIsToldSoAndSeesNoSessions()
    {
        var login = "kiln_noview_" + Guid.NewGuid().ToString("N")[..12];
        var password = "Aa1!" + Guid.NewGuid().ToString("N");
        await using var admin = await OpenAsync();
        try
        {
            try { await Exec(admin, $"create login [{login}] with password = '{password}', check_policy = off"); }
            catch (SqlException e) { Assert.Skip("Cannot create a login here: " + e.Message); }

            var b = new SqlConnectionStringBuilder(TestServer.ConnectionString()) { UserID = login, Password = password, IntegratedSecurity = false };
            var snapshot = await new ActivityClient(b.ConnectionString).LoadAsync();

            Assert.False(snapshot.Permitted);
            Assert.Empty(snapshot.Sessions);
        }
        finally
        {
            try { await Exec(admin, $"drop login [{login}]"); } catch (SqlException) { /* never created */ }
        }
    }
}
