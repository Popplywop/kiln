using ConsoleForge.Core;

using Kiln.Data.Catalog;
using Kiln.Data.Completion;
using Kiln.Explorer;
using Kiln.Keys;

namespace Kiln.Tests.Explorer;

/// <summary>Triggers and linked servers in the explorer: the nodes, the text they turn into, and what each key may do. No server.</summary>
public class ExplorerTriggersAndLinkedTests
{
    private static readonly ExplorerNodeInfo Server = ExplorerNodeInfo.ForServer("srv");

    private static ExplorerNodeInfo Child(ExplorerNodeInfo node, ExplorerKind kind) => node.StaticChildren().Single(c => c.Kind == kind);

    private static ExplorerNodeInfo LinkedServer() =>
        Child(Server, ExplorerKind.LinkedServers).FromLinkedServers([new("LS", "", "MSOLEDBSQL", "host.example")]).Single();

    private static ExplorerNodeInfo LinkedTable(string schema = "Sales", ExplorerKind folder = ExplorerKind.LinkedTables)
    {
        var db = LinkedServer().FromLinkedDatabases(["Shop"]).Single();
        return Child(db, folder).FromLinkedTables([new(schema, "Order", SchemaObjectKind.Table), new(schema, "Totals", SchemaObjectKind.View)]).Single();
    }

    private static ExplorerNodeInfo Trigger(CatalogTrigger trigger, string? database = "db") =>
        new ExplorerNodeInfo("t", ExplorerKind.Triggers, "Triggers") { Database = database, ServerKey = "srv" }.FromTriggers([trigger]).Single();

    [Fact]
    public void TheServerTheProgrammabilityFolderTablesAndViewsHaveTheNewFolders()
    {
        Assert.Equal(["Databases", "Linked Servers", "Server Triggers"], Server.StaticChildren().Select(c => c.Label));
        Assert.Equal(["Stored Procedures", "Functions", "Database Triggers"], new ExplorerNodeInfo("p", ExplorerKind.Programmability, "p").StaticChildren().Select(c => c.Label));
        Assert.Equal(["Columns", "Indexes", "Triggers"], new ExplorerNodeInfo("t", ExplorerKind.Table, "t").StaticChildren().Select(c => c.Label));
        Assert.Equal(["Columns", "Triggers"], new ExplorerNodeInfo("v", ExplorerKind.View, "v").StaticChildren().Select(c => c.Label));
    }

    [Fact]
    public void ATriggerSaysWhatFiresIt()
    {
        Assert.Equal("insert, update", Trigger(new(1, "dbo", "t", ["INSERT", "UPDATE"], false, false)).Detail);
        Assert.Equal("instead of delete", Trigger(new(1, "dbo", "t", ["DELETE"], true, false)).Detail);
        Assert.Equal("off", Trigger(new(1, "dbo", "t", ["INSERT"], false, true)).Detail);
        Assert.Equal("database", Trigger(new(1, null, "t", ["DDL_DATABASE_LEVEL_EVENTS"], false, false)).Detail);
        Assert.Equal("4 events", Trigger(new(1, null, "t", ["CREATE_TABLE", "DROP_TABLE", "CREATE_VIEW", "DROP_VIEW"], false, false)).Detail);
    }

    [Fact]
    public void OnlyADisabledTriggerIsMuted()
    {
        Assert.NotNull(Trigger(new(1, "dbo", "t", ["INSERT"], false, true)).StyleFor(null, null));
        Assert.Null(Trigger(new(1, "dbo", "t", ["INSERT"], false, false)).StyleFor(null, null));
    }

    [Fact]
    public void ATriggersNameHasItsSchemaWhenItHasOne()
    {
        Assert.Equal("[dbo].[t]", ExplorerText.Name(Trigger(new(1, "dbo", "t", [], false, false)), "db"));
        Assert.Equal("[ddl]", ExplorerText.Name(Trigger(new(1, null, "ddl", [], false, false)), "other"));
        Assert.Equal("[logon]", ExplorerText.Name(Trigger(new(1, null, "logon", [], false, false), database: null), "db"));
    }

    [Fact]
    public void AServerTriggersScriptHasNoUse() =>
        Assert.Equal("CREATE TRIGGER x\n", ExplorerText.CreateScript(Trigger(new(1, null, "x", [], false, false), database: null), "CREATE TRIGGER x", "db"));

    [Fact]
    public void ALinkedServerSaysWhatItConnectsTo()
    {
        string? Detail(CatalogLinkedServer s) => Child(Server, ExplorerKind.LinkedServers).FromLinkedServers([s]).Single().Detail;

        Assert.Equal("host.example", Detail(new("LS", "", "MSOLEDBSQL", "host.example")));
        Assert.Equal("SQL Server", Detail(new("HOST", "SQL Server", "SQLNCLI", "host")));
        Assert.Equal("MSDASQL", Detail(new("LS", "", "MSDASQL", null)));
    }

