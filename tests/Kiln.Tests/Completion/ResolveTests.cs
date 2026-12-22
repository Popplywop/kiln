using Kiln.Data.Completion;

namespace Kiln.Tests.Completion;

/// <summary>Which object the name under the cursor is, by the rules completion reads a script with.</summary>
public class ResolveTests
{
    [Fact]
    public void A_table_name_is_the_table()
    {
        var t = Assist.Target("SELECT * FROM Sales.Sales|OrderHeader");

        Assert.Equal(TargetKind.Table, t.Kind);
        Assert.Equal(("Sales", "SalesOrderHeader"), (t.Schema, t.Name));
        Assert.Equal(5, t.Object!.Columns.Count);
    }

    [Fact]
    public void Either_part_of_a_schema_qualified_name_is_the_table()
    {
        Assert.Equal("SalesOrderHeader", Assist.Target("SELECT * FROM Sa|les.SalesOrderHeader").Name);
        Assert.Equal("SalesOrderHeader", Assist.Target("SELECT * FROM Sales|.SalesOrderHeader").Name);
        Assert.Equal("SalesOrderHeader", Assist.Target("SELECT * FROM Sales.|SalesOrderHeader").Name);
        Assert.Equal("SalesOrderHeader", Assist.Target("SELECT * FROM Sales.SalesOrderHeader|").Name);
    }

    [Fact]
    public void A_view_is_a_view_and_a_bracketed_name_is_found_by_what_is_inside()
    {
        Assert.Equal(TargetKind.View, Assist.Target("SELECT * FROM Sales.vSales|Person").Kind);
        Assert.Equal("Order Details", Assist.Target("SELECT * FROM dbo.[Order De|tails]").Name);
        Assert.Equal("Order Details", Assist.Target("SELECT * FROM [dbo].[Order Details|]").Name);
    }

    [Fact]
    public void An_alias_is_its_table()
    {
        var t = Assist.Target("SELECT s|oh.OrderDate FROM Sales.SalesOrderHeader soh");

        Assert.Equal(TargetKind.Table, t.Kind);
        Assert.Equal("SalesOrderHeader", t.Name);
        Assert.Equal("soh", t.Alias);
    }

    [Fact]
    public void A_column_through_an_alias_is_the_column_of_its_table()
    {
        var t = Assist.Target("SELECT soh.Order|Date FROM Sales.SalesOrderHeader soh");

        Assert.Equal(TargetKind.Column, t.Kind);
        Assert.Equal("OrderDate", t.Column!.Name);
        Assert.Equal("datetime", t.Column.Type);
        Assert.Equal("Sales.SalesOrderHeader", t.Owner);
        Assert.Equal("soh", t.Alias);
    }

    [Fact]
    public void The_alias_in_front_of_a_column_is_the_table_even_when_the_cursor_is_in_the_dotted_name()
    {
        Assert.Equal(TargetKind.Table, Assist.Target("SELECT s|oh.OrderDate FROM Sales.SalesOrderHeader soh").Kind);
        Assert.Equal(TargetKind.Column, Assist.Target("SELECT soh.|OrderDate FROM Sales.SalesOrderHeader soh").Kind);
    }

    [Fact]
    public void A_bare_column_is_found_in_whatever_the_query_reads_from()
    {
        var t = Assist.Target("SELECT Total|Due FROM Sales.SalesOrderHeader");

        Assert.Equal(TargetKind.Column, t.Kind);
        Assert.Equal("money", t.Column!.Type);
        Assert.Equal("Sales.SalesOrderHeader", t.Owner);
    }

    [Fact]
    public void A_column_of_a_joined_table_is_found_in_the_right_one()
    {
        var t = Assist.Target("SELECT Unit|Price FROM Sales.SalesOrderHeader h JOIN Sales.SalesOrderDetail d ON d.SalesOrderID = h.SalesOrderID");

        Assert.Equal("Sales.SalesOrderDetail", t.Owner);
        Assert.Equal("d", t.Alias);
    }

    [Fact]
    public void A_column_in_a_subquery_sees_the_outer_query()
    {
        var t = Assist.Target("SELECT * FROM Sales.Customer c WHERE EXISTS (SELECT 1 FROM Sales.SalesOrderHeader h WHERE h.CustomerID = c.Custo|merID)");

        Assert.Equal("Sales.Customer", t.Owner);
    }

    [Fact]
    public void A_cte_is_an_alias_and_its_column_belongs_to_it()
    {
        Assert.Equal(TargetKind.Alias, Assist.Target("WITH big AS (SELECT OrderDate AS d FROM Sales.SalesOrderHeader) SELECT * FROM bi|g").Kind);

        var column = Assist.Target("WITH big AS (SELECT OrderDate AS d FROM Sales.SalesOrderHeader) SELECT b.|d FROM big b");
        Assert.Equal(TargetKind.Column, column.Kind);
        Assert.Equal("CTE", column.Owner);
    }

