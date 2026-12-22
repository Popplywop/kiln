using Kiln.Data.Completion;
using Kiln.Data.Scripting;

using static Kiln.Tests.Completion.TestSchema;

namespace Kiln.Tests.Completion;

public class CompleterTests
{
    // ── After FROM and JOIN ──────────────────────────────────────────────────

    [Fact]
    public void After_FROM_schemas_and_tables_are_offered_and_a_table_inserts_qualified()
    {
        var labels = Labels("SELECT * FROM Cust|");
        Assert.Contains("Customer", labels);
        Assert.DoesNotContain("SalesOrderHeader", labels);

        Assert.Equal("SELECT * FROM Sales.Customer", Accept("SELECT * FROM Cust|", "Customer"));
    }

    [Fact]
    public void After_FROM_a_schema_inserts_with_its_dot()
    {
        var (result, _) = At("SELECT * FROM Sal|");
        Assert.Contains(result.Items, i => i.Label == "Sales" && i.Kind == CompletionKind.Schema && i.InsertText == "Sales.");
    }

    [Theory]
    [InlineData("SELECT * FROM Sales.SalesOrderHeader h JOIN Sal|")]
    [InlineData("SELECT * FROM Sales.SalesOrderHeader h LEFT OUTER JOIN Sal|")]
    [InlineData("UPDATE Sal|")]
    [InlineData("DELETE FROM Sal|")]
    [InlineData("INSERT INTO Sal|")]
    [InlineData("SELECT * FROM a, Sal|")]
    [InlineData("TRUNCATE TABLE Sal|")]
    [InlineData("SELECT * FROM Sales.Customer c CROSS APPLY Sal|")]
    public void Table_names_are_offered_where_a_table_goes(string script) =>
        Assert.Contains("Sales", Labels(script));

    [Fact]
    public void Views_are_offered_after_FROM_and_marked_as_views()
    {
        var item = At("SELECT * FROM vSal|").Result.Items.Single(i => i.Label == "vSalesPerson");
        Assert.Equal(CompletionKind.View, item.Kind);
        Assert.Equal("Sales.vSalesPerson", item.InsertText);
    }

    [Fact]
    public void Table_valued_functions_are_offered_after_FROM_but_scalar_ones_are_not()
    {
        var labels = Labels("SELECT * FROM ufn|");
        Assert.Contains("ufnOrdersFor", labels);
        Assert.DoesNotContain("ufnGetStock", labels);
    }

    [Fact]
    public void After_a_schema_dot_its_objects_are_offered()
    {
        var labels = Labels("SELECT * FROM Sales.|");
        Assert.Contains("SalesOrderHeader", labels);
        Assert.Contains("vSalesPerson", labels);
        Assert.DoesNotContain("Product", labels);
        Assert.Equal("SELECT * FROM Sales.SalesOrderHeader", Accept("SELECT * FROM Sales.SalesOrder|", "SalesOrderHeader"));
    }

    [Fact]
    public void A_schema_dot_in_an_expression_offers_scalar_functions()
    {
        var labels = Labels("SELECT dbo.|");
        Assert.Equal(["ufnGetStock"], labels);
    }

    [Fact]
    public void Names_that_need_brackets_get_them()
    {
        Assert.Equal("SELECT * FROM dbo.[Order Details]", Accept("SELECT * FROM dbo.Det|", "Order Details"));
        Assert.Equal("SELECT * FROM dbo.[Order]", Accept("SELECT * FROM dbo.Ord|", "Order"));
        Assert.Equal("SELECT * FROM dbo.Orders", Accept("SELECT * FROM dbo.Orde|", "Orders"));
    }

    [Fact]
    public void A_name_being_typed_in_brackets_replaces_the_bracket_and_the_closer()
    {
        var (result, script) = At("SELECT * FROM dbo.[Ord|]");
        Assert.Equal(script.IndexOf('['), result.Start);
        Assert.Equal(script.Length, result.End);
        Assert.Equal("Ord", result.Prefix);
        Assert.Contains(result.Items, i => i.Label == "Order Details" && i.InsertText == "[Order Details]");
        Assert.Equal("SELECT * FROM dbo.[Order Details]", Accept("SELECT * FROM dbo.[Ord|]", "Order Details"));
    }

