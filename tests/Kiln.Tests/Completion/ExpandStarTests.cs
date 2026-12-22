using Kiln.Data.Completion;

namespace Kiln.Tests.Completion;

/// <summary>Turning a * of a select list into the columns it stands for.</summary>
public class ExpandStarTests
{
    [Fact]
    public void A_star_over_one_table_becomes_its_columns_unqualified()
    {
        Assert.Equal(
            "SELECT CustomerID,\n       PersonID,\n       StoreID FROM Sales.Customer",
            Assist.Expanded("SELECT *| FROM Sales.Customer"));
    }

    [Fact]
    public void The_cursor_may_be_either_side_of_the_star()
    {
        var expected = "SELECT CustomerID,\n       PersonID,\n       StoreID FROM Sales.Customer";
        Assert.Equal(expected, Assist.Expanded("SELECT |* FROM Sales.Customer"));
        Assert.Equal(expected, Assist.Expanded("SELECT *| FROM Sales.Customer"));
        Assert.Equal(ExpandOutcome.NotAStar, Assist.Expand("SELECT * |FROM Sales.Customer").Outcome);
    }

    [Fact]
    public void With_two_tables_every_column_carries_its_alias_and_each_is_on_its_own_line()
    {
        var script = Assist.Expanded("SELECT *| FROM Sales.SalesOrderHeader soh JOIN Sales.Customer c ON c.CustomerID = soh.CustomerID");

        Assert.StartsWith(
            "SELECT soh.SalesOrderID,\n       soh.CustomerID,\n       soh.OrderDate,\n       soh.TotalDue,\n       soh.Status,\n       c.CustomerID,\n       c.PersonID,\n       c.StoreID FROM",
            script);
    }

    [Fact]
    public void A_table_without_an_alias_is_qualified_with_its_own_name()
    {
        var script = Assist.Expanded("SELECT *| FROM Sales.Customer JOIN Sales.SalesOrderHeader ON 1 = 1");

        Assert.Contains("Customer.CustomerID", script);
        Assert.Contains("SalesOrderHeader.OrderDate", script);
    }

    [Fact]
    public void A_qualified_star_expands_only_that_source_and_stays_qualified()
    {
        var script = Assist.Expanded("SELECT c.*| FROM Sales.SalesOrderHeader soh JOIN Sales.Customer c ON c.CustomerID = soh.CustomerID");

        Assert.StartsWith("SELECT c.CustomerID,\n       c.PersonID,\n       c.StoreID FROM", script);
    }

    [Fact]
    public void A_qualified_star_over_one_table_is_still_qualified()
    {
        Assert.StartsWith("SELECT c.CustomerID,\n       c.PersonID,\n       c.StoreID FROM", Assist.Expanded("SELECT c.*| FROM Sales.Customer c"));
    }

    [Fact]
    public void A_star_next_to_other_items_leaves_them_and_lines_up_under_the_first_item()
    {
        var script = Assist.Expanded("SELECT TOP 10 Name, p.*|, 1 AS one FROM Production.Product p");

        Assert.Equal(
            "SELECT TOP 10 Name, p.ProductID,\n              p.Name,\n              p.ListPrice,\n              p.order_id, 1 AS one FROM Production.Product p",
            script);
    }

    [Fact]
    public void A_list_that_starts_on_its_own_line_lines_up_with_the_stars_line()
    {
        var script = Assist.Expanded("SELECT\n    *|\nFROM Sales.Customer");

        Assert.Equal("SELECT\n    CustomerID,\n    PersonID,\n    StoreID\nFROM Sales.Customer", script);
    }

    [Fact]
    public void Names_that_need_brackets_get_them()
    {
        var script = Assist.Expanded("SELECT *| FROM dbo.[Order Details]");

        Assert.Equal("SELECT OrderID,\n       [Unit Price],\n       [Group] FROM dbo.[Order Details]", script);
    }

    [Fact]
    public void Qualifiers_that_need_brackets_get_them_too()
    {
        var script = Assist.Expanded("SELECT *| FROM dbo.[Order Details] [od x] JOIN dbo.Orders o ON 1 = 1");

        Assert.Contains("[od x].OrderID", script);
        Assert.Contains("[od x].[Unit Price]", script);
    }

    [Fact]
    public void A_star_in_a_subquery_expands_that_subquery_s_sources()
    {
        var script = Assist.Expanded("SELECT * FROM Sales.Customer c WHERE EXISTS (SELECT *| FROM Sales.SalesOrderHeader h WHERE h.CustomerID = c.CustomerID)");

        Assert.Contains("SELECT SalesOrderID,", script);
        Assert.DoesNotContain("PersonID", script);
    }

    [Fact]
    public void A_cte_and_a_derived_table_expand_to_the_columns_their_queries_name()
    {
        Assert.Contains("SELECT n,", Assist.Expanded("WITH c AS (SELECT Name AS n, ListPrice AS p FROM Production.Product) SELECT *| FROM c"));
        Assert.Contains("SELECT d.n,", Assist.Expanded("SELECT *| FROM (SELECT Name AS n, ListPrice AS p FROM Production.Product) d JOIN Sales.Customer c ON 1 = 1"));
    }

