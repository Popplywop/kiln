// Integration tests against a real server; they pass their own tokens, see QueryRunnerTests.
#pragma warning disable xUnit1051

using Kiln.Data.Catalog;
using Kiln.Data.Completion;
using Kiln.Tests.Execution;

using Microsoft.Data.SqlClient;

namespace Kiln.Tests.Completion;

/// <summary>Names with a database or a linked server in front, against a real server: 3-part names from master into AdventureWorks2022, and 4-part names through the loopback linked server.</summary>
public class LinkedCompletionIntegrationTests
{
    private static CatalogClient Client() => new(TestServer.ConnectionString());

    // Everything the completer might ask for, read up front: the engine is pure, so the test hands it the answers.
    private sealed class Prefetched : IRemoteSchemas
    {
        public Dictionary<string, SchemaSnapshot> Databases { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, IReadOnlyList<string>> Catalogs { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, IReadOnlyList<RemoteTable>> Tables { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, IReadOnlyList<SchemaColumn>> Columns { get; } = new(StringComparer.OrdinalIgnoreCase);

        public Remote<SchemaSnapshot> Database(string database) => Databases.TryGetValue(database, out var v) ? Remote<SchemaSnapshot>.Ready(v) : Remote<SchemaSnapshot>.Missing;
        public Remote<IReadOnlyList<string>> Catalogs_(string linked) => Catalogs.TryGetValue(linked, out var v) ? Remote<IReadOnlyList<string>>.Ready(v) : Remote<IReadOnlyList<string>>.Missing;
        Remote<IReadOnlyList<string>> IRemoteSchemas.Catalogs(string linkedServer) => Catalogs_(linkedServer);
        Remote<IReadOnlyList<RemoteTable>> IRemoteSchemas.Tables(string linkedServer, string database) =>
            Tables.TryGetValue(linkedServer + "." + database, out var v) ? Remote<IReadOnlyList<RemoteTable>>.Ready(v) : Remote<IReadOnlyList<RemoteTable>>.Missing;
        Remote<IReadOnlyList<SchemaColumn>> IRemoteSchemas.Columns(string linkedServer, string database, string schema, string table) =>
            Columns.TryGetValue($"{linkedServer}.{database}.{schema}.{table}", out var v) ? Remote<IReadOnlyList<SchemaColumn>>.Ready(v) : Remote<IReadOnlyList<SchemaColumn>>.Missing;
    }

    private static List<string> Labels(string marked, SchemaSnapshot current, IRemoteSchemas remote)
    {
        var at = marked.IndexOf('|');
        var result = SqlCompleter.Complete(marked.Remove(at, 1), at, current, new CompletionOptions { Remote = remote });
        return [.. result.Items.Select(i => i.Label)];
    }

    // ── What the server lists ────────────────────────────────────────────────

    [Fact]
    public async Task The_snapshot_lists_the_databases_and_the_linked_servers_of_the_server()
    {
        await TestServer.SkipUnlessAdventureWorksAsync();
        await LoopbackLinkedServer.RequireAsync();

        var master = await Client().LoadSchemaAsync("master");

        Assert.Equal("master", master.Database);
        Assert.Contains("AdventureWorks2022", master.Databases);
        Assert.Contains("master", master.Databases);
        Assert.Contains(LoopbackLinkedServer.Name, master.LinkedServers);
        Assert.DoesNotContain(LoopbackLinkedServer.Name, master.Databases);
    }

    [Fact]
    public async Task A_linked_server_lists_its_databases()
    {
        await TestServer.SkipUnlessAdventureWorksAsync();
        await LoopbackLinkedServer.RequireAsync();

        var catalogs = await Client().ListLinkedCatalogsAsync(LoopbackLinkedServer.Name);

        Assert.Contains("AdventureWorks2022", catalogs);
        Assert.Contains("master", catalogs);
    }

    [Fact]
    public async Task A_linked_database_lists_its_tables_and_views_with_their_schemas()
    {
        await TestServer.SkipUnlessAdventureWorksAsync();
        await LoopbackLinkedServer.RequireAsync();

        var tables = await Client().ListLinkedTablesAsync(LoopbackLinkedServer.Name, "AdventureWorks2022");

        Assert.Contains(new RemoteTable("Production", "Product", SchemaObjectKind.Table), tables);
        Assert.Contains(new RemoteTable("Sales", "vSalesPerson", SchemaObjectKind.View), tables);
        Assert.DoesNotContain(tables, t => t.Name.StartsWith("sys", StringComparison.OrdinalIgnoreCase) && t.Schema == "sys" && t.Kind == SchemaObjectKind.Table);
    }

    [Fact]
    public async Task A_linked_table_lists_its_columns_with_types_in_order()
    {
        await TestServer.SkipUnlessAdventureWorksAsync();
        await LoopbackLinkedServer.RequireAsync();

        var columns = await Client().ListLinkedColumnsAsync(LoopbackLinkedServer.Name, "AdventureWorks2022", "Production", "Product");

        Assert.Equal(new SchemaColumn("ProductID", "int", false), columns[0]);
        Assert.Equal(new SchemaColumn("Name", "nvarchar(50)", false), columns[1]);
        Assert.Contains(new SchemaColumn("Color", "nvarchar(15)", true), columns);
        Assert.Contains(new SchemaColumn("ListPrice", "money", false), columns);
    }

    [Fact]
    public async Task Names_are_data_to_the_linked_procedures_never_part_of_the_SQL()
    {
        await LoopbackLinkedServer.RequireAsync();

        // A quote in a name is a name that does not exist, not a way out of the call.
        await Assert.ThrowsAsync<SqlException>(() => Client().ListLinkedCatalogsAsync("x'; SELECT 1; --"));
        var none = await Client().ListLinkedColumnsAsync(LoopbackLinkedServer.Name, "master", "dbo", "no'such%table");
        Assert.Empty(none);
    }

    [Fact]
    public async Task A_name_with_a_pattern_character_gets_its_own_columns_and_not_those_of_a_look_alike()
    {
        await LoopbackLinkedServer.RequireAsync();
        await using var connection = new SqlConnection(TestServer.ConnectionString());
        await connection.OpenAsync();
        // `_` is "any one character" to the LIKE the procedure applies to the name.
        await using (var setup = new SqlCommand(
            "DROP TABLE IF EXISTS dbo.kiln_pat_1; DROP TABLE IF EXISTS dbo.kiln_patX1; CREATE TABLE dbo.kiln_pat_1 (underscore_col int); CREATE TABLE dbo.kiln_patX1 (other_col int);", connection))
        {
            connection.ChangeDatabase("tempdb");
            await setup.ExecuteNonQueryAsync();
        }
        try
        {
            var columns = await Client().ListLinkedColumnsAsync(LoopbackLinkedServer.Name, "tempdb", "dbo", "kiln_pat_1");
            Assert.Equal(["underscore_col"], columns.Select(c => c.Name));
        }
        finally
        {
            await using var cleanup = new SqlCommand("DROP TABLE IF EXISTS dbo.kiln_pat_1; DROP TABLE IF EXISTS dbo.kiln_patX1;", connection);
            await cleanup.ExecuteNonQueryAsync();
        }
    }

    [Fact]
    public async Task A_linked_server_that_is_not_there_fails_with_a_message_to_show()
    {
        var e = await Assert.ThrowsAsync<SqlException>(() => Client().ListLinkedCatalogsAsync("KILN_NO_SUCH_SERVER"));
        Assert.False(string.IsNullOrWhiteSpace(e.Message));
    }

    // ── Through the completer ────────────────────────────────────────────────

    [Fact]
    public async Task From_master_a_3_part_name_into_AdventureWorks_completes_schemas_tables_and_columns()
    {
        await TestServer.SkipUnlessAdventureWorksAsync();
        var client = Client();
        var master = await client.LoadSchemaAsync("master");
        var remote = new Prefetched();
        remote.Databases["AdventureWorks2022"] = await client.LoadSchemaAsync("AdventureWorks2022");

        Assert.Contains("AdventureWorks2022", Labels("SELECT * FROM |", master, remote));
        Assert.Contains("Sales", Labels("SELECT * FROM AdventureWorks2022.|", master, remote));
        Assert.Contains("SalesOrderHeader", Labels("SELECT * FROM [AdventureWorks2022].[Sales].|", master, remote));
        Assert.Contains("Product", Labels("SELECT * FROM adventureworks2022..|", master, remote).Concat(Labels("SELECT * FROM AdventureWorks2022.Production.|", master, remote)));
        Assert.Contains("OrderDate", Labels("SELECT * FROM AdventureWorks2022.Sales.SalesOrderHeader h WHERE h.|", master, remote));
        Assert.Contains("uspGetBillOfMaterials", Labels("EXEC AdventureWorks2022.dbo.|", master, remote));
    }

    [Fact]
    public async Task Through_the_loopback_a_4_part_name_completes_down_to_the_columns()
    {
        await TestServer.SkipUnlessAdventureWorksAsync();
        await LoopbackLinkedServer.RequireAsync();
        var client = Client();
        var master = await client.LoadSchemaAsync("master");
        var remote = new Prefetched();
        remote.Catalogs[LoopbackLinkedServer.Name] = await client.ListLinkedCatalogsAsync(LoopbackLinkedServer.Name);
        remote.Tables[LoopbackLinkedServer.Name + ".AdventureWorks2022"] = await client.ListLinkedTablesAsync(LoopbackLinkedServer.Name, "AdventureWorks2022");
        remote.Columns[$"{LoopbackLinkedServer.Name}.AdventureWorks2022.Production.Product"] = await client.ListLinkedColumnsAsync(LoopbackLinkedServer.Name, "AdventureWorks2022", "Production", "Product");

        Assert.Contains(LoopbackLinkedServer.Name, Labels("SELECT * FROM |", master, remote));
        Assert.Contains("AdventureWorks2022", Labels($"SELECT * FROM {LoopbackLinkedServer.Name}.|", master, remote));
        Assert.Contains("Production", Labels($"SELECT * FROM {LoopbackLinkedServer.Name}.AdventureWorks2022.|", master, remote));
        Assert.Contains("Product", Labels($"SELECT * FROM {LoopbackLinkedServer.Name}.AdventureWorks2022.Production.|", master, remote));
        Assert.Contains("ProductID", Labels($"SELECT * FROM {LoopbackLinkedServer.Name}.AdventureWorks2022.Production.Product p WHERE p.|", master, remote));
        Assert.Contains("ProductID", Labels($"SELECT * FROM [{LoopbackLinkedServer.Name}].[AdventureWorks2022].[Production].[Product].|", master, remote));
    }
}
