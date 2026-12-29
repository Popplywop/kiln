// Integration tests against a real server; they pass their own tokens, see QueryRunnerTests.
#pragma warning disable xUnit1051

using Kiln.Data.Catalog;
using Kiln.Data.References;
using Kiln.Tests.Execution;

using Microsoft.Data.SqlClient;

namespace Kiln.Tests.References;

/// <summary>Two databases, one of which refers to the other in every way there is, made once for the tests that look through them.</summary>
public sealed class TwoDatabases : IAsyncLifetime
{
    public string Shop { get; } = "kiln_shop_" + Guid.NewGuid().ToString("N")[..8];

    public string Reports { get; } = "kiln_reports_" + Guid.NewGuid().ToString("N")[..8];

    public async ValueTask InitializeAsync()
    {
        // Skipping is for the tests to do: here it would be a failure.
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("KILN_TEST_CONNECTION"))) return;
        await using var session = await TestServer.OpenAsync();
        foreach (var statement in new[]
        {
            $"CREATE DATABASE {Shop};",
            $"CREATE DATABASE {Reports};",
            $"USE {Shop};",
            "CREATE TABLE dbo.States (Id int CONSTRAINT PK_States PRIMARY KEY, Status int);",
            "CREATE TABLE dbo.Orders (Id int CONSTRAINT PK_Orders PRIMARY KEY, Status int CONSTRAINT DF_Status DEFAULT 1 CONSTRAINT FK_State REFERENCES dbo.States (Id), Total int, "
                + "Shown AS Status * 2, CONSTRAINT CK_Status CHECK (Status > 0), CONSTRAINT CK_Total CHECK (Total > 0));",
            "CREATE INDEX IX_Status ON dbo.Orders (Total, Status DESC) INCLUDE (Id) WHERE Total > 5;",
            "CREATE INDEX IX_Total ON dbo.Orders (Total) INCLUDE (Status);",
            "CREATE TABLE dbo.Customers (Id int);",
            "CREATE SYNONYM dbo.Purchases FOR dbo.Orders;",
            "CREATE PROCEDURE dbo.Read_ AS\nSELECT o.Status\nFROM dbo.Orders o JOIN dbo.States s ON s.Status = 1;",
            "CREATE PROCEDURE dbo.Alone AS\nSELECT Status FROM dbo.Orders o JOIN dbo.Customers c ON c.Id = o.Id;",
            "CREATE PROCEDURE dbo.Write_ AS\nUPDATE dbo.Orders SET Status = 1;\nINSERT dbo.Orders (Status) VALUES (1);",
            "CREATE PROCEDURE dbo.All_ AS\nSELECT * FROM dbo.Orders;",
            "CREATE PROCEDURE dbo.Other AS\nSELECT Total FROM dbo.Orders;",
            "CREATE PROCEDURE dbo.Synonymous AS\nSELECT Status FROM dbo.Purchases;",
            // The server cannot say which columns a procedure with a temp table uses.
            "CREATE PROCEDURE dbo.Temp AS\nCREATE TABLE #t (Id int);\nSELECT Status FROM dbo.Orders o JOIN #t t ON t.Id = o.Id;",
            "CREATE PROCEDURE dbo.Built @w nvarchar(100) AS\nDECLARE @q nvarchar(max) = N'SELECT Status FROM dbo.Orders WHERE ' + @w;\nEXEC sp_executesql @q;",
            "CREATE TRIGGER dbo.OnOrder ON dbo.Orders AFTER UPDATE AS\nIF UPDATE(Status) PRINT 'x';",
            $"USE {Reports};",
            "CREATE TABLE dbo.Orders (Id int, Status int);",
            $"CREATE SYNONYM dbo.ShopOrders FOR {Shop}.dbo.Orders;",
            $"CREATE PROCEDURE dbo.Daily AS\nSELECT Status\nFROM {Shop}.dbo.Orders;",
            $"CREATE PROCEDURE dbo.Weekly AS\nDELETE {Shop}..Orders;",
            "CREATE PROCEDURE dbo.Monthly AS\nSELECT Status FROM dbo.ShopOrders;",
            $"CREATE PROCEDURE dbo.Yearly @w nvarchar(100) AS\nDECLARE @q nvarchar(max) = N'SELECT * FROM {Shop}.dbo.Orders WHERE ' + @w;\nEXEC sp_executesql @q;",
            $"CREATE PROCEDURE dbo.Mine AS\n-- {Shop}\nSELECT Status FROM dbo.Orders;",
            $"CREATE PROCEDURE dbo.Locked WITH ENCRYPTION AS SELECT * FROM {Shop}.dbo.Orders;",
        })
        {
            var events = await TestServer.RunAsync(session, statement);
            Assert.DoesNotContain(events, e => e is Kiln.Data.Execution.QueryError);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("KILN_TEST_CONNECTION"))) return;
        SqlConnection.ClearAllPools();
        await using var session = await TestServer.OpenAsync();
        await TestServer.RunAsync(session, "USE master;");
        foreach (var name in new[] { Shop, Reports }) await TestServer.RunAsync(session, $"ALTER DATABASE {name} SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE {name};");
    }
}

