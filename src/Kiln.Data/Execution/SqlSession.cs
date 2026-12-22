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

    internal bool TryBeginRun() => Interlocked.CompareExchange(ref _running, 1, 0) == 0;

    internal void EndRun() => Volatile.Write(ref _running, 0);

    /// <summary>Whether <see cref="DisposeAsync"/> has been called, which a test reads to see that a session nobody wants was closed.</summary>
    internal bool IsDisposed => Volatile.Read(ref _disposed) != 0;

    /// <summary>Closes the connection. A running query is not waited for: cancel it first.</summary>
    public ValueTask DisposeAsync()
    {
        Volatile.Write(ref _disposed, 1);
        return Connection.DisposeAsync();
    }
}