    [Fact]
    public void An_unclosed_bracket_does_not_swallow_the_statement_after_it()
    {
        var script = "SELECT [Ord| FROM Sales.SalesOrderHeader h";
        var (result, _) = At(script.Replace("[Ord|", "h.[Ord|"));
        Assert.NotEmpty(result.Items);
    }

    // ── Columns ──────────────────────────────────────────────────────────────

    [Fact]
    public void After_alias_dot_the_columns_of_that_table_are_offered_with_types()
    {
        var result = Result("SELECT soh.| FROM Sales.SalesOrderHeader soh");
        Assert.Equal(["CustomerID", "OrderDate", "SalesOrderID", "Status", "TotalDue"], result.Items.Select(i => i.Label));
        var date = result.Items.Single(i => i.Label == "OrderDate");
        Assert.Equal(CompletionKind.Column, date.Kind);
        Assert.Equal("datetime", date.Detail);
    }

    [Theory]
    [InlineData("SELECT soh.| FROM Sales.SalesOrderHeader AS soh")]
    [InlineData("SELECT soh.| FROM Sales.SalesOrderHeader soh WHERE 1 = 1")]
    [InlineData("SELECT soh.| FROM [Sales].[SalesOrderHeader] soh")]
    [InlineData("SELECT soh.| FROM Sales.SalesOrderHeader soh WITH (NOLOCK)")]
    [InlineData("SELECT soh.| FROM Sales.Customer c JOIN Sales.SalesOrderHeader soh ON soh.CustomerID = c.CustomerID")]
    [InlineData("SELECT [soh].| FROM Sales.SalesOrderHeader [soh]")]
    [InlineData("SELECT * FROM Sales.SalesOrderHeader soh WHERE soh.|")]
    [InlineData("SELECT * FROM Sales.Customer c, Sales.SalesOrderHeader soh WHERE soh.|")]
    [InlineData("SELECT * FROM Sales.Customer c INNER JOIN Sales.SalesOrderHeader soh ON soh.|")]
    [InlineData("SELECT * FROM Sales.SalesOrderHeader soh ORDER BY soh.|")]
    [InlineData("SELECT * FROM Sales.SalesOrderHeader soh GROUP BY soh.|")]
    public void Aliases_resolve_in_every_clause_and_spelling(string script) =>
        Assert.Contains("OrderDate", Labels(script));

    [Fact]
    public void A_table_without_an_alias_is_its_own_qualifier()
    {
        Assert.Contains("OrderDate", Labels("SELECT SalesOrderHeader.| FROM Sales.SalesOrderHeader"));
        Assert.Contains("OrderDate", Labels("SELECT Sales.SalesOrderHeader.| FROM Sales.SalesOrderHeader"));
    }

    [Fact]
    public void A_schema_qualified_table_in_the_select_list_gives_its_columns_without_a_from()
    {
        Assert.Contains("OrderDate", Labels("SELECT Sales.SalesOrderHeader.|"));
        Assert.Contains("OrderDate", Labels("SELECT * FROM x WHERE Sales.SalesOrderHeader.|"));
    }

    [Fact]
    public void An_alias_does_not_leak_into_another_statement()
    {
        Assert.Empty(Labels("SELECT * FROM Sales.SalesOrderHeader soh; SELECT soh.|"));
        Assert.Empty(Labels("SELECT * FROM Sales.SalesOrderHeader soh\nGO\nSELECT soh.|"));
        Assert.Empty(Labels("SELECT * FROM Sales.SalesOrderHeader soh\nSELECT soh.|"));
    }

    [Fact]
    public void The_right_alias_is_used_in_a_script_of_several_statements()
    {
        var script = "SELECT * FROM Sales.Customer c;\nSELECT soh.| FROM Sales.SalesOrderHeader soh;\nSELECT * FROM Production.Product p;";
        var labels = Labels(script);
        Assert.Contains("TotalDue", labels);
        Assert.DoesNotContain("StoreID", labels);
    }

