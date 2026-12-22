using Kiln.Data.Execution;

using Microsoft.Data.SqlClient;

namespace Kiln.Connection;

/// <summary>
/// Opens sessions to one server, one per buffer. It holds the connection string (which may carry a
/// password, in memory only) so that nothing else in the model has to, and never prints it. A buffer has
/// the opener of the connection it was last pointed at; a buffer made from it takes the same one, so a
/// SQL login's password is asked for once and not again.
/// </summary>
internal sealed class SessionOpener
{
    private readonly string _connectionString;

    /// <summary>An opener for <paramref name="connectionString"/>; <paramref name="name"/> is what the UI calls it (the server when null).</summary>
    public SessionOpener(string connectionString, string? name = null, Data.Connections.ConnectionEnvironment environment = Data.Connections.ConnectionEnvironment.None)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        _connectionString = connectionString;
        Server = new SqlConnectionStringBuilder(connectionString).DataSource;
        Key = KeyOf(connectionString);
        Name = string.IsNullOrWhiteSpace(name) ? Server : name;
        Environment = environment;
    }

    /// <summary>The server as the connection string names it.</summary>
    public string Server { get; }

    /// <summary>What the UI calls this connection: the saved connection's name, or the server.</summary>
    public string Name { get; }

    /// <summary>Which server and sign-in this is; see <see cref="KeyOf"/>.</summary>
    public string Key { get; }

    /// <summary>What the server is for. Not part of <see cref="Key"/>: two buffers on one server may be tagged differently.</summary>
    public Data.Connections.ConnectionEnvironment Environment { get; }

    /// <summary>Where this opener goes, as a target that can connect again; its string is never printed.</summary>
    public ConnectionTarget Target => new(Name, _connectionString, Environment);

    /// <summary>The same connection tagged <paramref name="environment"/>.</summary>
    public SessionOpener WithEnvironment(Data.Connections.ConnectionEnvironment environment) => new(_connectionString, Name, environment);

    /// <summary>
    /// What makes two connections the same server for the explorer, which shows one root for each: the
    /// server's name as given (so <c>localhost</c> and <c>127.0.0.1</c> are two, as they are in SSMS) and who
    /// signs in. Not the database, which a buffer changes at will, nor the password.
    /// </summary>
    public static string KeyOf(string connectionString)
    {
        var b = new SqlConnectionStringBuilder(connectionString);
        var who = b.IntegratedSecurity ? "integrated"
            : b.Authentication != SqlAuthenticationMethod.NotSpecified ? b.Authentication + ":" + b.UserID
            : "sql:" + b.UserID;
        return b.DataSource.Trim().ToLowerInvariant() + "\n" + who.ToLowerInvariant();
    }

    /// <summary>
    /// Opens a session and moves it to <paramref name="database"/> when that is not where the login
    /// starts, so a new buffer begins where the one it was made from is working. A database that
    /// cannot be entered leaves the session where it opened; the caller reads the result off the session.
    /// </summary>
    public async Task<SqlSession> OpenAsync(string? database, CancellationToken ct)
    {
        var session = await SqlSession.OpenAsync(_connectionString, ct).ConfigureAwait(false);
        if (!string.IsNullOrEmpty(database) && !string.Equals(database, session.Database, StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                await session.ChangeDatabaseAsync(database, ct).ConfigureAwait(false);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                // Dropped or off limits since the other buffer went there; the session stays in the default.
            }
        }
        return session;
    }

    /// <inheritdoc/>
    public override string ToString() => nameof(SessionOpener);
}