/// <summary>References to a column, and references from one database to another, as a real server has them.</summary>
public class ColumnsAndDatabasesIntegrationTests(TwoDatabases databases) : IClassFixture<TwoDatabases>
{
    private static async Task<List<ReferenceEvent>> AllAsync(IAsyncEnumerable<ReferenceEvent> events)
    {
        var all = new List<ReferenceEvent>();
        await foreach (var e in events) all.Add(e);
        return all;
    }

    private static List<string> Catalog(IEnumerable<ReferenceEvent> events) =>
        [.. events.OfType<CatalogReferences>().SelectMany(c => c.References).Select(r => $"{r.Group} {r.Object.DisplayName}{(r.Through is { } t ? " " + t : "")} {r.Usage}{(r.Hidden ? " hidden" : "")}").Order(StringComparer.Ordinal)];

    private static List<string> Text(IEnumerable<ReferenceEvent> events) =>
        [.. events.OfType<ModuleReferences>().SelectMany(m => m.References).Select(r => $"{r.Group} {r.Object.DisplayName} {r.Line} {r.Usage} {r.Source}").Order(StringComparer.Ordinal)];

    private async Task<List<ReferenceEvent>> ColumnAsync(string table, string column, ReferenceDirection direction)
    {
        var client = new CatalogClient(TestServer.ConnectionString());
        var target = await client.FindReferenceTargetAsync(databases.Shop, "dbo", table, column);
        Assert.Equal($"dbo.{table}.Status", target.Title);
        return await AllAsync(client.FindReferencesAsync(target, direction));
    }

    [Fact]
    public async Task What_a_table_does_with_its_column_comes_from_the_catalog()
    {
        var found = await ColumnAsync("Orders", "status", ReferenceDirection.ReferencedBy);

        Assert.Equal(
        [
            "Constraints dbo.Orders CK_Status Constraint",
            "Constraints dbo.Orders DF_Status Constraint",
            "Indexes dbo.Orders IX_Status Index",
            "Indexes dbo.Orders IX_Total Included",
            "Tables dbo.Orders Shown ComputedColumn",
        ], Catalog(found));
        var index = Assert.Single(((CatalogReferences)found[0]).References, r => r.Through == "IX_Status").Code!;
        Assert.Equal("CREATE NONCLUSTERED INDEX [IX_Status]\nON [dbo].[Orders] ([Total], [Status] DESC)\nINCLUDE ([Id])\nWHERE ([Total]>(5));", index);
    }

    [Fact]
    public async Task What_modules_do_with_a_column_comes_from_their_text()
    {
        var found = await ColumnAsync("Orders", "Status", ReferenceDirection.ReferencedBy);

        // Not dbo.Other, which uses the table and not the column.
        Assert.Equal(
        [
            "AllColumns dbo.All_ 2 Select Code",
            "Procedures dbo.Alone 2 Select Code",
            "Procedures dbo.Built 2 Select Dynamic",
            "Procedures dbo.Read_ 2 Select Code",
            "Procedures dbo.Synonymous 2 Select Code",
            "Procedures dbo.Temp 3 Select Code",
            "Procedures dbo.Write_ 2 Update Code",
            "Procedures dbo.Write_ 3 Insert Code",
            "Triggers dbo.OnOrder 2 Select Code",
        ], Text(found));
    }

    [Fact]
    public async Task A_foreign_key_is_of_its_columns_at_both_ends()
    {
        var client = new CatalogClient(TestServer.ConnectionString());
        var id = await client.FindReferenceTargetAsync(databases.Shop, "dbo", "States", "Id");

        Assert.Contains("ForeignKeys dbo.Orders FK_State ForeignKey", Catalog(await AllAsync(client.FindReferencesAsync(id, ReferenceDirection.ReferencedBy))));
        Assert.Equal(["ForeignKeys dbo.States FK_State ForeignKey"], Catalog(await ColumnAsync("Orders", "Status", ReferenceDirection.Uses)));
        // The table has a key to it; this column of the table does not.
        Assert.DoesNotContain("ForeignKeys dbo.Orders FK_State ForeignKey", Catalog(await ColumnAsync("States", "Status", ReferenceDirection.ReferencedBy)));
    }

    [Fact]
    public async Task A_computed_column_uses_the_ones_it_is_made_of()
    {
        var client = new CatalogClient(TestServer.ConnectionString());
        var shown = await client.FindReferenceTargetAsync(databases.Shop, "dbo", "Orders", "Shown");

        Assert.Equal(["Tables dbo.Orders Status ComputedColumn"], Catalog(await AllAsync(client.FindReferencesAsync(shown, ReferenceDirection.Uses))));
    }

