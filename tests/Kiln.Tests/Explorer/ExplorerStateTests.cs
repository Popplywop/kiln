using ConsoleForge.Core;

using Kiln.Data.Catalog;
using Kiln.Explorer;

namespace Kiln.Tests.Explorer;

public class ExplorerStateTests
{
    internal static KeyMsg Key(ConsoleKey key) => new(key, null);

    /// <summary>The state after the databases arrived: AdventureWorks (current) and master, server open.</summary>
    internal static ExplorerState WithDatabases(out ExplorerNodeInfo databasesFolder)
    {
        var (state, loads) = ExplorerState.Start("srv", "AdventureWorks");
        databasesFolder = Assert.Single(loads);
        return state.Loaded(databasesFolder.Id,
            databasesFolder.FromDatabases([new("AdventureWorks", "ONLINE", true, false), new("Off", "OFFLINE", false, false), new("master", "ONLINE", true, true)])).State;
    }

    internal static ExplorerNodeInfo Node(ExplorerState s, ExplorerKind kind, string? name = null) =>
        s.Infos.Values.Single(i => i.Kind == kind && (kind == ExplorerKind.Database || i.Database is null || i.Database == "AdventureWorks") && (name is null || i.Name == name || i.Label == name));

    internal static ExplorerState Opened(ExplorerState s, ExplorerNodeInfo node, out IReadOnlyList<ExplorerNodeInfo> loads)
    {
        var step = s.Open(node.Id);
        loads = step.Loads;
        return step.State;
    }

    [Fact]
    public void StartOpensTheServerAndAsksForTheDatabases()
    {
        var (state, loads) = ExplorerState.Start("srv", "db");

        var folder = Assert.Single(loads);
        Assert.Equal(ExplorerKind.Databases, folder.Kind);
        Assert.True(state.Nav.IsLoading(folder.Id));
        Assert.Equal("srv", Assert.Single(state.Shown).Text);
        Assert.Equal(["srv", "Databases"], Enumerable.Range(0, 2).Select(i => state.Nav.Rows(state.Shown)[i].Node!.Text));
    }

    [Fact]
    public void DatabasesArriveAsClosedNodesWithTheirFoldersBuilt()
    {
        var state = WithDatabases(out var folder);

        Assert.False(state.Nav.IsLoading(folder.Id));
        var db = Node(state, ExplorerKind.Database, "AdventureWorks");
        var node = TreeNode.Find(state.Roots, db.Id)!;
        Assert.Equal(["Tables", "Views", "Programmability"], node.Children!.Select(c => c.Text));
        Assert.Equal("3", TreeNode.Find(state.Roots, folder.Id)!.Detail);
    }

    [Fact]
    public void OfflineAndInaccessibleDatabasesAreLeaves()
    {
        var state = WithDatabases(out _);

        var off = TreeNode.Find(state.Roots, Node(state, ExplorerKind.Database, "Off").Id)!;
        Assert.False(off.HasChildren);
        Assert.Equal("offline", off.Detail);
    }

    [Fact]
    public void OpeningALazyFolderAsksOnceAndTheAnswerFillsIt()
    {
        var state = WithDatabases(out _);
        var db = Node(state, ExplorerKind.Database, "AdventureWorks");
        state = Opened(state, db, out var none);
        Assert.Empty(none);
        var tables = Node(state, ExplorerKind.Tables);

        state = Opened(state, tables, out var loads);
        Assert.Equal(tables.Id, Assert.Single(loads).Id);
        Assert.Equal("AdventureWorks", loads[0].Database);

        // A second Enter while it loads is a close, not a second request.
        var step = state.Open(tables.Id);
        Assert.Empty(step.Loads);

        var objects = tables.FromObjects([new CatalogObject(1, "Sales", "Order", ObjectKind.Table, 12345), new CatalogObject(2, "dbo", "Log", ObjectKind.Table, 0)]);
        var loaded = state.Loaded(tables.Id, objects).State;
        var folder = TreeNode.Find(loaded.Roots, tables.Id)!;
        Assert.Equal(["Sales.Order", "dbo.Log"], folder.Children!.Select(c => c.Text));
        Assert.Equal("12k", folder.Children![0].Detail);
        Assert.Equal("0", folder.Children![1].Detail);
        Assert.False(loaded.Nav.IsLoading(tables.Id));
        Assert.True(loaded.Nav.IsExpanded(tables.Id));
    }

