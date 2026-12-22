using Kiln.Data.Execution;

namespace Kiln.Tests.Execution;

/// <summary>
/// Integration tests need a real SQL Server: <c>KILN_TEST_CONNECTION</c> holds its connection string.
/// The string can contain a password, so nothing here ever prints it.
/// </summary>
internal static class TestServer
{
    private const string Variable = "KILN_TEST_CONNECTION";

    /// <summary>The connection string, or a skipped test when none is set.</summary>
    public static string ConnectionString()
    {
        var connectionString = Environment.GetEnvironmentVariable(Variable);
        Assert.SkipWhen(string.IsNullOrWhiteSpace(connectionString), $"{Variable} is not set; integration tests need a SQL Server.");
        return connectionString!;
    }

    public static async Task<SqlSession> OpenAsync()
    {
        var connectionString = Environment.GetEnvironmentVariable(Variable);
        Assert.SkipWhen(string.IsNullOrWhiteSpace(connectionString), $"{Variable} is not set; integration tests need a SQL Server.");
        return await SqlSession.OpenAsync(connectionString!);
    }

    /// <summary>
    /// Skips the test unless the server has AdventureWorks2022 restored. CI's server is empty;
    /// these tests assert on that database's real plans and row counts.
    /// </summary>
    public static async Task SkipUnlessAdventureWorksAsync()
    {
        await using var session = await OpenAsync();
        var events = await RunAsync(session, "select count(*) from sys.databases where name = N'AdventureWorks2022'");
        var found = events.OfType<RowsReceived>().SelectMany(r => r.Rows).Select(r => Convert.ToInt32(r[0])).FirstOrDefault();
        Assert.SkipWhen(found == 0, "AdventureWorks2022 is not restored on this server.");
    }

    public static async Task<List<QueryEvent>> RunAsync(SqlSession session, string script, QueryRunOptions? options = null, CancellationToken ct = default)
    {
        var events = new List<QueryEvent>();
        await foreach (var e in new QueryRunner(session, options).RunAsync(script, cancellationToken: ct)) events.Add(e);
        return events;
    }
}
