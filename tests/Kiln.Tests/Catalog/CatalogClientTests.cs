// Integration tests against a real server; they pass their own tokens, see QueryRunnerTests.
#pragma warning disable xUnit1051

using Kiln.Data.Catalog;
using Kiln.Data.Execution;
using Kiln.Tests.Execution;

namespace Kiln.Tests.Catalog;

public class CatalogClientTests
{
    private static CatalogClient Client() => new(TestServer.ConnectionString());

    [Fact]
    public async Task ListsDatabasesWithSystemOnesLast()
    {
        var databases = await Client().ListDatabasesAsync();

        Assert.Contains(databases, d => d.Name == "master" && d.IsSystem && d.CanAccess);
        var firstSystem = databases.FindIndex(d => d.IsSystem);
        Assert.All(databases.Skip(firstSystem), d => Assert.True(d.IsSystem));
    }

    [Fact]
    public async Task ToStringNeverShowsTheConnectionString() =>
        Assert.Equal("CatalogClient", Client().ToString());

    [Fact]
    public async Task AdventureWorksTablesHaveColumnsAndRowCounts()
    {
        var client = Client();
        var databases = await client.ListDatabasesAsync();
        Assert.SkipUnless(databases.Any(d => d.Name == "AdventureWorks2022"), "AdventureWorks2022 is not restored on this server.");

        var tables = await client.ListObjectsAsync("AdventureWorks2022", ObjectKind.Table);
        var header = Assert.Single(tables, t => t.Schema == "Sales" && t.Name == "SalesOrderHeader");
        Assert.True(header.Rows > 0);

        var columns = await client.ListColumnsAsync("AdventureWorks2022", header.ObjectId);
        var id = Assert.Single(columns, c => c.Name == "SalesOrderID");
        Assert.Equal("int", id.Type);
        Assert.False(id.IsNullable);
        Assert.True(id.IsPrimaryKey);
        // An alias type is named, not expanded.
        Assert.Equal("[dbo].[OrderNumber]", Assert.Single(columns, c => c.Name == "PurchaseOrderNumber").Type);

        var indexes = await client.ListIndexesAsync("AdventureWorks2022", header.ObjectId);
        Assert.Contains(indexes, i => i.IsPrimaryKey);
    }

    [Fact]
    public async Task AdventureWorksViewsProceduresAndFunctionsScript()
    {
        var client = Client();
        var databases = await client.ListDatabasesAsync();
        Assert.SkipUnless(databases.Any(d => d.Name == "AdventureWorks2022"), "AdventureWorks2022 is not restored on this server.");

        var views = await client.ListObjectsAsync("AdventureWorks2022", ObjectKind.View);
        var view = Assert.Single(views, v => v.Name == "vEmployee");
        Assert.Contains("CREATE VIEW", await client.ScriptAsync("AdventureWorks2022", view.ObjectId), StringComparison.OrdinalIgnoreCase);

        var procs = await client.ListObjectsAsync("AdventureWorks2022", ObjectKind.Procedure);
        var proc = Assert.Single(procs, p => p.Name == "uspGetBillOfMaterials");
        Assert.Contains("CREATE PROCEDURE", await client.ScriptAsync("AdventureWorks2022", proc.ObjectId), StringComparison.OrdinalIgnoreCase);
        var parameters = await client.ListParametersAsync("AdventureWorks2022", proc.ObjectId);
        Assert.Equal(["@StartProductID", "@CheckDate"], parameters.Select(p => p.Name));

        var functions = await client.ListObjectsAsync("AdventureWorks2022", ObjectKind.Function);
        Assert.Contains(functions, f => f.Name == "ufnGetStock" && f.Subtype == "scalar");
    }

    [Fact]
    public async Task ScriptedTableRunsAndMatches()
    {
        var client = Client();
        var databases = await client.ListDatabasesAsync();
        Assert.SkipUnless(databases.Any(d => d.Name == "AdventureWorks2022"), "AdventureWorks2022 is not restored on this server.");
        var tables = await client.ListObjectsAsync("AdventureWorks2022", ObjectKind.Table);
        var department = Assert.Single(tables, t => t.Schema == "HumanResources" && t.Name == "Department");

        var script = await client.ScriptAsync("AdventureWorks2022", department.ObjectId);

        Assert.Contains("CREATE TABLE [HumanResources].[Department]", script);
        Assert.Contains("[DepartmentID] smallint IDENTITY(1,1) NOT NULL", script);
        Assert.Contains("PRIMARY KEY CLUSTERED ([DepartmentID] ASC)", script);
    }

    [Fact]
    public async Task AnObjectNamedWithABracketAndSqlRoundTrips()
    {
        var client = Client();
        const string schema = "we]ird; DROP TABLE x";
        const string table = "t]a'b; --";
        await using var session = await TestServer.OpenAsync();
        var setup = await TestServer.RunAsync(session,
            $"USE tempdb; EXEC(N'CREATE SCHEMA {Escape(schema)}'); CREATE TABLE {SqlName.Qualified(schema, table)} ([c]] int] int IDENTITY(1,1) NOT NULL, [n] nvarchar(20) NULL DEFAULT (N'x'), CONSTRAINT [pk]]x] PRIMARY KEY ([c]] int]));");
        Assert.DoesNotContain(setup, e => e is QueryError);
        try
        {
            var tables = await client.ListObjectsAsync("tempdb", ObjectKind.Table);
            var found = Assert.Single(tables, t => t.Schema == schema && t.Name == table);
            var columns = await client.ListColumnsAsync("tempdb", found.ObjectId);
            Assert.Equal(["c] int", "n"], columns.Select(c => c.Name));
            Assert.True(columns[0].IsPrimaryKey);

            var script = await client.ScriptAsync("tempdb", found.ObjectId);
            Assert.StartsWith($"CREATE TABLE {SqlName.Qualified(schema, table)}", script);
            Assert.Contains("[c]] int] int IDENTITY(1,1) NOT NULL", script);
            Assert.Contains("CONSTRAINT [pk]]x] PRIMARY KEY CLUSTERED ([c]] int] ASC)", script);

            // And it runs: drop the table, recreate it from the script.
            var again = await TestServer.RunAsync(session, $"USE tempdb; DROP TABLE {SqlName.Qualified(schema, table)}; {script}");
            Assert.DoesNotContain(again, e => e is QueryError);
        }
        finally
        {
            await TestServer.RunAsync(session, $"USE tempdb; DROP TABLE IF EXISTS {SqlName.Qualified(schema, table)}; DROP SCHEMA IF EXISTS {SqlName.Quote(schema)};");
        }
    }

    // Text for the inside of an N'...' literal handed to EXEC.
    private static string Escape(string schema) => SqlName.Quote(schema).Replace("'", "''", StringComparison.Ordinal);

    [Fact]
    public async Task AnUnknownDatabaseFailsWithTheServersMessage()
    {
        var error = await Assert.ThrowsAnyAsync<Exception>(() => Client().ListObjectsAsync("no_such_database_kiln", ObjectKind.Table));
        Assert.NotEmpty(error.Message);
    }

    [Fact]
    public async Task ACancelledLoadStops()
    {
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Client().ListDatabasesAsync(cts.Token));
    }
}