    [Fact]
    public async Task A_column_that_is_not_there_is_an_error() =>
        Assert.Contains("dbo.Orders has no column called Nope", (await Assert.ThrowsAsync<InvalidOperationException>(
            () => new CatalogClient(TestServer.ConnectionString()).FindReferenceTargetAsync(databases.Shop, "dbo", "Orders", "Nope"))).Message);

    // The server has other databases, some of them other tests', so only what is in this one is looked at.
    private async Task<(List<ReferenceEvent> InReports, List<ReferenceEvent> All)> ElsewhereAsync(string? column)
    {
        var client = new CatalogClient(TestServer.ConnectionString());
        var target = await client.FindReferenceTargetAsync(databases.Shop, "dbo", "Orders", column);
        var all = await AllAsync(client.FindReferencesElsewhereAsync(target));
        return ([.. all.Where(e => e is CatalogReferences { References: [{ Object.Database: var c }, ..] } && c == databases.Reports || e is ModuleReferences { Module.Database: var m } && m == databases.Reports)], all);
    }

    [Fact]
    public async Task Other_databases_are_searched_for_the_object()
    {
        var (found, all) = await ElsewhereAsync(null);

        Assert.Equal(["Procedures dbo.Daily Unknown", "Procedures dbo.Locked Unknown hidden", "Procedures dbo.Weekly Unknown", "Synonyms dbo.ShopOrders Synonym"], Catalog(found));
        // Not dbo.Mine: that is the Orders of its own database.
        Assert.Equal(["Procedures dbo.Daily 3 Select Code", "Procedures dbo.Weekly 2 Delete Code", "Procedures dbo.Yearly 2 Select Dynamic"], Text(found));
        Assert.Contains(all.OfType<SearchingDatabase>(), s => s.Database == databases.Reports && s.Number <= s.Count);
        Assert.DoesNotContain(all.OfType<SearchingDatabase>(), s => s.Database == databases.Shop);
        Assert.True(Assert.IsType<ReferencesSearched>(all[^1]).Hidden >= 1);
        Assert.DoesNotContain(databases.Reports, ((ReferencesSearched)all[^1]).Unsearched);
    }

    [Fact]
    public async Task Other_databases_are_searched_for_the_column_and_through_their_synonyms()
    {
        var (found, _) = await ElsewhereAsync("Status");

        Assert.Equal(["Synonyms dbo.ShopOrders Synonym"], Catalog(found));
        Assert.Equal(["AllColumns dbo.Yearly 2 Select Dynamic", "Procedures dbo.Daily 2 Select Code", "Procedures dbo.Monthly 2 Select Code"], Text(found));
    }

    [Fact]
    public async Task What_a_module_uses_in_another_database_can_be_followed_there()
    {
        var client = new CatalogClient(TestServer.ConnectionString());
        var daily = await client.FindReferenceTargetAsync(databases.Reports, "dbo", "Daily");

        var found = await AllAsync(client.FindReferencesAsync(daily, ReferenceDirection.Uses));

        var used = Assert.Single(Assert.Single(found.OfType<ModuleReferences>()).References);
        Assert.Equal((ReferenceGroup.Elsewhere, databases.Shop, "dbo.Orders", "U", 3), (used.Group, used.Object.Database, used.Object.DisplayName, used.Object.Type, used.Line));
        Assert.Equal(used.Object, Assert.Single(((CatalogReferences)found[0]).References).Object);
    }

    [Fact]
    public async Task A_database_that_is_closed_to_the_sign_in_is_named_and_does_not_stop_the_rest()
    {
        var login = "kiln_two_" + Guid.NewGuid().ToString("N")[..8];
        var password = "Kiln!" + Guid.NewGuid().ToString("N");
        await using var session = await TestServer.OpenAsync();
        Assert.DoesNotContain(await TestServer.RunAsync(session, $"CREATE LOGIN {login} WITH PASSWORD = '{password}', CHECK_POLICY = OFF; USE {databases.Shop}; CREATE USER {login}; GRANT VIEW DEFINITION TO {login};"), e => e is Kiln.Data.Execution.QueryError);
        try
        {
            var client = new CatalogClient(new SqlConnectionStringBuilder(TestServer.ConnectionString()) { UserID = login, Password = password, Pooling = false }.ConnectionString);
            var target = await client.FindReferenceTargetAsync(databases.Shop, "dbo", "Orders");

            var end = Assert.IsType<ReferencesSearched>((await AllAsync(client.FindReferencesElsewhereAsync(target)))[^1]);

            Assert.Contains(databases.Reports, end.Unsearched);
        }
        finally
        {
            await TestServer.RunAsync(session, $"USE {databases.Shop}; DROP USER {login}; USE master; DROP LOGIN {login};");
        }
    }
}