    [Theory]
    [InlineData(0, "0")]
    [InlineData(9999, "9,999")]
    [InlineData(10000, "10k")]
    [InlineData(31465, "31k")]
    [InlineData(999_999, "1000k")]
    [InlineData(1_250_000, "1.3M")]
    public void RowCountsAreCompact(long rows, string text) => Assert.Equal(text, ExplorerNodeInfo.CompactCount(rows));

    [Fact]
    public void AnEmptyFolderSaysSoAndIsALeaf()
    {
        var state = WithDatabases(out _);
        state = Opened(Opened(state, Node(state, ExplorerKind.Database, "AdventureWorks"), out _), Node(state, ExplorerKind.Views), out _);
        var views = Node(state, ExplorerKind.Views);

        var loaded = state.Loaded(views.Id, []).State;

        var node = TreeNode.Find(loaded.Roots, views.Id)!;
        Assert.Equal("empty", node.Detail);
        Assert.False(node.HasChildren);
    }

    [Fact]
    public void AFailedLoadClosesTheNodeSoOpeningItAgainTriesAgain()
    {
        var state = WithDatabases(out _);
        state = Opened(state, Node(state, ExplorerKind.Database, "AdventureWorks"), out _);
        var tables = Node(state, ExplorerKind.Tables);
        state = Opened(state, tables, out _);

        state = state.Failed(tables.Id);

        Assert.False(state.Nav.IsExpanded(tables.Id));
        Assert.False(state.Nav.IsLoading(tables.Id));
        Assert.Null(TreeNode.Find(state.Roots, tables.Id)!.Children);
        Assert.Single(state.Open(tables.Id).Loads);
    }

    [Fact]
    public void AnAnswerForANodeNobodyWaitsForIsIgnored()
    {
        var state = WithDatabases(out _);
        state = Opened(state, Node(state, ExplorerKind.Database, "AdventureWorks"), out _);
        var tables = Node(state, ExplorerKind.Tables);
        state = Opened(state, tables, out _);
        state = state.Failed(tables.Id);

        var late = state.Loaded(tables.Id, tables.FromObjects([new CatalogObject(1, "a", "b", ObjectKind.Table)])).State;

        Assert.Null(TreeNode.Find(late.Roots, tables.Id)!.Children);
    }

    [Fact]
    public void ATableHasColumnsIndexesAndTriggersAndAViewNoIndexes()
    {
        var state = WithDatabases(out _);
        state = Opened(state, Node(state, ExplorerKind.Database, "AdventureWorks"), out _);
        var tables = Node(state, ExplorerKind.Tables);
        state = Opened(state, tables, out _);
        state = state.Loaded(tables.Id, tables.FromObjects([new CatalogObject(7, "Sales", "Order", ObjectKind.Table, 3)])).State;
        var table = Node(state, ExplorerKind.Table);

        Assert.Equal(["Columns", "Indexes", "Triggers"], TreeNode.Find(state.Roots, table.Id)!.Children!.Select(c => c.Text));
        Assert.Equal(7, table.ObjectId);
        Assert.Equal("AdventureWorks", table.Database);

        state = Opened(state, table, out _);
        var columns = Node(state, ExplorerKind.Columns);
        Assert.Equal(7, columns.ObjectId);
        state = Opened(state, columns, out var loads);
        Assert.Equal(columns.Id, Assert.Single(loads).Id);
        state = state.Loaded(columns.Id, columns.FromColumns([new CatalogColumn("Id", "int", false, true), new CatalogColumn("Note", "nvarchar(50)", true, false)])).State;

        var nodes = TreeNode.Find(state.Roots, columns.Id)!.Children!;
        Assert.Equal(["Id", "Note"], nodes.Select(n => n.Text));
        Assert.Equal(["int", "nvarchar(50)?"], nodes.Select(n => n.Detail));
        Assert.Equal(["◆", "·"], nodes.Select(n => n.Icon));
    }

