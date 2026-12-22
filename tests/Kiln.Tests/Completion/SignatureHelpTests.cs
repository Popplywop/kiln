using Kiln.Data.Completion;

namespace Kiln.Tests.Completion;

/// <summary>The parameter list shown while the arguments of a call are typed.</summary>
public class SignatureHelpTests
{
    private static SignatureHelp? Help(string marked, FakeRemote? remote = null, SchemaSnapshot? schema = null) => Assist.Signature(marked, schema, remote).Help;

    private static readonly string[] Bill = ["@StartProductID int", "@CheckDate datetime", "@Total int OUTPUT"];

    [Fact]
    public void After_the_procedure_name_and_a_space_the_first_parameter_is_the_one()
    {
        var h = Help("EXEC dbo.uspGetBillOfMaterials |");

        Assert.NotNull(h);
        Assert.Equal("dbo.uspGetBillOfMaterials", h.Callee);
        Assert.Equal(Bill, h.Parameters);
        Assert.Equal(0, h.Active);
        Assert.False(h.Parenthesized);
    }

    [Fact]
    public void Each_comma_moves_to_the_next_parameter()
    {
        Assert.Equal(0, Help("EXEC dbo.uspGetBillOfMaterials 12|")!.Active);
        Assert.Equal(1, Help("EXEC dbo.uspGetBillOfMaterials 12, |")!.Active);
        Assert.Equal(2, Help("EXEC dbo.uspGetBillOfMaterials 12, '2020-01-01', |")!.Active);
    }

    [Fact]
    public void A_comma_inside_an_argument_does_not_count()
    {
        Assert.Equal(1, Help("EXEC dbo.uspGetBillOfMaterials COALESCE(1, 2), |")!.Active);
        Assert.Equal(0, Help("EXEC dbo.uspGetBillOfMaterials COALESCE(1, 2|")!.Active);
    }

    [Fact]
    public void A_named_argument_picks_its_parameter()
    {
        Assert.Equal(1, Help("EXEC dbo.uspGetBillOfMaterials @CheckDate = |")!.Active);
        Assert.Equal(2, Help("EXEC dbo.uspGetBillOfMaterials @StartProductID = 1, @Total = 0 |")!.Active);
        Assert.Equal(1, Help("EXEC dbo.uspGetBillOfMaterials @StartProductID = 1, @checkdate = '2020-01-01'|")!.Active);
    }

    [Fact]
    public void More_arguments_than_parameters_has_no_active_one()
    {
        Assert.Equal(-1, Help("EXEC dbo.uspGetBillOfMaterials 1, 2, 3, |")!.Active);
    }

    [Fact]
    public void A_procedure_without_parameters_shows_an_empty_list()
    {
        var h = Help("EXEC dbo.uspLogError |");

        Assert.Empty(h!.Parameters);
        Assert.Equal(-1, h.Active);
    }

    [Fact]
    public void The_name_itself_is_not_a_call_yet()
    {
        Assert.Null(Help("EXEC dbo.uspGetBillOfMaterials|"));
        Assert.Null(Help("EXEC dbo.uspGetBill|"));
        Assert.Null(Help("EXEC |"));
    }

    [Fact]
    public void A_new_line_ends_the_call()
    {
        Assert.Null(Help("EXEC dbo.uspGetBillOfMaterials 1,\n|"));
        Assert.Null(Help("EXEC dbo.uspGetBillOfMaterials 1\n|"));
        Assert.NotNull(Help("PRINT 1\nEXEC dbo.uspGetBillOfMaterials |"));
    }

    [Fact]
    public void A_result_variable_in_front_is_skipped()
    {
        Assert.Equal("dbo.uspGetBillOfMaterials", Help("EXEC @r = dbo.uspGetBillOfMaterials |")!.Callee);
        Assert.Equal("dbo.uspGetBillOfMaterials", Help("EXECUTE dbo.uspGetBillOfMaterials 1, |")!.Callee);
    }

    [Fact]
    public void A_routine_the_schema_does_not_have_has_no_help()
    {
        Assert.Null(Help("EXEC dbo.NoSuchProc |"));
        Assert.Null(Help("EXEC sp_who |"));
    }

