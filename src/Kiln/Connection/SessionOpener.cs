using Kiln.Data.Execution;

namespace Kiln.Connection;

/// <summary>
/// Opens further sessions to the server Kiln connected to, one per buffer. It holds the connection
/// string (which may carry a password) so that nothing else in the model has to, and never prints it.
/// </summary>
internal sealed class SessionOpener
{
    private readonly string _connectionString;

    /// <summary>An opener for <paramref name="connectionString"/>.</summary>
    public SessionOpener(string connectionString)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        _connectionString = connectionString;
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