    [Fact]
    public void RefreshForgetsTheFolderAndAsksAgainForWhatWasOpen()
    {
        var state = WithDatabases(out _);
        state = Opened(state, Node(state, ExplorerKind.Database, "AdventureWorks"), out _);
        var tables = Node(state, ExplorerKind.Tables);
        state = Opened(state, tables, out _);
        state = state.Loaded(tables.Id, tables.FromObjects([new CatalogObject(7, "Sales", "Order", ObjectKind.Table, 3)])).State;
        var table = Node(state, ExplorerKind.Table);
        state = Opened(state, table, out _);
        var columns = Node(state, ExplorerKind.Columns);
        state = Opened(state, columns, out _);
        state = state.Loaded(columns.Id, columns.FromColumns([new CatalogColumn("Id", "int", false, true)])).State;

        var step = state.Refresh(tables.Id);

        // The folder itself is read again; the table inside it is not there until it is.
        Assert.Equal([tables.Id], step.Loads.Select(l => l.Id));
        Assert.Null(TreeNode.Find(step.State.Roots, tables.Id)!.Children);
        Assert.True(step.State.Nav.IsLoading(tables.Id));

        // When the same table comes back, its open Columns folder is read again, without a keypress.
        var again = step.State.Loaded(tables.Id, tables.FromObjects([new CatalogObject(7, "Sales", "Order", ObjectKind.Table, 4)]));
        Assert.Equal([columns.Id], again.Loads.Select(l => l.Id));
    }

    [Fact]
    public void RefreshingAColumnRefreshesItsFolder()
    {
        var state = WithDatabases(out _);
        state = Opened(state, Node(state, ExplorerKind.Database, "AdventureWorks"), out _);
        var tables = Node(state, ExplorerKind.Tables);
        state = Opened(state, tables, out _);
        state = state.Loaded(tables.Id, tables.FromObjects([new CatalogObject(7, "Sales", "Order", ObjectKind.Table)])).State;
        state = Opened(state, Node(state, ExplorerKind.Table), out _);
        var columns = Node(state, ExplorerKind.Columns);
        state = Opened(state, columns, out _);
        state = state.Loaded(columns.Id, columns.FromColumns([new CatalogColumn("Id", "int", false, true)])).State;
        var column = Node(state, ExplorerKind.Column);

        var step = state.Refresh(column.Id);

        Assert.Equal([columns.Id], step.Loads.Select(l => l.Id));
    }

    [Fact]
    public void TheDatabaseInUseIsDrawnInTheAccentColour()
    {
        var state = WithDatabases(out _);
        var aw = Node(state, ExplorerKind.Database, "AdventureWorks");
        var master = Node(state, ExplorerKind.Database, "master");
        Assert.Equal(Kiln.Views.Theming.Accent, TreeNode.Find(state.Roots, aw.Id)!.Style);

        state = state.WithCurrent("master");

        Assert.Equal(Kiln.Views.Theming.Accent, TreeNode.Find(state.Roots, master.Id)!.Style);
        Assert.NotEqual(Kiln.Views.Theming.Accent, TreeNode.Find(state.Roots, aw.Id)!.Style);
    }

    [Fact]
    public void KeysMoveAndOpenLikeAnyTree()
    {
        var state = WithDatabases(out var folder);
        state = state.Open(folder.Id).State;

        var step = state.HandleKey(Key(ConsoleKey.DownArrow));
        Assert.Equal(ExplorerKind.Databases, step.State.Selected!.Kind);
        step = step.State.HandleKey(Key(ConsoleKey.DownArrow));
        Assert.Equal(ExplorerKind.Database, step.State.Selected!.Kind);
        step = step.State.HandleKey(Key(ConsoleKey.RightArrow));
        Assert.Equal(ExplorerKind.Database, step.State.Selected!.Kind);
        Assert.True(step.State.Nav.IsExpanded(step.State.Selected!.Id));
        Assert.Empty(step.Loads);
    }

    [Fact]
    public void IconsAreOneCellWide()
    {
        var state = WithDatabases(out _);
        var every = new[] { "▣", "◉", "▤", "◫", "▶", "ƒ", "◆", "·", "#" };
        Assert.All(every, g => Assert.Equal(1, ConsoleForge.Layout.TextUtils.VisualWidth(g)));
        Assert.NotNull(state);
    }
}