    [Fact]
    public void A_procedure_after_EXEC_and_a_function_before_a_parenthesis_are_routines()
    {
        var proc = Assist.Target("EXEC dbo.uspGetBill|OfMaterials @StartProductID = 1");
        Assert.Equal(TargetKind.Procedure, proc.Kind);
        Assert.Equal(3, proc.Routine!.Parameters.Count);

        Assert.Equal(TargetKind.Procedure, Assist.Target("EXEC @r = dbo.uspLog|Error").Kind);
        Assert.Equal(TargetKind.ScalarFunction, Assist.Target("SELECT dbo.ufnGet|Stock(1)").Kind);
        Assert.Equal(TargetKind.TableFunction, Assist.Target("SELECT * FROM dbo.ufnOrdersFor|(1)").Kind);
        // On the schema part of a call: still the routine.
        Assert.Equal("ufnGetStock", Assist.Target("SELECT d|bo.ufnGetStock(1)").Name);
    }

    [Fact]
    public void A_keyword_is_nothing()
    {
        var r = Assist.Resolve("SEL|ECT * FROM Sales.Customer");

        Assert.Null(r.Target);
        Assert.Contains("keyword", r.Message);
    }

    [Fact]
    public void A_name_that_is_not_loaded_is_left_to_the_server()
    {
        var t = Assist.Target("SELECT * FROM dbo.SomeTr|igger");

        Assert.Equal(TargetKind.Object, t.Kind);
        Assert.Equal(("dbo", "SomeTrigger"), (t.Schema, t.Name));
    }

    [Fact]
    public void Nothing_under_the_cursor_says_so()
    {
        var r = Assist.Resolve("SELECT 1 +| 2");

        Assert.Null(r.Target);
        Assert.NotNull(r.Message);
    }

    // ── Other databases and linked servers ───────────────────────────────────

    private static FakeRemote Remote() => new FakeRemote()
        .Db("AdventureWorks2022", Remote<SchemaSnapshot>.Ready(MultiPartCompletionTests.Adventure))
        .Columns("LS1", "Alpha", "dbo", "RemoteOne", Remote<IReadOnlyList<SchemaColumn>>.Ready([new("RemoteId", "int", false)]));

    [Fact]
    public void A_three_part_name_is_looked_for_in_that_database()
    {
        var t = Assist.Target("SELECT * FROM AdventureWorks2022.Production.Prod|uct", MultiPartCompletionTests.Local, Remote());

        Assert.Equal(TargetKind.Table, t.Kind);
        Assert.Equal("AdventureWorks2022", t.Database);
        Assert.Equal("Product", t.Name);
    }

    [Fact]
    public void A_procedure_in_another_database_is_found_there()
    {
        var t = Assist.Target("EXEC AdventureWorks2022.dbo.uspGetBill|OfMaterials", MultiPartCompletionTests.Local, Remote());

        Assert.Equal(TargetKind.Procedure, t.Kind);
        Assert.Equal("AdventureWorks2022", t.Database);
    }

    [Fact]
    public void A_column_of_a_table_of_another_database_knows_the_database()
    {
        var t = Assist.Target("SELECT p.Na|me FROM AdventureWorks2022.Production.Product p", MultiPartCompletionTests.Local, Remote());

        Assert.Equal(TargetKind.Column, t.Kind);
        Assert.Equal("AdventureWorks2022", t.Database);
    }

    [Fact]
    public void A_database_that_has_not_been_read_is_asked_for_and_the_answer_waits()
    {
        var r = Assist.Resolve("SELECT * FROM AdventureWorks2022.Production.Prod|uct", MultiPartCompletionTests.Local, new FakeRemote());

        Assert.Null(r.Target);
        Assert.Equal(RemoteStatus.Missing, r.Status);
        Assert.Contains(r.Requests, k => k is { Kind: RemoteKind.Database, Database: "AdventureWorks2022" });
    }

    [Fact]
    public void A_database_that_failed_to_read_says_why()
    {
        var remote = new FakeRemote().Db("AdventureWorks2022", Remote<SchemaSnapshot>.Failed("denied"));

        var r = Assist.Resolve("SELECT * FROM AdventureWorks2022.Production.Prod|uct", MultiPartCompletionTests.Local, remote);

        Assert.Equal(RemoteStatus.Failed, r.Status);
        Assert.Contains("denied", r.Message);
    }

    [Fact]
    public void A_linked_server_table_is_a_linked_target_with_the_columns_that_were_read()
    {
        var t = Assist.Target("SELECT * FROM LS1.Alpha.dbo.Remote|One", MultiPartCompletionTests.Local, Remote());

        Assert.Equal(TargetKind.Linked, t.Kind);
        Assert.Equal("LS1", t.Linked);
        Assert.Single(t.Columns);
        Assert.False(t.HasDefinition);
    }

    [Fact]
    public void A_name_without_the_schema_in_another_database_is_looked_for_without_one()
    {
        var t = Assist.Target("SELECT * FROM AdventureWorks2022..Prod|uct", MultiPartCompletionTests.Local, Remote());

        Assert.Equal("Production", t.Schema);
        Assert.Equal("AdventureWorks2022", t.Database);
    }
}