    [Fact]
    public void ALinkedTableHasAFourPartName()
    {
        Assert.Equal("SELECT TOP 1000 * FROM [LS].[Shop].[Sales].[Order];", ExplorerText.SelectTop(LinkedTable(), "Shop"));
        Assert.Equal("[LS].[Shop].[Sales].[Totals]", ExplorerText.Name(LinkedTable(folder: ExplorerKind.LinkedViews), "db"));
        // A source without schemas: the part is empty, not missing.
        Assert.Equal("[LS].[Shop]..[Order]", ExplorerText.Name(LinkedTable(schema: ""), "db"));
    }

    [Fact]
    public void NamesOfALinkedServerAndItsDatabase()
    {
        Assert.Equal("[LS]", ExplorerText.Name(LinkedServer(), "db"));
        Assert.Equal("[LS].[Shop]", ExplorerText.Name(LinkedServer().FromLinkedDatabases(["Shop"]).Single(), "db"));
    }

    [Fact]
    public void NothingOnALinkedServerClaimsADatabaseOfTheServer()
    {
        var table = LinkedTable();
        var columns = Child(table, ExplorerKind.LinkedColumns);
        var column = columns.FromLinkedColumns([new SchemaColumn("Id", "int", false)]).Single();

        Assert.All([LinkedServer(), table, columns, column], n => { Assert.Null(n.Database); Assert.Equal("LS", n.LinkedServer); Assert.Equal("srv", n.ServerKey); });
    }

    [Fact]
    public void AnOpenedLinkedServerKeepsWhatItConnectsToAndAFolderCounts()
    {
        var (state, _) = ExplorerState.Start("srv", "db");
        var folder = state.Infos.Values.Single(i => i.Kind == ExplorerKind.LinkedServers);
        state = state.Open(folder.Id).State;
        state = state.Loaded(folder.Id, folder.FromLinkedServers([new("LS", "", "MSOLEDBSQL", "host.example")])).State;
        var linked = state.Infos.Values.Single(i => i.Kind == ExplorerKind.LinkedServer);

        var (opened, loads) = state.Open(linked.Id);
        Assert.Equal(linked.Id, Assert.Single(loads).Id);
        state = opened.Loaded(linked.Id, linked.FromLinkedDatabases(["Shop", "Stock"])).State;

        Assert.Equal("1", TreeNode.Find(state.Roots, folder.Id)!.Detail);
        Assert.Equal("host.example", TreeNode.Find(state.Roots, linked.Id)!.Detail);
        Assert.Equal(["Shop", "Stock"], TreeNode.Find(state.Roots, linked.Id)!.Children!.Select(c => c.Text));
    }

    [Fact]
    public void RefreshOnATriggerReadsItsFolderAgain()
    {
        var (state, _) = ExplorerState.Start("srv", "db");
        var folder = state.Infos.Values.Single(i => i.Kind == ExplorerKind.ServerTriggers);
        state = state.Open(folder.Id).State;
        state = state.Loaded(folder.Id, folder.FromTriggers([new(5, null, "audit", ["LOGON"], false, false)])).State;

        var loads = state.Refresh(state.Infos.Values.Single(i => i.Kind == ExplorerKind.Trigger).Id).Loads;

        Assert.Equal(folder.Id, Assert.Single(loads).Id);
    }

    // The explorer's letters that do something on a node.
    private static string Letters(ExplorerNodeInfo node) =>
        string.Concat(KilnKeys.Help(new KeyContext(Pane.Explorer, false, false, false, ExplorerShown: true, Node: node.Kind, NodeOffDatabase: node.Database is null))
            .Select(b => b.HelpKey).Where(k => k.Length == 1 && k != "/"));

    [Fact]
    public void EachNodeOffersOnlyTheKeysThatWorkOnIt()
    {
        Assert.Equal("cmdniur", Letters(Trigger(new(1, "dbo", "t", [], false, false))));
        Assert.Equal("cmnir", Letters(Trigger(new(1, null, "t", [], false, false), database: null)));
        Assert.Equal("sSnir", Letters(LinkedTable()));
        Assert.Equal("nir", Letters(LinkedServer()));
        Assert.Equal("nr", Letters(Child(Server, ExplorerKind.LinkedServers)));
    }

    [Fact]
    public void UseOnALinkedServerSaysWhyNot()
    {
        var m = KilnModelExplorerTests.WithTable();
        var folder = m.Explorer.Infos.Values.Single(i => i.Kind == ExplorerKind.LinkedServers);
        var state = m.Explorer.Open(folder.Id).State;
        state = state.Loaded(folder.Id, folder.FromLinkedServers([new("LS", "", "MSOLEDBSQL", "host.example")])).State;
        var linked = state.Infos.Values.Single(i => i.Kind == ExplorerKind.LinkedServer);

        var after = KilnModelExplorerTests.Send(m with { Explorer = state with { Nav = state.Nav.Select(linked.Id, state.Shown) } }, new ExplorerUseMsg());

        Assert.Contains("linked server LS", after.Notice);
        Assert.Equal("AdventureWorks", after.Info!.Database);
    }
}
