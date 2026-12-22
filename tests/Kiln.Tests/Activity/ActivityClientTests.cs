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

    [Fact]
    public async Task ToStringNeverShowsTheConnectionString() => Assert.Equal("ActivityClient", Client().ToString());

    [Fact]
    public async Task ASessionWaitingOnALockIsListedWithItsBlockerAndTheStatementItIsRunning()
    {
        var client = Client();
        var table = "##kiln_activity_" + Guid.NewGuid().ToString("N");
        await using var pair = await Sessions.BlockedPair.StartAsync(table);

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
    public async Task TheServersOwnSessionsAreListedAndMarked()
    {
        // Their last request may never have ended (1900-01-01), which an idle time worked out in seconds overflows on.
        var sessions = (await Client().LoadAsync()).Sessions;
        Assert.Contains(sessions, s => !s.IsUserProcess);
        Assert.All(sessions, s => Assert.True(s.ElapsedMs >= 0));
    }

    [Fact]
    public async Task ItsOwnConnectionIsNotInTheList()
    {
        await using var mine = await Sessions.OpenAsync(app: "Kiln activity test mine");
        var spid = await Sessions.SpidOf(mine);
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
        await using var pair = await Sessions.BlockedPair.StartAsync(table);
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
        await using var other = await Sessions.OpenAsync(app: "Kiln activity test input");
        await Sessions.Exec(other, "select 'kiln_input_marker_7' as m");
        var text = await Client().InputBufferAsync(await Sessions.SpidOf(other));
        Assert.Contains("select @@spid", text ?? "");
    }

    [Fact]
    public async Task ALoginWithoutViewServerStateIsToldSoAndSeesNoSessions()
    {
        var login = "kiln_noview_" + Guid.NewGuid().ToString("N")[..12];
        var password = "Aa1!" + Guid.NewGuid().ToString("N");
        await using var admin = await Sessions.OpenAsync();
        try
        {
            try { await Sessions.Exec(admin, $"create login [{login}] with password = '{password}', check_policy = off"); }
            catch (SqlException e) { Assert.Skip("Cannot create a login here: " + e.Message); }

            var b = new SqlConnectionStringBuilder(TestServer.ConnectionString()) { UserID = login, Password = password, IntegratedSecurity = false, Pooling = false };
            var snapshot = await new ActivityClient(b.ConnectionString).LoadAsync();

            Assert.False(snapshot.Permitted);
            Assert.Empty(snapshot.Sessions);
        }
        finally
        {
            try { await Sessions.Exec(admin, $"drop login [{login}]"); } catch (SqlException) { /* never created */ }
        }
    }
}