    [Fact]
    public void A_function_call_shows_its_parameters_and_what_it_returns()
    {
        var h = Help("SELECT dbo.ufnGetStock(|");

        Assert.Equal("dbo.ufnGetStock", h!.Callee);
        Assert.Equal(["@ProductID int"], h.Parameters);
        Assert.Equal(0, h.Active);
        Assert.True(h.Parenthesized);
        Assert.Equal(RoutineKind.ScalarFunction, h.Kind);
    }

    [Fact]
    public void The_help_follows_the_commas_of_the_innermost_call()
    {
        Assert.Equal(-1, Help("SELECT * FROM dbo.ufnOrdersFor(1, |")!.Active);
        var nested = Help("SELECT dbo.ufnGetStock(COALESCE(ProductID, 0), |");
        Assert.Equal("dbo.ufnGetStock", nested!.Callee);
        // One parameter, two arguments: past the end.
        Assert.Equal(-1, nested.Active);
        // Inside the inner call, which the schema does not know, the outer one still answers.
        Assert.Equal("dbo.ufnGetStock", Help("SELECT dbo.ufnGetStock(COALESCE(ProductID, |")!.Callee);
    }

    [Fact]
    public void A_table_function_in_from_has_help_too()
    {
        var h = Help("SELECT * FROM dbo.ufnOrdersFor(|");

        Assert.Equal(RoutineKind.TableFunction, h!.Kind);
    }

    [Fact]
    public void The_closing_parenthesis_ends_it()
    {
        Assert.NotNull(Help("SELECT dbo.ufnGetStock(1|)"));
        Assert.Null(Help("SELECT dbo.ufnGetStock(1)|"));
        Assert.Null(Help("SELECT dbo.ufnGetStock(1) + |"));
    }

    [Fact]
    public void A_parenthesis_that_is_not_a_call_has_none()
    {
        Assert.Null(Help("SELECT * FROM Sales.Customer WHERE CustomerID IN (|"));
        Assert.Null(Help("SELECT (1 + |"));
        Assert.Null(Help("SELECT CAST(|"));
    }

    [Fact]
    public void A_call_spread_over_lines_is_not_followed()
    {
        Assert.Null(Help("SELECT dbo.ufnGetStock(\n    |"));
    }

    [Fact]
    public void Defaults_read_from_the_definition_are_shown()
    {
        var h = Assist.Signature("EXEC dbo.uspGetBillOfMaterials |", defaults: r => r.Name == "uspGetBillOfMaterials"
            ? new Dictionary<string, string> { ["@CheckDate"] = "NULL" }
            : null).Help;

        Assert.Equal(["@StartProductID int", "@CheckDate datetime = NULL", "@Total int OUTPUT"], h!.Parameters);
        Assert.Equal(new RoutineRef(null, "dbo", "uspGetBillOfMaterials"), h.Routine);
    }

    [Fact]
    public void A_routine_of_another_database_is_found_there_once_it_is_read()
    {
        var remote = new FakeRemote().Db("AdventureWorks2022", Remote<SchemaSnapshot>.Ready(MultiPartCompletionTests.Adventure));

        var h = Help("EXEC AdventureWorks2022.dbo.uspGetBillOfMaterials |", remote, MultiPartCompletionTests.Local);

        Assert.Equal(Bill, h!.Parameters);
        Assert.Equal("AdventureWorks2022", h.Routine!.Database);
    }

    [Fact]
    public void A_database_not_read_yet_is_asked_for()
    {
        var r = Assist.Signature("EXEC AdventureWorks2022.dbo.uspGetBillOfMaterials |", MultiPartCompletionTests.Local, new FakeRemote());

        Assert.Null(r.Help);
        Assert.Contains(r.Requests, k => k.Database == "AdventureWorks2022");
    }

    [Fact]
    public void A_name_inside_a_string_or_comment_is_still_judged_by_the_tokens_before_it()
    {
        // A string argument is typed inside quotes: the call is still the one being typed.
        Assert.Equal(1, Help("EXEC dbo.uspGetBillOfMaterials 1, '2020-|")!.Active);
    }

    [Fact]
    public void Text_with_no_parenthesis_or_exec_on_the_line_is_cheap_nothing()
    {
        Assert.Null(Help("SELECT * FROM Sales.Customer |"));
    }
}
