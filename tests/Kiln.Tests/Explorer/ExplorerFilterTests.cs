using ConsoleForge.Core;

using Kiln.Data.Catalog;
using Kiln.Explorer;

namespace Kiln.Tests.Explorer;

public class ExplorerFilterTests
{
    private static ExplorerState Loaded()
    {
        var state = ExplorerStateTests.WithDatabases(out _);
        state = ExplorerStateTests.Opened(state, ExplorerStateTests.Node(state, ExplorerKind.Database, "AdventureWorks"), out _);
        var tables = ExplorerStateTests.Node(state, ExplorerKind.Tables);
        state = ExplorerStateTests.Opened(state, tables, out _);
        return state.Loaded(tables.Id, tables.FromObjects(
        [
            new CatalogObject(1, "Sales", "SalesOrderHeader", ObjectKind.Table),
            new CatalogObject(2, "Sales", "Customer", ObjectKind.Table),
            new CatalogObject(3, "HumanResources", "Employee", ObjectKind.Table),
        ])).State;
    }

    private static ExplorerState Typed(ExplorerState s, string text)
    {
        s = s.BeginFilter();
        foreach (var c in text) s = s.FilterKey(new KeyMsg(ConsoleKey.A, c))!.Value.State;
        return s;
    }

    private static IEnumerable<string> Rows(ExplorerState s) => Texts(s.Nav.Rows(s.Shown));

    private static IEnumerable<string> Texts(TreeRows rows) => Enumerable.Range(0, rows.Count).Select(i => rows[i].Node?.Text ?? "…");

    [Fact]
    public void KeepsMatchesAndTheWayToThemOpened()
    {
        var state = Typed(Loaded(), "ORDER");

        Assert.Equal(["srv", "Databases", "AdventureWorks", "Tables", "Sales.SalesOrderHeader"], Rows(state));
    }

    [Fact]
    public void ANodeThatMatchesKeepsItsWholeSubtree()
    {
        var state = Typed(Loaded(), "tables");

        var tables = TreeNode.Find(state.Shown, ExplorerStateTests.Node(state, ExplorerKind.Tables).Id)!;
        Assert.Equal(3, tables.Children!.Count);
    }

    [Fact]
    public void NoMatchLeavesNothing()
    {
        var state = Typed(Loaded(), "zzz");

        Assert.Empty(state.Shown);
        Assert.Null(state.Selected);
    }

    [Fact]
    public void EscDropsTheFilterAndTheWholeTreeIsBack()
    {
        var state = Typed(Loaded(), "employee");

        state = state.FilterKey(new KeyMsg(ConsoleKey.Escape, null))!.Value.State;

        Assert.False(state.Filtering);
        Assert.Equal("", state.FilterText);
        Assert.Same(state.Roots, state.Shown);
    }

    [Fact]
    public void EnterKeepsTheFilterAndLeavesTheLine()
    {
        var state = Typed(Loaded(), "cust");

        state = state.FilterKey(new KeyMsg(ConsoleKey.Enter, null))!.Value.State;

        Assert.False(state.Filtering);
        Assert.Equal("cust", state.FilterText);
        Assert.Contains("Sales.Customer", Rows(state));
    }

    [Fact]
    public void ChordsAndFunctionKeysAreNotTheFiltersToTake()
    {
        var state = Loaded().BeginFilter();

        Assert.Null(state.FilterKey(new KeyMsg(ConsoleKey.F6, null)));
        Assert.Null(state.FilterKey(new KeyMsg(ConsoleKey.Q, 'q', Ctrl: true)));
    }

    [Fact]
    public void FilteredRowsStillLoadWhenOpened()
    {
        // Filter text can match the Views folder, which is not loaded: opening it asks.
        var state = Typed(Loaded(), "views");
        var views = ExplorerStateTests.Node(state, ExplorerKind.Views);

        var step = state.Open(views.Id);

        Assert.Equal(views.Id, Assert.Single(step.Loads).Id);
    }

    [Fact]
    public void AFolderNameMatchesEvenWhenTheCursorWasDeepInAnotherBranch()
    {
        var state = Loaded();
        var table = ExplorerStateTests.Node(state, ExplorerKind.Table, "Sales.Customer");
        state = state with { Nav = state.Nav.Select(table.Id, state.Shown).WithViewport(10, state.Shown) };

        state = Typed(state, "Views");

        Assert.Equal(["srv", "Databases", "AdventureWorks", "Views"], Rows(state).Take(4));
        Assert.Equal("Views", state.Selected?.Label);
    }

    [Fact]
    public void AScrolledTreeIsBroughtBackWhenTheFilterShrinksIt()
    {
        var state = ExplorerStateTests.WithDatabases(out _);
        state = ExplorerStateTests.Opened(state, ExplorerStateTests.Node(state, ExplorerKind.Database, "AdventureWorks"), out _);
        var tables = ExplorerStateTests.Node(state, ExplorerKind.Tables);
        state = ExplorerStateTests.Opened(state, tables, out _);
        state = state.Loaded(tables.Id, tables.FromObjects([.. Enumerable.Range(0, 80).Select(i => new CatalogObject(i + 1, "dbo", "T" + i, ObjectKind.Table))])).State;
        state = state.WithViewport(10);
        var last = state.Infos.Values.Single(i => i.Kind == ExplorerKind.Table && i.Name == "T79");
        state = state with { Nav = state.Nav.Select(last.Id, state.Shown) };
        Assert.True(state.Nav.ScrollOffset > 50);

        state = Typed(state, "Views");

        Assert.Equal(0, state.Nav.ScrollOffset);
        Assert.Equal(["srv", "Databases", "AdventureWorks", "Views"], Rows(state).Take(4));
    }
}
