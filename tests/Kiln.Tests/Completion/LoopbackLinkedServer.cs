// Integration helper: a linked server on the test server that points back at itself.
#pragma warning disable xUnit1051

using Kiln.Tests.Execution;

using Microsoft.Data.SqlClient;

namespace Kiln.Tests.Completion;

/// <summary>
/// <c>KILN_LOOPBACK</c>: a linked server whose data source is the test server itself, signed in as whoever asks (<c>useself</c>), so
/// the 4-part names can be tried without a second server. It is created on first use and left in place: a throwaway CI server
/// has it created by the first test that wants it, and the devbox keeps the one made once. The OLE DB provider is told to trust
/// the certificate, as the test connection does, since a Linux server's own certificate is self-signed.
/// </summary>
internal static class LoopbackLinkedServer
{
    public const string Name = "KILN_LOOPBACK";

    // One attempt for the whole run: the tests that need it start together.
    private static readonly Lazy<Task<string?>> Ensured = new(EnsureAsync);

    /// <summary>Skips the test, saying why, when the loopback cannot be had on this server.</summary>
    public static async Task RequireAsync()
    {
        TestServer.ConnectionString();
        var problem = await Ensured.Value;
        Assert.SkipWhen(problem is not null, "The KILN_LOOPBACK linked server could not be created on this server: " + problem);
    }

    private static async Task<string?> EnsureAsync()
    {
        try
        {
            if (await WorksAsync()) return null;
            await using var connection = new SqlConnection(TestServer.ConnectionString());
            await connection.OpenAsync();
            // A copy that does not answer (made differently, or pointing nowhere) is replaced: it is ours by name.
            await RunAsync(connection, "IF EXISTS (SELECT 1 FROM sys.servers WHERE name = @n) EXEC sp_dropserver @server = @n, @droplogins = 'droplogins'");
            await RunAsync(connection,
                "EXEC sp_addlinkedserver @server = @n, @srvproduct = N'', @provider = N'MSOLEDBSQL', @datasrc = N'localhost', @provstr = N'Encrypt=Optional;TrustServerCertificate=Yes;'");
            await RunAsync(connection, "EXEC sp_addlinkedsrvlogin @rmtsrvname = @n, @useself = 'TRUE'");
            return await WorksAsync() ? null : "it was created but a query through it failed";
        }
        catch (SqlException e)
        {
            return e.Message;
        }
    }

    private static async Task<bool> WorksAsync()
    {
        try
        {
            await using var connection = new SqlConnection(TestServer.ConnectionString());
            await connection.OpenAsync();
            await using var command = new SqlCommand($"SELECT TOP 1 name FROM {Name}.master.sys.databases", connection) { CommandTimeout = 30 };
            return await command.ExecuteScalarAsync() is string;
        }
        catch (SqlException)
        {
            return false;
        }
    }

    private static async Task RunAsync(SqlConnection connection, string sql)
    {
        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@n", Name);
        await command.ExecuteNonQueryAsync();
    }
}