    [Fact]
    public void Statements_without_semicolons_are_told_apart()
    {
        var script = "SELECT * FROM Sales.Customer c\nSELECT soh.| FROM Sales.SalesOrderHeader soh\nSELECT * FROM Production.Product p";
        Assert.Contains("TotalDue", Labels(script));
        Assert.Empty(Labels("SELECT * FROM Sales.Customer c\nSELECT c.|\nFROM Sales.SalesOrderHeader soh"));
    }

    [Fact]
    public void GO_batches_do_not_share_aliases_and_the_batch_after_the_cursor_is_ignored()
    {
        var script = "SELECT * FROM Sales.Customer c\nGO\nSELECT c.| FROM Sales.SalesOrderHeader soh\nGO 2\nSELECT * FROM Sales.Customer c";
        Assert.Empty(Labels(script));
    }

    [Fact]
    public void Unqualified_columns_come_from_every_table_in_scope_including_ones_after_the_cursor()
    {
        var labels = Labels("SELECT Order| FROM Sales.SalesOrderHeader soh JOIN Sales.SalesOrderDetail d ON d.SalesOrderID = soh.SalesOrderID");
        Assert.Contains("OrderDate", labels);
        Assert.Contains("OrderQty", labels);
        Assert.DoesNotContain("StoreID", labels);
    }

    [Fact]
    public void A_column_that_two_tables_share_is_inserted_with_its_qualifier()
    {
        var script = "SELECT SalesOrderI| FROM Sales.SalesOrderHeader soh JOIN Sales.SalesOrderDetail d ON 1 = 1";
        var items = At(script).Result.Items.Where(i => i.Label == "SalesOrderID").ToList();
        Assert.Equal(["d.SalesOrderID", "soh.SalesOrderID"], items.Select(i => i.InsertText).Order().ToList());
        Assert.All(items, i => Assert.Contains("int", i.Detail));
    }

    [Fact]
    public void Aliases_are_offered_in_expressions()
    {
        var items = At("SELECT so| FROM Sales.SalesOrderHeader soh").Result.Items;
        var alias = items.Single(i => i.Kind == CompletionKind.Alias);
        Assert.Equal("soh", alias.Label);
        Assert.Equal("Sales.SalesOrderHeader", alias.Detail);
    }

    [Fact]
    public void A_subquery_sees_its_own_tables_and_the_outer_ones_but_the_outer_query_not_the_inner()
    {
        var inner = Labels("SELECT * FROM Sales.Customer c WHERE EXISTS (SELECT 1 FROM Sales.SalesOrderHeader soh WHERE soh.| )");
        Assert.Contains("TotalDue", inner);

        var correlated = Labels("SELECT * FROM Sales.Customer c WHERE EXISTS (SELECT 1 FROM Sales.SalesOrderHeader soh WHERE c.| )");
        Assert.Contains("StoreID", correlated);

        var outer = Labels("SELECT * FROM Sales.Customer c WHERE EXISTS (SELECT 1 FROM Sales.SalesOrderHeader soh) AND soh.|");
        Assert.Empty(outer);
    }

    [Fact]
    public void A_derived_table_exposes_the_columns_its_select_list_names()
    {
        var labels = Labels("SELECT d.| FROM (SELECT SalesOrderID AS Id, TotalDue * 2 doubled, soh.OrderDate FROM Sales.SalesOrderHeader soh) d");
        Assert.Equal(["doubled", "Id", "OrderDate"], labels);
    }

    [Fact]
    public void A_derived_table_expands_star()
    {
        var labels = Labels("SELECT d.| FROM (SELECT * FROM Sales.Customer) d");
        Assert.Contains("StoreID", labels);
        var qualifiedStar = Labels("SELECT d.| FROM (SELECT c.* FROM Sales.Customer c JOIN Sales.SalesOrderHeader h ON 1=1) d");
        Assert.Contains("StoreID", qualifiedStar);
        Assert.DoesNotContain("TotalDue", qualifiedStar);
    }

    [Fact]
    public void A_CTE_is_a_table_name_and_its_columns_follow_its_select_list()
    {
        var script = "WITH recent AS (SELECT SalesOrderID, OrderDate AS placed FROM Sales.SalesOrderHeader)\nSELECT r.| FROM recent r";
        Assert.Equal(["placed", "SalesOrderID"], Labels(script).Order().ToList());

        var table = At("WITH recent AS (SELECT 1 AS x)\nSELECT * FROM rec|").Result.Items.Single(i => i.Label == "recent");
        Assert.Equal("CTE", table.Detail);
    }

