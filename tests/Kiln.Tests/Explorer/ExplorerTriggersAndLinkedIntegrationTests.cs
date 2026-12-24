// Integration tests against a real server; they pass their own tokens, see QueryRunnerTests.
#pragma warning disable xUnit1051

using ConsoleForge.Core;

using Kiln.Data.Catalog;
using Kiln.Explorer;
using Kiln.Tests.Completion;
using Kiln.Tests.Execution;

namespace Kiln.Tests.Explorer;

/// <summary>Triggers and linked servers of a real server, read as the explorer reads them.</summary>
public class ExplorerTriggersAndLinkedIntegrationTests
{
    private static ExplorerNodeInfo Child(ExplorerNodeInfo node, ExplorerKind kind) => node.StaticChildren().Single(c => c.Kind == kind);

    private static ExplorerNodeInfo Database(string name) =>
        Child(ExplorerNodeInfo.ForServer("srv"), ExplorerKind.Databases).FromDatabases([new(name, "ONLINE", true, false)]).Single();

    [Fact]
    public async Task TriggersOfATableAViewAndADatabaseAreListedAndScripted()
    {
        var client = new CatalogClient(TestServer.ConnectionString());
        var db = "kiln_trig_" + Guid.NewGuid().ToString("N")[..8];
        await using var session = await TestServer.OpenAsync();
        await TestServer.RunAsync(session, $"CREATE DATABASE {db};");
        try
        {
            await TestServer.RunAsync(session, $"USE {db}; EXEC('CREATE SCHEMA s'); CREATE TABLE s.T (a int);");
            await TestServer.RunAsync(session, "CREATE TRIGGER s.[after]]it] ON s.T AFTER INSERT, UPDATE AS SELECT 1;");
            await TestServer.RunAsync(session, "CREATE TRIGGER s.quiet ON s.T AFTER DELETE AS SELECT 2;");
            await TestServer.RunAsync(session, "DISABLE TRIGGER s.quiet ON s.T;");
            await TestServer.RunAsync(session, "CREATE VIEW s.V AS SELECT a FROM s.T;");
            await TestServer.RunAsync(session, "CREATE TRIGGER s.instead ON s.V INSTEAD OF INSERT AS SELECT 3;");
            await TestServer.RunAsync(session, "CREATE TRIGGER ddl ON DATABASE FOR DDL_TABLE_EVENTS AS SELECT 4;");

            var table = Assert.Single(await ExplorerLoader.LoadAsync(client, Child(Database(db), ExplorerKind.Tables), default));
            var view = Assert.Single(await ExplorerLoader.LoadAsync(client, Child(Database(db), ExplorerKind.Views), default));
            var onTable = await ExplorerLoader.LoadAsync(client, Child(table, ExplorerKind.Triggers), default);
            var onView = Assert.Single(await ExplorerLoader.LoadAsync(client, Child(view, ExplorerKind.Triggers), default));
            var ofDatabase = Assert.Single(await ExplorerLoader.LoadAsync(client, Child(Child(Database(db), ExplorerKind.Programmability), ExplorerKind.DatabaseTriggers), default));

            Assert.Equal([("after]it", "insert, update"), ("quiet", "off")], onTable.Select(t => (t.Label, t.Detail!)));
            Assert.Equal(("instead", "instead of insert"), (onView.Label, onView.Detail));
            Assert.Equal(("ddl", "table"), (ofDatabase.Label, ofDatabase.Detail));

            Assert.StartsWith("CREATE TRIGGER s.[after]]it]", Assert.IsType<ScriptReadyMsg>(await Commands.ReadDefinition(client, onTable[0]).Invoke()).Definition);
            Assert.StartsWith("CREATE TRIGGER ddl ON DATABASE", Assert.IsType<ScriptReadyMsg>(await Commands.ReadDefinition(client, ofDatabase).Invoke()).Definition);

            var modify = await client.TriggerDefinitionAsync(db, ofDatabase.ObjectId);
            Assert.StartsWith("CREATE OR ALTER TRIGGER ddl ON DATABASE", modify.Text);
            Assert.Equal((db, "", "ddl"), (modify.Database, modify.Schema, modify.Name));
            Assert.Equal("s", (await client.TriggerDefinitionAsync(db, onTable[0].ObjectId)).Schema);
        }
        finally
        {
            await TestServer.RunAsync(session, $"USE master; ALTER DATABASE {db} SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE {db};");
        }
    }

