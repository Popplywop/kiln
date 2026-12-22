using Kiln.Data.Completion;

namespace Kiln.Tests.Completion;

/// <summary>What hovering over a name says about it.</summary>
public class HoverTests
{
    private static HoverInfo Hover(string marked, SchemaSnapshot? schema = null, AssistOptions? options = null) =>
        SqlInspector.Hover(Assist.Target(marked, schema), options);

    private static readonly SchemaSnapshot Rich = new(
    [
        new("Production", "Product", SchemaObjectKind.Table,
        [
            new("ProductID", "int", false, Identity: true),
            new("Name", "nvarchar(50)", false),
            new("ListPrice", "money", true),
            new("Total", "money", false, Computed: true),
            new("Flag", "bit", false, Default: "((0))"),
        ], Rows: 504),
        new("Production", "vProduct", SchemaObjectKind.View, [new("Name", "nvarchar(50)", false)]),
    ],
    [
        new("dbo", "uspGetBillOfMaterials", RoutineKind.Procedure, [new("@StartProductID", "int", false), new("@CheckDate", "datetime", false), new("@Total", "int", true)]),
        new("dbo", "ufnGetStock", RoutineKind.ScalarFunction, [new("@ProductID", "int", false)], Returns: "int"),
        new("dbo", "ufnOrdersFor", RoutineKind.TableFunction, [new("@CustomerID", "int", false)]),
        new("dbo", "uspNone", RoutineKind.Procedure, []),
    ]) { Database = "AdventureWorks2022" };

    [Fact]
    public void A_column_says_its_table_type_and_nullability()
    {
        var h = Hover("SELECT p.Na|me FROM Production.Product p", Rich);

        Assert.Equal(("Name", "column"), (h.Title, h.Kind));
        Assert.Equal(["of Production.Product (alias p)", "nvarchar(50) NOT NULL"], h.Lines);
    }

    [Fact]
    public void A_nullable_identity_default_and_computed_column_say_so()
    {
        Assert.Contains("money NULL", Hover("SELECT List|Price FROM Production.Product", Rich).Lines);
        Assert.Contains("identity", Hover("SELECT Product|ID FROM Production.Product", Rich).Lines);
        Assert.Contains("default ((0))", Hover("SELECT Fl|ag FROM Production.Product", Rich).Lines);
        var computed = Hover("SELECT To|tal FROM Production.Product", Rich);
        Assert.Equal(["of Production.Product", "money", "computed, NOT NULL"], computed.Lines);
    }

    [Fact]
    public void A_column_of_a_cte_has_no_type_to_show()
    {
        var h = Hover("WITH c AS (SELECT Name AS n FROM Production.Product) SELECT n| FROM c", Rich);

        Assert.Equal("column", h.Kind);
        Assert.Equal("of CTE", h.Lines[0]);
    }

    [Fact]
    public void A_table_says_its_columns_and_rows_and_a_view_its_columns()
    {
        var table = Hover("SELECT * FROM Production.Prod|uct", Rich);
        Assert.Equal(("Production.Product", "table"), (table.Title, table.Kind));
        Assert.Equal(["5 columns", "504 rows"], table.Lines);

        var view = Hover("SELECT * FROM Production.vProd|uct", Rich);
        Assert.Equal("view", view.Kind);
        Assert.Equal(["1 column"], view.Lines);
    }

    [Fact]
    public void An_alias_of_a_table_says_what_it_is_an_alias_of()
    {
        var h = Hover("SELECT p|.Name FROM Production.Product p", Rich);

        Assert.Equal("Production.Product", h.Title);
        Assert.Contains("alias p", h.Lines);
    }

    [Fact]
    public void A_cte_alias_lists_its_columns()
    {
        var h = Hover("WITH c AS (SELECT Name AS n, ListPrice AS p FROM Production.Product) SELECT * FROM c|", Rich);

        Assert.Equal("alias", h.Kind);
        Assert.Contains("a CTE", h.Lines);
        Assert.Contains("n, p", h.Lines);
    }

    [Fact]
    public void A_procedure_lists_its_parameters_with_output()
    {
        var h = Hover("EXEC dbo.uspGetBill|OfMaterials", Rich);

        Assert.Equal(("dbo.uspGetBillOfMaterials", "procedure"), (h.Title, h.Kind));
        Assert.Equal(["@StartProductID int", "@CheckDate datetime", "@Total int OUTPUT"], h.Lines);
    }

    [Fact]
    public void A_function_says_what_it_returns()
    {
        Assert.Contains("returns int", Hover("SELECT dbo.ufnGet|Stock(1)", Rich).Lines);
        var table = Hover("SELECT * FROM dbo.ufnOrders|For(1)", Rich);
        Assert.Equal("table function", table.Kind);
        Assert.Contains("returns table", table.Lines);
        Assert.Contains("no parameters", Hover("EXEC dbo.uspNo|ne", Rich).Lines);
    }

    [Fact]
    public void Defaults_are_shown_when_they_have_been_read_and_asked_for_when_not()
    {
        var bare = Hover("EXEC dbo.uspGetBill|OfMaterials", Rich);
        Assert.Equal(new RoutineRef("AdventureWorks2022", "dbo", "uspGetBillOfMaterials"), bare.WantsDefaults);

        var defaults = new Dictionary<string, string> { ["@CheckDate"] = "NULL" };
        var read = Hover("EXEC dbo.uspGetBill|OfMaterials", Rich, new AssistOptions { Defaults = _ => defaults });
        Assert.Contains("@CheckDate datetime = NULL", read.Lines);
        Assert.Null(read.WantsDefaults);

        // Nothing to look for in a routine with no parameters.
        Assert.Null(Hover("EXEC dbo.uspNo|ne", Rich).WantsDefaults);
    }

    [Fact]
    public void A_database_written_in_the_name_is_said()
    {
        var remote = new FakeRemote().Db("AdventureWorks2022", Remote<SchemaSnapshot>.Ready(Rich));
        var table = SqlInspector.Hover(Assist.Target("SELECT * FROM AdventureWorks2022.Production.Prod|uct", MultiPartCompletionTests.Local, remote));
        var column = SqlInspector.Hover(Assist.Target("SELECT p.Na|me FROM AdventureWorks2022.Production.Product p", MultiPartCompletionTests.Local, remote));
        var proc = SqlInspector.Hover(Assist.Target("EXEC AdventureWorks2022.dbo.uspGetBill|OfMaterials", MultiPartCompletionTests.Local, remote));

        Assert.Contains("in AdventureWorks2022", table.Lines);
        Assert.Contains("in AdventureWorks2022", column.Lines);
        Assert.Contains("in AdventureWorks2022", proc.Lines);
    }

    [Fact]
    public void A_name_the_schema_does_not_have_says_so()
    {
        var h = Hover("SELECT * FROM dbo.Mystery|", Rich);

        Assert.Equal("unknown", h.Kind);
    }
}
