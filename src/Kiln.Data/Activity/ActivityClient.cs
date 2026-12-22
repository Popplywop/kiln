using System.Globalization;

using Microsoft.Data.SqlClient;

namespace Kiln.Data.Activity;

/// <summary>
/// Reads who is doing what on a server: sessions, their requests and what blocks them, from the dynamic management
/// views. Like the catalog client it opens a connection of its own for each call, so a query running in a buffer
/// cannot delay it (it is often the very thing being looked at), and it never touches the buffer's session.
/// The queries are fixed text; the one command that takes a number, <c>KILL</c>, is built from an <see cref="int"/> (see <see cref="KillAsync"/>).
/// The connection string can hold a password, so the type never prints it.
/// </summary>
public sealed class ActivityClient
{
    /// <summary>Longest statement text kept per session; the rest is cut so a batch of megabytes does not travel every five seconds.</summary>
    public const int TextLimit = 20_000;

    private readonly string _connectionString;

    /// <summary>A client for the server <paramref name="connectionString"/> names.</summary>
    public ActivityClient(string connectionString)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        var b = new SqlConnectionStringBuilder(connectionString);
        // So its own connections are recognisable in the list they produce.
        b.ApplicationName = (string.IsNullOrWhiteSpace(b.ApplicationName) ? "Kiln" : b.ApplicationName) + " activity";
        _connectionString = b.ConnectionString;
    }

    /// <inheritdoc/>
    public override string ToString() => nameof(ActivityClient);

    // Whether this login may see other sessions. Without the permission the views answer with the caller's own session
    // and no error, which would pass for a quiet server. The names differ by version: VIEW SERVER PERFORMANCE STATE came
    // with SQL Server 2022 (and is enough there), and Azure SQL Database has VIEW DATABASE STATE. HAS_PERMS_BY_NAME gives NULL
    // for a name the server does not know.
    private const string PermissionSql = """
        SELECT CAST(CASE WHEN COALESCE(HAS_PERMS_BY_NAME(NULL, NULL, 'VIEW SERVER STATE'), 0) = 1
                           OR COALESCE(HAS_PERMS_BY_NAME(NULL, NULL, 'VIEW SERVER PERFORMANCE STATE'), 0) = 1
                           OR COALESCE(HAS_PERMS_BY_NAME(DB_NAME(), 'DATABASE', 'VIEW DATABASE STATE'), 0) = 1
                         THEN 1 ELSE 0 END AS bit)
        """;

    // A session that never finished a request has 1900-01-01 as its last end, which DATEDIFF(SECOND) overflows on, so its idle time is 0.
    // One row per session. The request is the session's first (MARS can have several). A blocked request names its
    // blocker itself; the waiting tasks fill in for a parallel query whose workers wait while the request does not. A
    // negative blocking id is a code (-2 orphaned transaction, -4 latch with an unknown owner), not a session, and a
    // session that "blocks itself" is a parallel query waiting on its own workers: neither is blocking. The statement of a
    // running request is cut from its batch by the request's offsets (bytes of UTF-16, -1 for the end); a sleeping session has no
    // request, so its text is the batch it ran last, which is what a forgotten open transaction is found by.
    private const string SessionsSql = """
        SELECT s.session_id, s.is_user_process, s.login_name, s.host_name, s.program_name,
               DB_NAME(COALESCE(r.database_id, s.database_id)),
               COALESCE(r.status, s.status), r.command,
               COALESCE(r.wait_type, w.wait_type),
               CAST(COALESCE(r.wait_time, w.wait_duration_ms, 0) AS bigint),
               CASE WHEN r.blocking_session_id > 0 AND r.blocking_session_id <> s.session_id THEN r.blocking_session_id
                    WHEN w.blocking_session_id > 0 AND w.blocking_session_id <> s.session_id THEN w.blocking_session_id
                    ELSE 0 END,
               CAST(COALESCE(r.cpu_time, s.cpu_time) AS bigint),
               CAST(COALESCE(r.logical_reads, s.logical_reads) AS bigint),
               CASE WHEN r.session_id IS NOT NULL THEN CAST(r.total_elapsed_time AS bigint)
                    WHEN s.last_request_end_time >= '19900101' THEN CAST(DATEDIFF(SECOND, s.last_request_end_time, GETDATE()) AS bigint) * 1000
                    ELSE 0 END,
               s.open_transaction_count,
               r.wait_resource,
               CASE WHEN r.sql_handle IS NOT NULL THEN
                        SUBSTRING(t.text, r.statement_start_offset / 2 + 1,
                                  CASE WHEN r.statement_end_offset = -1 THEN @limit
                                       WHEN (r.statement_end_offset - r.statement_start_offset) / 2 + 1 > @limit THEN @limit
                                       ELSE (r.statement_end_offset - r.statement_start_offset) / 2 + 1 END)
                    ELSE LEFT(t.text, @limit) END
        FROM sys.dm_exec_sessions AS s
        OUTER APPLY (SELECT TOP (1) r1.* FROM sys.dm_exec_requests AS r1 WHERE r1.session_id = s.session_id ORDER BY r1.request_id) AS r
        LEFT JOIN sys.dm_exec_connections AS c ON c.session_id = s.session_id AND c.parent_connection_id IS NULL
        OUTER APPLY (SELECT TOP (1) wt.wait_type, wt.wait_duration_ms, wt.blocking_session_id
                     FROM sys.dm_os_waiting_tasks AS wt
                     WHERE wt.session_id = s.session_id AND wt.blocking_session_id > 0 AND wt.blocking_session_id <> wt.session_id
                     ORDER BY wt.wait_duration_ms DESC) AS w
        OUTER APPLY sys.dm_exec_sql_text(COALESCE(r.sql_handle, c.most_recent_sql_handle)) AS t
        WHERE s.session_id <> @@SPID
        ORDER BY s.session_id
        """;

    /// <summary>The sessions now. A login without VIEW SERVER STATE gets <see cref="ActivitySnapshot.Permitted"/> false and no sessions.</summary>
    public async Task<ActivitySnapshot> LoadAsync(CancellationToken ct = default)
    {
        await using var connection = await OpenAsync(ct).ConfigureAwait(false);
        await using (var permission = new SqlCommand(PermissionSql, connection))
        {
            if (await permission.ExecuteScalarAsync(ct).ConfigureAwait(false) is not true) return new ActivitySnapshot([], Permitted: false);
        }

        await using var command = new SqlCommand(SessionsSql, connection) { CommandTimeout = 30 };
        command.Parameters.Add(new SqlParameter("@limit", System.Data.SqlDbType.Int) { Value = TextLimit });
        var sessions = new List<ActivitySession>();
        try
        {
            await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                sessions.Add(new ActivitySession(
                    Spid: Number(reader, 0), IsUserProcess: reader.GetBoolean(1), Login: Text(reader, 2), Host: Text(reader, 3), Program: Text(reader, 4),
                    Database: Text(reader, 5), Status: Text(reader, 6) ?? "", Command: Text(reader, 7), WaitType: Text(reader, 8), WaitMs: reader.GetInt64(9),
                    BlockedBy: Number(reader, 10), CpuMs: reader.GetInt64(11), Reads: reader.GetInt64(12), ElapsedMs: Math.Max(0, reader.IsDBNull(13) ? 0 : reader.GetInt64(13)),
                    OpenTransactions: reader.IsDBNull(14) ? 0 : Number(reader, 14), WaitResource: Text(reader, 15), Statement: Text(reader, 16)));
            }
        }
        catch (SqlException e) when (e.Number is 297 or 300 or 371)
        {
            // The permission check said yes and a view said no (a login granted on one but not the other).
            return new ActivitySnapshot([], Permitted: false);
        }
        return new ActivitySnapshot(sessions);
    }

    /// <summary>
    /// What session <paramref name="spid"/> last sent to the server, as <c>sys.dm_exec_input_buffer</c> has it (the batch, not
    /// the statement; at most 4000 characters), or null when it has none.
    /// </summary>
    public async Task<string?> InputBufferAsync(int spid, CancellationToken ct = default)
    {
        await using var connection = await OpenAsync(ct).ConfigureAwait(false);
        await using var command = new SqlCommand("SELECT event_info FROM sys.dm_exec_input_buffer(@spid, NULL)", connection);
        command.Parameters.Add(new SqlParameter("@spid", System.Data.SqlDbType.Int) { Value = spid });
        return await command.ExecuteScalarAsync(ct).ConfigureAwait(false) as string;
    }

    /// <summary>
    /// Ends session <paramref name="spid"/>, rolling its open transaction back. The server's refusal (no
    /// permission, a system session, no such session) arrives as the <see cref="SqlException"/> it is.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="spid"/> is not a session id.</exception>
    public async Task KillAsync(int spid, CancellationToken ct = default)
    {
        // The id of a session SQL Server hands out is a smallint.
        if (spid is < 1 or > short.MaxValue) throw new ArgumentOutOfRangeException(nameof(spid), "Not a session id.");
        await using var connection = await OpenAsync(ct).ConfigureAwait(false);
        // KILL takes a literal and no parameter (it is a statement, not an expression), so the number is written into the
        // text. It cannot carry anything else: it is an int, printed as digits with the invariant culture.
        await using var command = new SqlCommand("KILL " + spid.ToString(CultureInfo.InvariantCulture), connection);
        await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private async Task<SqlConnection> OpenAsync(CancellationToken ct)
    {
        var connection = new SqlConnection(_connectionString);
        try
        {
            await connection.OpenAsync(ct).ConfigureAwait(false);
            return connection;
        }
        catch
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    // smallint, or int once a CASE has widened it: the caller does not care which.
    private static int Number(SqlDataReader reader, int i) => Convert.ToInt32(reader.GetValue(i), CultureInfo.InvariantCulture);

    private static string? Text(SqlDataReader reader, int i) => reader.IsDBNull(i) ? null : reader.GetString(i);
}