    [Fact]
    public void A_temp_table_expands_to_the_columns_the_script_gave_it()
    {
        var script = Assist.Expanded("CREATE TABLE #t (a int, b varchar(5));\nSELECT *| FROM #t");

        Assert.EndsWith("SELECT a,\n       b FROM #t", script);
    }

    [Fact]
    public void A_table_of_another_database_expands_from_that_database()
    {
        var remote = new FakeRemote().Db("AdventureWorks2022", Remote<SchemaSnapshot>.Ready(MultiPartCompletionTests.Adventure));

        var script = Assist.Expanded("SELECT *| FROM AdventureWorks2022.Production.Product", MultiPartCompletionTests.Local, remote);

        Assert.StartsWith("SELECT ProductID,\n       Name,", script);
    }

    [Fact]
    public void A_linked_server_table_expands_from_the_columns_read_over_there()
    {
        var remote = new FakeRemote().Columns("LS1", "Alpha", "dbo", "RemoteOne", Remote<IReadOnlyList<SchemaColumn>>.Ready([new("RemoteId", "int", false), new("Label", "nvarchar(20)", true)]));

        var script = Assist.Expanded("SELECT *| FROM LS1.Alpha.dbo.RemoteOne", MultiPartCompletionTests.Local, remote);

        Assert.StartsWith("SELECT RemoteId,\n       Label FROM", script);
    }

    [Fact]
    public void Columns_still_being_read_are_asked_for_and_the_star_waits()
    {
        var r = Assist.Expand("SELECT *| FROM AdventureWorks2022.Production.Product", MultiPartCompletionTests.Local, new FakeRemote());

        Assert.Equal(ExpandOutcome.Loading, r.Outcome);
        Assert.Contains(r.Requests, k => k.Database == "AdventureWorks2022");
        Assert.Contains("Loading", r.Message);
    }

    [Fact]
    public void A_read_that_failed_says_why()
    {
        var remote = new FakeRemote().Db("AdventureWorks2022", Remote<SchemaSnapshot>.Failed("login failed\nmore"));

        var r = Assist.Expand("SELECT *| FROM AdventureWorks2022.Production.Product", MultiPartCompletionTests.Local, remote);

        Assert.Equal(ExpandOutcome.Failed, r.Outcome);
        Assert.Contains("login failed", r.Message);
        Assert.DoesNotContain("more", r.Message);
    }

    [Fact]
    public void Without_the_schema_the_star_cannot_be_expanded_and_the_schema_is_wanted()
    {
        var (script, at) = Assist.Split("SELECT *| FROM Sales.Customer");

        var r = SqlInspector.ExpandStar(script, at, null);

        Assert.Equal(ExpandOutcome.Unknown, r.Outcome);
        Assert.True(r.NeedsSchema);
    }

    [Fact]
    public void A_table_the_schema_does_not_have_is_not_guessed_at()
    {
        var r = Assist.Expand("SELECT *| FROM dbo.Typo");

        Assert.Equal(ExpandOutcome.Unknown, r.Outcome);
        Assert.Contains("Typo", r.Message);
    }

    [Theory]
    [InlineData("SELECT COUNT(*|) FROM Sales.Customer")]
    [InlineData("SELECT 2 *| 3 FROM Sales.Customer")]
    [InlineData("SELECT CustomerID, COUNT(*|) FROM Sales.Customer GROUP BY CustomerID")]
    [InlineData("SELECT CustomerID FROM Sales.Customer WHERE CustomerID *| 2 > 1")]
    [InlineData("SELECT Cust|omerID FROM Sales.Customer")]
    [InlineData("SELECT x.* FROM Sales.Customer x WHERE |1 = 1")]
    public void A_star_that_is_not_a_select_list_item_is_left_alone(string marked) =>
        Assert.Equal(ExpandOutcome.NotAStar, Assist.Expand(marked).Outcome);

    [Fact]
    public void A_qualifier_that_names_nothing_in_the_query_says_so()
    {
        var r = Assist.Expand("SELECT zz.*| FROM Sales.Customer c");

        Assert.Equal(ExpandOutcome.Unknown, r.Outcome);
        Assert.Contains("zz", r.Message);
    }

    [Fact]
    public void A_select_with_no_from_has_nothing_to_expand()
    {
        Assert.Equal(ExpandOutcome.Unknown, Assist.Expand("SELECT *|").Outcome);
    }

    [Fact]
    public void The_expansion_replaces_exactly_the_star_and_its_qualifier()
    {
        var r = Assist.Expand("SELECT c.*| FROM Sales.Customer c");

        Assert.Equal((7, 10), (r.Start, r.End));
        Assert.Equal(3, r.Columns);
    }
}
