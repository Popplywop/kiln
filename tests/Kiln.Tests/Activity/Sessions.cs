#pragma warning disable xUnit1051

using Kiln.Tests.Execution;

using Microsoft.Data.SqlClient;

namespace Kiln.Tests.Activity;

/// <summary>Sessions of the test's own on the test server, for the activity monitor's tests.</summary>
internal static class Sessions
{
    internal static async Task<SqlConnection> OpenAsync(string? connectionString = null, string app = "Kiln activity test")
    {
        var b = new SqlConnectionStringBuilder(connectionString ?? TestServer.ConnectionString()) { ApplicationName = app, Pooling = false };
        var connection = new SqlConnection(b.ConnectionString);
        await connection.OpenAsync();
        return connection;
    }

    internal static async Task<int> SpidOf(SqlConnection c)
    {
        await using var command = new SqlCommand("select @@spid", c);
        return Convert.ToInt32(await command.ExecuteScalarAsync());
    }

    internal static async Task Exec(SqlConnection c, string sql)
    {
        await using var command = new SqlCommand(sql, c);
        await command.ExecuteNonQueryAsync();
    }

    /// <summary>A blocker holding an exclusive lock in an open transaction, and a session that waits for it.</summary>
    internal sealed class BlockedPair : IAsyncDisposable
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

}
