using Kiln.Data.Completion;

using static Kiln.Tests.Completion.TestSchema;

namespace Kiln.Tests.Completion;

/// <summary>Variables and parameters the script declares, offered where they can be used.</summary>
public class VariableCompletionTests
{
    private static string[] Variables(string script) =>
        [.. At(script).Result.Items.Where(i => i.Kind == CompletionKind.Variable).Select(i => i.Detail is null ? i.Label : i.Label + " " + i.Detail)];

    // ── What is declared ─────────────────────────────────────────────────────

    [Theory]
    [InlineData("DECLARE @a int = 1, @b nvarchar(50);\nSELECT @|", "@a int", "@b nvarchar(50)")]
    [InlineData("DECLARE @a int\nDECLARE @b int\nSELECT @|", "@a int", "@b int")]
    [InlineData("declare @a as decimal(10,\n  2) = (SELECT MAX(x) FROM t), @b dbo.Phone\nselect @|", "@a decimal(10, 2)", "@b dbo.Phone")]
    [InlineData("DECLARE @a int = CASE WHEN 1 = 1 THEN 2 ELSE 3 END, @b [dbo].[My Type];\nSELECT @|", "@a int", "@b [dbo].[My Type]")]
    [InlineData("DECLARE @a int -- @c int, @d int\n/* , @e int */ , @b int;\nPRINT '@f' + @|", "@a int", "@b int")]
    [InlineData("DECLARE @a varchar(10) = 'x, @no int', @b int;\nSET @|", "@a varchar(10)", "@b int")]
    [InlineData("IF 1 = 1\nBEGIN\n  DECLARE @a int;\nEND\nSELECT @|", "@a int")]
    [InlineData("DECLARE c CURSOR FOR SELECT @no FROM t;\nDECLARE @a int;\nSELECT @|", "@a int")]
    [InlineData("DECLARE @a int;\nSELECT @a, x @no;\nSELECT @|", "@a int")]
    [InlineData("CREATE PROCEDURE dbo.p @a int, @b varchar(10) = 'x' OUTPUT\nAS\nBEGIN\n  DECLARE @c int;\n  SELECT @|", "@a int", "@b varchar(10)", "@c int")]
    [InlineData("CREATE OR ALTER PROC p (@a int = NULL) WITH RECOMPILE AS SELECT @|", "@a int")]
    [InlineData("ALTER FUNCTION dbo.f (@a int, @b AS date) RETURNS int AS BEGIN RETURN @|", "@a int", "@b date")]
    public void Those_declared_before_it_are_offered_with_their_types(string script, params string[] expected) =>
        Assert.Equal(expected, Variables(script));

    [Fact]
    public void Only_those_of_the_batch_and_before_the_cursor() =>
        Assert.Equal(["@mine int"], Variables("DECLARE @other int;\nGO\nDECLARE @mine int;\nSELECT @|;\nDECLARE @later int;"));

    // ── Where they go ────────────────────────────────────────────────────────

    [Theory]
    [InlineData("SELECT * FROM t WHERE id = @|")]
    [InlineData("SELECT TOP (@|")]
    [InlineData("SET @|")]
    [InlineData("SELECT @|")]
    [InlineData("SET @n += @|")]
    [InlineData("INSERT INTO t (a, b) VALUES (1, @|")]
    [InlineData("IF @|")]
    [InlineData("SELECT DATEADD(day, @|")]
    [InlineData("EXEC (@|")]
    [InlineData("EXEC sp_executesql @|")]
    [InlineData("EXEC dbo.other @p = @|")]
    [InlineData("FETCH NEXT FROM c INTO @|")]
    [InlineData("FETCH NEXT FROM c INTO @n, @|")]
    [InlineData("DECLARE @x int = @|")]
    [InlineData("DECLARE @x int = 1 + @|")]
    [InlineData("SELECT * FROM t ORDER BY a OFFSET @|")]
    public void A_value_can_be_a_variable(string statement) => Assert.Contains("@n int", Variables("DECLARE @n int;\n" + statement));

    [Theory]
    [InlineData("DECLARE @|")]
    [InlineData("DECLARE @x int, @|")]
    [InlineData("DECLARE @x int = 1, @|")]
    [InlineData("DECLARE @x decimal(10, 2), @|")]
    [InlineData("SELECT 1 AS @|")]
    [InlineData("SELECT '@|")]
    [InlineData("-- @|")]
    public void Nothing_is_offered_for_a_name_being_made_up_or_in_text(string statement) => Assert.Empty(At("DECLARE @n int;\n" + statement).Result.Items);

    [Theory]
    [InlineData("CREATE PROC p @|")]
    [InlineData("CREATE PROC p @n int, @|")]
    [InlineData("CREATE FUNCTION f (@|")]
    public void Nor_for_a_parameter_being_made_up(string script) => Assert.Empty(At(script).Result.Items);

    [Theory]
    [InlineData("SELECT * FROM @|")]
    [InlineData("INSERT INTO @|")]
    [InlineData("UPDATE @|")]
    [InlineData("SELECT * FROM x JOIN @|")]
    [InlineData("SELECT * FROM ro|")]
    public void Where_a_table_goes_only_table_variables_are_offered(string statement) =>
        Assert.Equal(["@rows table variable"], Variables("DECLARE @n int, @rows TABLE (id int, ro int);\n" + statement));

    [Fact]
    public void A_table_variable_is_no_value() => Assert.Equal(["@n int"], Variables("DECLARE @rows TABLE (id int); DECLARE @n int;\nSELECT @|"));

    [Fact]
    public void A_procedures_own_parameters_come_first()
    {
        var items = At("DECLARE @CheckIn date;\nEXEC dbo.uspGetBillOfMaterials @Ch|").Result.Items;
        Assert.Equal(["@CheckDate", "@CheckIn"], items.Select(i => i.Label));
        Assert.Equal("@CheckDate = ", items[0].InsertText);
        Assert.Equal("@CheckIn", items[1].InsertText);
    }

    [Fact]
    public void They_are_found_without_the_at_sign_after_the_columns()
    {
        var items = At("DECLARE @CustomerFrom int;\nSELECT * FROM Sales.Customer c WHERE Cust|").Result.Items;
        Assert.Equal("CustomerID", items[0].Label);
        Assert.Contains(items, i => i.Label == "@CustomerFrom");
    }

    [Fact]
    public void Two_at_signs_offer_the_servers_values()
    {
        Assert.Contains("@@ROWCOUNT", Labels("SELECT @@ro|"));
        Assert.Empty(Labels("DECLARE @@|"));
    }

    [Fact]
    public void Narrowing_matches_the_start_of_a_word() =>
        Assert.Equal(["@from date"], Variables("DECLARE @total int, @from date;\nSELECT @fr|"));

    [Fact]
    public void A_long_batch_costs_little()
    {
        var script = "DECLARE @first int;\n" + string.Concat(Enumerable.Range(0, 3000).Select(i => $"SELECT a, b, 'text {i}' FROM dbo.t WHERE id = {i} -- note\n"));
        VariableFinder.Find(script, 0, script.Length, out _);
        var before = GC.GetAllocatedBytesForCurrentThread();
        Assert.Single(VariableFinder.Find(script, 0, script.Length, out _));
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 2_000);
    }
}
