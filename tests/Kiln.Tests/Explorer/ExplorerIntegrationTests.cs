// Integration tests against a real server; they pass their own tokens, see QueryRunnerTests.
#pragma warning disable xUnit1051

using ConsoleForge.Core;

using Kiln.Data.Catalog;
using Kiln.Data.Execution;
using Kiln.Explorer;
using Kiln.Tests.Execution;

namespace Kiln.Tests.Explorer;

/// <summary>The explorer's messages against a real session and catalog: what the commands answer, fed back through <c>Update</c>.</summary>
public class ExplorerIntegrationTests
{
    private static async Task<IMsg> Answer(ICmd? cmd)
    {
        Assert.NotNull(cmd);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        return await cmd!.Invoke().WaitAsync(timeout.Token);
    }

    [Fact]
    public async Task SelectAndRunRunsOnlyTheNewStatementWithItsLine()
    {
        await using var session = await TestServer.OpenAsync();
        var m = KilnModelExplorerTests.WithTable(text: "select 1;\nselect 2;") with { Session = session };

        var (model, cmd) = m.Update(new ExplorerSelectMsg(true));
        var after = (KilnModel)model;

        Assert.NotNull(after.Run);
        Assert.Equal("SELECT TOP 1000 * FROM [Sales].[Order];", after.Run!.Script);
        Assert.Equal(4, after.Run.StartLine);
        Assert.Equal((4, 4), after.Editor.RunLines);
        Assert.NotNull(cmd);
    }

    [Fact]
    public async Task SelectWhileAQueryRunsPutsTheTextInAndSaysSo()
    {
        await using var session = await TestServer.OpenAsync();
        var m = KilnModelExplorerTests.WithTable() with
        {
            Session = session,
            Run = new Kiln.Running.RunState { Id = 9, Handle = new Kiln.Running.RunHandle(), Script = "waitfor delay '00:01'", Started = default, Now = default },
        };

        var after = KilnModelExplorerTests.Send(m, new ExplorerSelectMsg(true));

        Assert.Equal(9, after.Run!.Id);
        Assert.Contains("already running", after.Notice);
        Assert.Contains("SELECT TOP 1000", after.Editor.FullText);
    }

    [Fact]
    public async Task OpeningTheTreeLoadsDatabasesThroughTheCommandsAndFillsThem()
    {
        var connection = TestServer.ConnectionString();
        var m = KilnModelExplorerTests.Model() with { Catalog = new CatalogClient(connection) };
        var (started, cmd) = m.StartedExplorer();

        var loaded = (KilnModel)started.Update(await Answer(cmd)).Model;

        var names = loaded.Explorer.Infos.Values.Where(i => i.Kind == ExplorerKind.Database).Select(i => i.Name).ToList();
        Assert.Contains("master", names);
        Assert.Contains("tempdb", names);
    }

    [Fact]
    public async Task AnUnreachableDatabaseCollapsesItsFolderWithTheServersMessage()
    {
        var connection = TestServer.ConnectionString();
        var m = KilnModelExplorerTests.WithTable() with { Catalog = new CatalogClient(connection) };
        // The tree thinks AdventureWorks exists; the server is asked about a database that does not.
        var tables = m.Explorer.Infos.Values.Single(i => i.Kind == ExplorerKind.Tables && i.Database == "AdventureWorks");
        var gone = tables with { Database = "no_such_database_kiln" };

        var failure = Assert.IsType<ExplorerLoadFailedMsg>(await Answer(Commands.LoadExplorer(m.Catalog!, gone)));

        Assert.Equal(tables.Id, failure.NodeId);
        Assert.NotEmpty(failure.Error);
    }

    [Fact]
    public async Task ScriptAndNamesRoundTripForAnObjectWithABracketAndSqlInItsName()
    {
        var connection = TestServer.ConnectionString();
        const string table = "t]x; DROP TABLE y; --";
        await using var session = await TestServer.OpenAsync();
        await TestServer.RunAsync(session, $"USE tempdb; CREATE TABLE {SqlName.Quote(table)} (a int NOT NULL PRIMARY KEY);");
        try
        {
            var catalog = new CatalogClient(connection);
            var info = new ExplorerNodeInfo("t", ExplorerKind.Tables, "Tables") { Database = "tempdb" };
            var children = await ExplorerLoader.LoadAsync(catalog, info, default);
            var node = Assert.Single(children, c => c.Name == table);
            var reply = await Answer(Commands.ReadDefinition(catalog, node));
            var script = Assert.IsType<ScriptReadyMsg>(reply);

            var text = ExplorerText.CreateScript(node, script.Definition, "master");

            Assert.StartsWith("USE [tempdb];\nGO\nCREATE TABLE [dbo].[t]]x; DROP TABLE y; --]", text);
            Assert.Equal("SELECT TOP 1000 * FROM [tempdb].[dbo].[t]]x; DROP TABLE y; --];", ExplorerText.SelectTop(node, "master"));
        }
        finally
        {
            await TestServer.RunAsync(session, $"USE tempdb; DROP TABLE IF EXISTS {SqlName.Quote(table)};");
        }
    }

    [Fact]
    public async Task UseChangesTheSessionsDatabase()
    {
        await using var session = await TestServer.OpenAsync();

        var reply = await Answer(Commands.UseDatabase(session, "tempdb"));

        Assert.Equal("tempdb", Assert.IsType<DatabaseChangedMsg>(reply).Database);
        Assert.Equal("tempdb", session.Database);
        Assert.IsType<UseFailedMsg>(await Answer(Commands.UseDatabase(session, "no_such_database_kiln")));
    }

    [Fact]
    public async Task TheExplorerReadsWhileTheEditorsSessionIsBusy()
    {
        var connection = TestServer.ConnectionString();
        await using var session = await TestServer.OpenAsync();
        using var cts = new CancellationTokenSource();
        var running = TestServer.RunAsync(session, "waitfor delay '00:00:10'", ct: cts.Token);

        var databases = await new CatalogClient(connection).ListDatabasesAsync();

        Assert.NotEmpty(databases);
        Assert.True(session.IsRunning);
        await cts.CancelAsync();
        await running;
    }
}