    [Fact]
    public async Task AServersTriggerIsListedAndScripted()
    {
        var client = new CatalogClient(TestServer.ConnectionString());
        var name = "kiln_srv_" + Guid.NewGuid().ToString("N")[..8];
        await using var session = await TestServer.OpenAsync();
        // An event nothing else in the tests raises, on a trigger that does nothing.
        await TestServer.RunAsync(session, $"CREATE TRIGGER {name} ON ALL SERVER FOR CREATE_ENDPOINT AS RETURN;");
        try
        {
            var folder = Child(ExplorerNodeInfo.ForServer("srv"), ExplorerKind.ServerTriggers);
            var trigger = Assert.Single(await ExplorerLoader.LoadAsync(client, folder, default), t => t.Name == name);

            Assert.Equal("create endpoint", trigger.Detail);
            Assert.Null(trigger.Database);
            Assert.StartsWith($"CREATE TRIGGER {name} ON ALL SERVER", Assert.IsType<ScriptReadyMsg>(await Commands.ReadDefinition(client, trigger).Invoke()).Definition);
            var modify = await client.TriggerDefinitionAsync(null, trigger.ObjectId);
            Assert.StartsWith($"CREATE OR ALTER TRIGGER {name}", modify.Text);
            Assert.Equal("master", modify.Database);
        }
        finally
        {
            await TestServer.RunAsync(session, $"DROP TRIGGER {name} ON ALL SERVER;");
        }
    }

    [Fact]
    public async Task ATriggerThatIsGoneSaysSo()
    {
        var client = new CatalogClient(TestServer.ConnectionString());

        var failed = await Assert.ThrowsAsync<InvalidOperationException>(() => client.TriggerScriptAsync("master", -1));

        Assert.Contains("no longer exists", failed.Message);
    }

    [Fact]
    public async Task ALinkedServerIsBrowsedDownToItsColumnsAndTheSelectRuns()
    {
        await LoopbackLinkedServer.RequireAsync();
        var client = new CatalogClient(TestServer.ConnectionString());
        var name = "kiln_linked_" + Guid.NewGuid().ToString("N")[..8];
        await using var session = await TestServer.OpenAsync();
        // tempdb of the loopback is the test server's own; a table there is seen from both sides.
        await TestServer.RunAsync(session, $"CREATE TABLE tempdb.dbo.{name} (Id int NOT NULL, Note nvarchar(20) NULL);");
        try
        {
            var folder = Child(ExplorerNodeInfo.ForServer("srv"), ExplorerKind.LinkedServers);
            var server = Assert.Single(await ExplorerLoader.LoadAsync(client, folder, default), s => s.Name == LoopbackLinkedServer.Name);
            Assert.Equal("localhost", server.Detail);
            var database = Assert.Single(await ExplorerLoader.LoadAsync(client, server, default), d => d.Name == "tempdb");
            var table = Assert.Single(await ExplorerLoader.LoadAsync(client, Child(database, ExplorerKind.LinkedTables), default), t => t.Name == name);
            Assert.DoesNotContain(await ExplorerLoader.LoadAsync(client, Child(database, ExplorerKind.LinkedViews), default), t => t.Name == name);
            var columns = await ExplorerLoader.LoadAsync(client, Child(table, ExplorerKind.LinkedColumns), default);

            Assert.Equal([("Id", "int"), ("Note", "nvarchar(20)?")], columns.Select(c => (c.Label, c.Detail!)));
            var sql = ExplorerText.SelectTop(table, "tempdb")!;
            Assert.Equal($"SELECT TOP 1000 * FROM [KILN_LOOPBACK].[tempdb].[dbo].[{name}];", sql);
            await TestServer.RunAsync(session, sql);
        }
        finally
        {
            await TestServer.RunAsync(session, $"DROP TABLE tempdb.dbo.{name};");
        }
    }

    [Fact]
    public async Task ALinkedServerThatIsDownIsNamedInTheReason()
    {
        await LoopbackLinkedServer.RequireAsync();
        var client = new CatalogClient(TestServer.ConnectionString());
        var name = "kiln_dead_" + Guid.NewGuid().ToString("N")[..8];
        await using var session = await TestServer.OpenAsync();
        // An address nothing answers at, so the provider waits past Kiln's own limit.
        await TestServer.RunAsync(session, $"EXEC sp_addlinkedserver @server = N'{name}', @srvproduct = N'', @provider = N'MSOLEDBSQL', @datasrc = N'10.255.255.1';");
        try
        {
            var server = Child(ExplorerNodeInfo.ForServer("srv"), ExplorerKind.LinkedServers).FromLinkedServers([new(name, "", "MSOLEDBSQL", "10.255.255.1")]).Single();

            var failed = Assert.IsType<ExplorerLoadFailedMsg>(await Commands.LoadExplorer(client, server).Invoke());

            // A network that refuses the address at once gives the provider's error, which names the server too.
            Assert.Contains(name, failed.Error);
        }
        finally
        {
            await TestServer.RunAsync(session, $"EXEC sp_dropserver N'{name}';");
        }
    }

    [Fact]
    public async Task ALinkedServerThatDoesNotExistClosesItsNodeWithTheReason()
    {
        var client = new CatalogClient(TestServer.ConnectionString());
        var gone = Child(ExplorerNodeInfo.ForServer("srv"), ExplorerKind.LinkedServers).FromLinkedServers([new("no_such_linked_kiln", "", "MSOLEDBSQL", null)]).Single();

        var failed = Assert.IsType<ExplorerLoadFailedMsg>(await Commands.LoadExplorer(client, gone).Invoke());

        Assert.Equal(gone.Id, failed.NodeId);
        Assert.Contains("no_such_linked_kiln", failed.Error);
    }
}
