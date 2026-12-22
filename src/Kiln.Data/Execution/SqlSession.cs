using Kiln.Data.Connections;

using Microsoft.Data.SqlClient;

namespace Kiln.Data.Execution;

/// <summary>
/// One open connection, like an SSMS query tab. It stays open between runs, so temp tables,
/// <c>SET</c> options, the current database and open transactions carry over from one run to the next.
/// Runs on one session do not overlap; start the next after the previous event stream ended.
/// </summary>
public sealed class SqlSession : IAsyncDisposable
{
    private int _running;
    private int _disposed;

    // Internal so a test can stand in a session that was never opened; real ones come from OpenAsync.
    internal SqlSession(SqlConnection connection, string connectionString)
    {
        Connection = connection;
        ConnectionString = connectionString;
    }

    // Held so a cancel can look at the server from a second connection. Never logged or shown.
    internal string ConnectionString { get; }

    internal SqlConnection Connection { get; }

    /// <summary>Opens a session from a raw connection string (which may contain a password).</summary>
    public static async Task<SqlSession> OpenAsync(string connectionString, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        // Deliver errors as InfoMessage events: see QueryRunner for why.
        var connection = new SqlConnection(connectionString) { FireInfoMessageEventOnUserErrors = true };
        try
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }
        return new SqlSession(connection, connectionString);
    }

    /// <summary>Opens a session for <paramref name="profile"/>; <paramref name="password"/> is used for SQL logins only.</summary>
    public static Task<SqlSession> OpenAsync(ConnectionProfile profile, string? password, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(profile);
        return OpenAsync(profile.ToConnectionString(password), cancellationToken);
    }

    /// <summary>The current database. Follows a <c>USE</c> in a script.</summary>
    public string Database => Connection.Database;

    /// <summary>The server process id (SPID) of this session.</summary>
    public int Spid => Connection.ServerProcessId;

    /// <summary>Server name as given in the connection string.</summary>
    public string Server => Connection.DataSource;

    /// <summary>Server version, e.g. <c>17.00.1000</c>.</summary>
    public string ServerVersion => Connection.ServerVersion;

    /// <summary>True while the connection is open; false after a fatal error killed it.</summary>
    public bool IsOpen => Connection.State == System.Data.ConnectionState.Open;

    /// <summary>True while a run is in progress.</summary>
    public bool IsRunning => Volatile.Read(ref _running) != 0;

    /// <summary>Switches the current database, like <c>USE</c>.</summary>
    /// <exception cref="InvalidOperationException">A run is in progress, or the server refused the database (it does not exist, or this login cannot open it).</exception>
    public async Task ChangeDatabaseAsync(string database, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(database);
        if (!TryBeginRun()) throw new InvalidOperationException("A query is running on this session.");
        // The connection reports errors as InfoMessage events instead of throwing (see OpenAsync), so a
        // refused database would otherwise look like a change that did nothing.
        string? refused = null;
        void OnInfo(object sender, SqlInfoMessageEventArgs e)
        {
            foreach (SqlError error in e.Errors)
                if (error.Class > 10) refused ??= error.Message;
        }

        Connection.InfoMessage += OnInfo;
        try
        {
            // SqlConnection.ChangeDatabase has no async form; it is a single short round trip.
            await Task.Run(() => Connection.ChangeDatabase(database), cancellationToken).ConfigureAwait(false);
            if (refused is not null) throw new InvalidOperationException(refused);
        }
        finally
        {
            Connection.InfoMessage -= OnInfo;
            EndRun();
        }
    }

    /// <summary>
    /// The session's <c>@@TRANCOUNT</c>: how many transactions are open on it (nested <c>BEGIN TRAN</c>s count each).
    /// Read between runs, on the same connection, so it is outside any run's results and messages. Zero when the
    /// connection is gone (a transaction does not outlive it); null when it could not be asked: a run is in progress,
    /// or the server did not answer.
    /// </summary>
    public async Task<int?> ReadTranCountAsync(CancellationToken cancellationToken = default)
    {
        if (!IsOpen) return 0;
        if (!TryBeginRun()) return null;
        try
        {
            await using var command = Connection.CreateCommand();
            command.CommandText = "SELECT @@TRANCOUNT";
            return Convert.ToInt32(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), System.Globalization.CultureInfo.InvariantCulture);
        }
        catch (Exception e) when (e is SqlException or InvalidOperationException or InvalidCastException or IOException or OperationCanceledException)
        {
            return null;
        }
        finally
        {
            EndRun();
        }
    }

    /// <summary>
    /// Commits (<paramref name="commit"/>) or rolls back every transaction open on the session, and returns how many
    /// are left (normally 0). <c>COMMIT</c> alone would only close the innermost of nested ones.
    /// </summary>
    /// <exception cref="InvalidOperationException">A run is in progress, or the server refused (a doomed transaction cannot be committed).</exception>
    public async Task<int> EndTransactionAsync(bool commit, CancellationToken cancellationToken = default)
    {
        if (!TryBeginRun()) throw new InvalidOperationException("A query is running on this session.");
        // The connection reports errors as InfoMessage events instead of throwing (see OpenAsync), so a refused
        // COMMIT would otherwise look like one that worked.
        string? refused = null;
        void OnInfo(object sender, SqlInfoMessageEventArgs e)
        {
            foreach (SqlError error in e.Errors)
                if (error.Class > 10) refused ??= error.Message;
        }

        Connection.InfoMessage += OnInfo;
        try
        {
            await using var command = Connection.CreateCommand();
            command.CommandText = commit
                ? "WHILE @@TRANCOUNT > 0 COMMIT TRAN"
                : "IF @@TRANCOUNT > 0 ROLLBACK TRAN";
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            if (refused is not null) throw new InvalidOperationException(refused);
            await using var count = Connection.CreateCommand();
            count.CommandText = "SELECT @@TRANCOUNT";
            return Convert.ToInt32(await count.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), System.Globalization.CultureInfo.InvariantCulture);
        }
        catch (SqlException e)
        {
            throw new InvalidOperationException(e.Message, e);
        }
        finally
        {
            Connection.InfoMessage -= OnInfo;
            EndRun();
        }
    }

    internal bool TryBeginRun() => Interlocked.CompareExchange(ref _running, 1, 0) == 0;

    internal void EndRun() => Volatile.Write(ref _running, 0);

    /// <summary>Whether <see cref="DisposeAsync"/> has been called, which a test reads to see that a session nobody wants was closed.</summary>
    internal bool IsDisposed => Volatile.Read(ref _disposed) != 0;

    /// <summary>
    /// Closes the connection. A running query is not waited for: cancel it first. A transaction left open is rolled
    /// back first: a closed connection goes back to SqlClient's pool with its transaction (and locks) until something
    /// reuses it, which could be never.
    /// </summary>
    public async ValueTask DisposeAsync()
    {
        Volatile.Write(ref _disposed, 1);
        if (IsOpen && TryBeginRun())
        {
            try
            {
                using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                await using var command = Connection.CreateCommand();
                command.CommandText = "IF @@TRANCOUNT > 0 ROLLBACK TRAN";
                await command.ExecuteNonQueryAsync(limit.Token).ConfigureAwait(false);
            }
            catch (Exception)
            {
                // Closing was what was asked; a connection that cannot answer is closed all the same.
            }
            finally
            {
                EndRun();
            }
        }
        await Connection.DisposeAsync().ConfigureAwait(false);
    }
}