    [Fact]
    public void A_CTE_with_a_column_list_uses_it_and_later_CTEs_see_earlier_ones()
    {
        var script = "WITH a (x, y) AS (SELECT 1, 2), b AS (SELECT x FROM a)\nSELECT b.| FROM b";
        Assert.Equal(["x"], Labels(script));
        Assert.Equal(["x", "y"], Labels("WITH a (x, y) AS (SELECT 1, 2)\nSELECT a.| FROM a"));
    }

    [Fact]
    public void Temp_tables_made_earlier_in_the_batch_complete_their_columns()
    {
        var script = "CREATE TABLE #t (id int NOT NULL PRIMARY KEY, name nvarchar(20), amount decimal(10, 2))\nSELECT t.| FROM #t t";
        var items = At(script).Result.Items;
        Assert.Equal(["amount", "id", "name"], items.Select(i => i.Label).ToList());
        Assert.Equal("decimal(10, 2)", items.Single(i => i.Label == "amount").Detail);
    }

    [Fact]
    public void SELECT_INTO_makes_a_temp_table_whose_columns_follow()
    {
        var script = "SELECT CustomerID, TotalDue AS due INTO #totals FROM Sales.SalesOrderHeader\nGO\nSELECT * FROM #totals\nSELECT * FROM #tot|";
        Assert.Contains("#totals", Labels(script));
        var cols = Labels("SELECT CustomerID, TotalDue AS due INTO #totals FROM Sales.SalesOrderHeader\nSELECT x.| FROM #totals x");
        Assert.Equal(["CustomerID", "due"], cols);
    }

    [Fact]
    public void INSERT_column_lists_offer_the_columns_of_the_target()
    {
        Assert.Contains("OrderQty", Labels("INSERT INTO Sales.SalesOrderDetail (|"));
        Assert.Contains("UnitPrice", Labels("INSERT INTO Sales.SalesOrderDetail (SalesOrderID, |"));
        Assert.Contains("UnitPrice", Labels("INSERT Sales.SalesOrderDetail (SalesOrderID, U|) VALUES (1, 2)"));
    }

    [Fact]
    public void UPDATE_SET_and_DELETE_see_their_tables()
    {
        Assert.Contains("OrderQty", Labels("UPDATE d SET d.| FROM Sales.SalesOrderDetail d"));
        Assert.Contains("OrderQty", Labels("UPDATE Sales.SalesOrderDetail SET |"));
        Assert.Contains("OrderQty", Labels("DELETE FROM Sales.SalesOrderDetail WHERE |"));
        Assert.Contains("OrderQty", Labels("MERGE Sales.SalesOrderDetail AS t USING Sales.SalesOrderDetail AS s ON t.|"));
    }

    [Fact]
    public void Columns_that_need_brackets_are_bracketed()
    {
        Assert.Equal("SELECT d.[Unit Price] FROM dbo.[Order Details] d", Accept("SELECT d.Uni| FROM dbo.[Order Details] d", "Unit Price"));
        Assert.Equal("SELECT d.[Group] FROM dbo.[Order Details] d", Accept("SELECT d.Gro| FROM dbo.[Order Details] d", "Group"));
    }

    // ── Procedures ───────────────────────────────────────────────────────────

    [Fact]
    public void After_EXEC_procedures_are_offered_and_functions_are_not()
    {
        var labels = Labels("EXEC usp|");
        Assert.Equal(["uspGetBillOfMaterials", "uspLogError"], labels);
        Assert.Equal("EXEC dbo.uspLogError", Accept("EXEC uspLog|", "uspLogError"));
        Assert.Equal("EXEC dbo.uspLogError", Accept("EXECUTE dbo.uspLog|", "uspLogError").Replace("EXECUTE", "EXEC"));
    }

    [Fact]
    public void A_procedures_parameters_are_offered_after_its_name_less_those_given()
    {
        var result = Result("EXEC dbo.uspGetBillOfMaterials @StartProductID = 1, @|");
        Assert.Equal(["@CheckDate", "@Total"], result.Items.Select(i => i.Label).ToList());
        Assert.Equal("@CheckDate = ", result.Items[0].InsertText);
        Assert.Equal("int output", result.Items[1].Detail);
    }

    [Fact]
    public void EXEC_with_a_result_variable_still_offers_procedures()
    {
        Assert.Contains("uspLogError", Labels("EXEC @r = uspL|"));
    }

    // ── Keywords and case ────────────────────────────────────────────────────

    [Fact]
    public void An_empty_statement_offers_statement_starters_and_snippets()
    {
        var items = At("SEL|").Result.Items;
        Assert.Equal("SELECT", items[0].Label);
        Assert.Contains(items, i => i.Kind == CompletionKind.Snippet && i.InsertText == "SELECT TOP (100) * FROM ");
    }

    [Fact]
    public void After_a_complete_table_the_next_clauses_are_offered()
    {
        var labels = Labels("SELECT * FROM Sales.Customer c WH|");
        Assert.Equal("WHERE", labels[0]);
        Assert.Contains("LEFT JOIN", Labels("SELECT * FROM Sales.Customer c LE|"));
    }

    [Fact]
    public void Keyword_case_follows_the_setting()
    {
        Assert.Equal("select", At("SEL|", options: Case(KeywordCase.Lower)).Result.Items[0].InsertText);
        Assert.Equal("SELECT", At("sel|", options: Case(KeywordCase.Upper)).Result.Items[0].InsertText);
        Assert.Equal("Group By", At("SELECT a FROM t GROUP B|", options: Case(KeywordCase.Pascal)).Result.Items[0].InsertText);
        var fn = At("SELECT GetD|", options: Case(KeywordCase.Pascal)).Result.Items.First(i => i.Kind == CompletionKind.Function);
        Assert.Equal("GetDate", fn.InsertText);
        Assert.Equal("getdate", At("SELECT getd|", options: Case(KeywordCase.Lower)).Result.Items.First(i => i.Kind == CompletionKind.Function).InsertText);
    }

    [Fact]
    public void Names_from_the_catalog_keep_their_case_whatever_the_keyword_setting()
    {
        Assert.Equal("Sales.Customer", At("SELECT * FROM Cust|", options: Case(KeywordCase.Lower)).Result.Items.Single(i => i.Label == "Customer").InsertText);
    }

    [Fact]
    public void Types_are_offered_after_AS_in_a_cast_and_in_declarations()
    {
        Assert.Contains("NVARCHAR", Labels("SELECT CAST(x AS nvar|"));
        Assert.Contains("NVARCHAR", Labels("DECLARE @x nvar|"));
        Assert.Contains("DATETIME2", Labels("CREATE TABLE t (id int, at datetime|"));
    }

    [Fact]
    public void A_new_name_after_AS_or_CREATE_TABLE_completes_nothing()
    {
        Assert.Empty(Labels("SELECT * FROM Sales.Customer AS c|"));
        Assert.Empty(Labels("SELECT a AS al|"));
        Assert.Empty(Labels("CREATE TABLE Sal|"));
        Assert.Empty(Labels("SELECT * INTO new|"));
    }

    // ── Where nothing completes ──────────────────────────────────────────────

    [Theory]
    [InlineData("SELECT 'abc|")]
    [InlineData("SELECT 'abc|'")]
    [InlineData("SELECT N'Sal|es' FROM x")]
    [InlineData("SELECT 1 -- sel|")]
    [InlineData("SELECT 1 -- ' sel|")]
    [InlineData("SELECT /* sel| */ 1")]
    [InlineData("SELECT /* /* nested */ sel| */ 1")]
    [InlineData("/* sel|")]
    [InlineData("SELECT 'it''s sel|' FROM x")]
    public void Comments_and_strings_complete_nothing(string script) => Assert.Empty(Result(script).Items);

    [Fact]
    public void Right_after_a_closed_string_or_comment_completion_works_again()
    {
        Assert.NotEmpty(Labels("SELECT 'x' FRO|"));
        Assert.NotEmpty(Labels("SELECT /* c */ FRO|"));
        Assert.NotEmpty(Labels("SELECT 1 -- c\nFRO|"));
        Assert.NotEmpty(Labels("SELECT '--' FRO|"));
    }

    [Fact]
    public void Numbers_variables_and_a_lone_at_complete_nothing_but_parameters()
    {
        Assert.Empty(Labels("SELECT 12|"));
        Assert.Empty(Labels("SELECT @fo|"));
        Assert.Empty(Labels("SELECT * FROM Sales.Customer WHERE x = @|"));
    }

    // ── Matching and ranking ─────────────────────────────────────────────────

    [Fact]
    public void Exact_then_prefix_then_word_start_then_contains()
    {
        var snapshot = new SchemaSnapshot(
        [
            new("dbo", "Order", SchemaObjectKind.Table, []),
            new("dbo", "OrderLine", SchemaObjectKind.Table, []),
            new("dbo", "BackOrder", SchemaObjectKind.Table, []),
            new("dbo", "Reorder", SchemaObjectKind.Table, []),
            new("dbo", "Customer_Order", SchemaObjectKind.Table, []),
        ], []);
        Assert.Equal(["Order", "OrderLine", "BackOrder", "Customer_Order", "Reorder"], Labels("SELECT * FROM order|", snapshot).Where(l => l != "dbo").ToList());
    }

    [Fact]
    public void Matching_ignores_case_and_accepts_initials()
    {
        Assert.Contains("SalesOrderHeader", Labels("SELECT * FROM sales.salesorderh|"));
        Assert.Contains("SalesOrderHeader", Labels("SELECT * FROM soh|"));
        Assert.Contains("order_id", Labels("SELECT p.o| FROM Production.Product p"));
        Assert.Contains("order_id", Labels("SELECT p.id| FROM Production.Product p"));
    }

    [Fact]
    public void An_empty_prefix_lists_everything_in_context_and_the_span_is_empty()
    {
        var result = Result("SELECT soh.| FROM Sales.SalesOrderHeader soh");
        Assert.Equal(result.Start, result.End);
        Assert.Equal(5, result.Items.Count);
    }

    [Fact]
    public void The_span_covers_the_word_before_the_cursor_only()
    {
        var (result, script) = At("SELECT * FROM Sales.Cust|omer");
        Assert.Equal("Cust", script[result.Start..result.End]);
        Assert.Equal("Cust", result.Prefix);
    }

    [Fact]
    public void Without_a_schema_only_keywords_and_the_scripts_own_names_are_offered()
    {
        var result = SqlCompleter.Complete("SELECT * FROM Cust", 18, schema: null);
        Assert.Empty(result.Items);
        var script = "WITH cust AS (SELECT 1 AS a) SELECT * FROM cu";
        Assert.Contains(SqlCompleter.Complete(script, script.Length, null).Items, i => i.Label == "cust");
        Assert.Contains(SqlCompleter.Complete("SEL", 3, null).Items, i => i.Label == "SELECT");
    }

    [Fact]
    public void Row_and_column_find_the_same_position_as_the_offset()
    {
        var script = "SELECT 1\nFROM Sales.Cust";
        var byOffset = SqlCompleter.Complete(script, script.Length, Snapshot);
        var byRow = SqlCompleter.Complete(script, 1, "FROM Sales.Cust".Length, Snapshot);
        Assert.Equal(byOffset.Items.Select(i => i.Label), byRow.Items.Select(i => i.Label));
        Assert.Equal(byOffset.Start, byRow.Start);
    }

    [Fact]
    public void An_expression_after_ON_and_WHERE_offers_columns_aliases_functions_and_keywords()
    {
        var items = At("SELECT * FROM Sales.SalesOrderHeader soh WHERE |").Result.Items;
        Assert.Contains(items, i => i.Kind == CompletionKind.Column);
        Assert.Contains(items, i => i.Kind == CompletionKind.Alias);
        Assert.Contains(items, i => i.Kind == CompletionKind.Function);
        Assert.Contains(items, i => i.Kind == CompletionKind.Keyword);
        Assert.Equal(CompletionKind.Column, items[0].Kind);
    }

    [Fact]
    public void User_scalar_functions_are_offered_qualified_in_expressions()
    {
        var item = At("SELECT ufnG|").Result.Items.Single(i => i.Label == "ufnGetStock");
        Assert.Equal("dbo.ufnGetStock", item.InsertText);
        Assert.Equal("dbo · function", item.Detail);
    }
}
