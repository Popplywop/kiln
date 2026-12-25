using System.Collections.Immutable;

using Kiln.Data.Debugging;

namespace Kiln.Tests.Debugging;

public class DebugCompilerTests
{
    private static DebugProgram Compile(params string[] lines)
    {
        var c = DebugCompiler.Compile(string.Join("\n", lines), tag: "t");
        Assert.Empty(c.Errors);
        return c.Program!;
    }

    private static IReadOnlyList<string> Refusals(params string[] lines) => DebugCompiler.Compile(string.Join("\n", lines)).Errors;

    private static ExecuteInstruction Statement(DebugProgram p, int line) =>
        p.Code.OfType<ExecuteInstruction>().Single(i => i.Span?.StartLine == line);

    [Fact]
    public void Each_statement_keeps_its_place_in_the_editor()
    {
        var p = DebugCompiler.Compile("  SELECT 1;\nSELECT\n  2;", startLine: 10, startColumn: 4).Program!;
        var spans = p.Code.Where(i => i.IsStoppable).Select(i => i.Span!.Value).ToList();
        Assert.Equal(new SourceSpan(10, 10, 6, 15), spans[0]);
        Assert.Equal(new SourceSpan(11, 12, 0, 4), spans[1]);
    }

    [Fact]
    public void An_if_stops_on_its_test_alone()
    {
        var p = Compile("IF 1 = 1", "  PRINT 1;");
        var test = p.Code.OfType<ConditionInstruction>().Single();
        Assert.Equal("1 = 1", test.Predicate);
        Assert.Equal(1, test.Span!.Value.EndLine);
    }

    [Fact]
    public void Table_variables_become_temp_tables_everywhere_they_are_named()
    {
        var p = Compile("DECLARE @t TABLE (id int);", "INSERT @t VALUES (1);", "SELECT * FROM @t;");
        var temp = p.TempTables.Single();
        Assert.StartsWith("#kiln_dbg_t_t_", temp, StringComparison.Ordinal);
        Assert.Equal($"CREATE TABLE {temp} (id int);", Statement(p, 1).Sql);
        Assert.Equal(StatementKind.TableDeclare, Statement(p, 1).Kind);
        Assert.Equal($"INSERT {temp} VALUES (1);", Statement(p, 2).Sql);
        Assert.Equal($"SELECT * FROM {temp};", Statement(p, 3).Sql);
        Assert.Empty(Statement(p, 3).Variables);
        Assert.Contains($"DROP TABLE {temp}", p.Code.OfType<EndBatchInstruction>().Single().CleanupSql, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("DECLARE c CURSOR FOR SELECT 1;", "DECLARE c CURSOR GLOBAL FOR SELECT 1;", false)]
    [InlineData("DECLARE c CURSOR LOCAL FAST_FORWARD FOR SELECT 1;", "DECLARE c CURSOR GLOBAL FAST_FORWARD FOR SELECT 1;", true)]
    [InlineData("DECLARE c CURSOR GLOBAL FOR SELECT 1;", "DECLARE c CURSOR GLOBAL FOR SELECT 1;", false)]
    [InlineData("DECLARE c INSENSITIVE CURSOR FOR SELECT 1;", "DECLARE c INSENSITIVE CURSOR FOR SELECT 1;", false)]
    public void Cursors_are_declared_global_so_they_outlive_the_statement(string declare, string sent, bool deallocatedAtBatchEnd)
    {
        var p = Compile(declare);
        Assert.Equal(sent, Statement(p, 1).Sql);
        Assert.Equal(["c"], p.Cursors);
        Assert.Equal(deallocatedAtBatchEnd, p.Code.OfType<EndBatchInstruction>().Single().CleanupSql is not null);
        Assert.Contains("DEALLOCATE GLOBAL [c]", p.CleanupSql, StringComparison.Ordinal);
    }

    [Fact]
    public void Statement_level_values_and_error_functions_become_variables()
    {
        var p = Compile("SELECT @@ROWCOUNT, ROWCOUNT_BIG(), @@ERROR, SCOPE_IDENTITY ( ), @@TRANCOUNT, ERROR_MESSAGE(), ERROR_LINE(), '@@ERROR';");
        Assert.Equal("SELECT @__kiln_rowcount, @__kiln_rowcount, @__kiln_error, @__kiln_scope_identity, (@@TRANCOUNT + @__kiln_tran_offset), @__kiln_error_message, @__kiln_error_line, '@@ERROR';",
            Statement(p, 1).Sql);
    }

    [Fact]
    public void A_declare_does_not_bind_the_variables_it_declares()
    {
        var p = Compile("DECLARE @a int = 1, @b int = @a + @c;");
        var d = Statement(p, 1);
        Assert.Equal(["@c"], d.Variables);
        Assert.Equal(["@a", "@b"], d.Declares.Select(v => v.Name));
        Assert.Equal("int", d.Declares[0].Type);
    }

    [Fact]
    public void Create_procedure_is_sent_alone_as_written()
    {
        var p = Compile("CREATE PROCEDURE dbo.p AS SELECT @@ROWCOUNT;");
        Assert.Equal(StatementKind.Raw, Statement(p, 1).Kind);
        Assert.Contains("@@ROWCOUNT", Statement(p, 1).Sql, StringComparison.Ordinal);
    }

    [Fact]
    public void Statements_inside_try_know_their_catch()
    {
        var p = Compile("BEGIN TRY", "  SELECT 1;", "END TRY", "BEGIN CATCH", "  SELECT 2;", "END CATCH");
        var inTry = Statement(p, 2);
        var inCatch = Statement(p, 5);
        Assert.Single(inTry.Handlers);
        Assert.IsType<NopInstruction>(p.Code[inTry.Handlers[0]]);
        Assert.Equal(0, inTry.CatchDepth);
        Assert.Empty(inCatch.Handlers);
        Assert.Equal(1, inCatch.CatchDepth);
    }

    [Theory]
    [InlineData("DECLARE @c CURSOR;", "Cursor variables")]
    [InlineData("BREAK;", "BREAK outside")]
    [InlineData("GOTO nowhere;", "no label nowhere")]
    [InlineData("THROW;", "outside a CATCH")]
    [InlineData("SELECT FROM WHERE;", "Line 1")]
    public void What_the_debugger_cannot_run_is_refused_with_its_line(string script, string why)
    {
        var errors = Refusals(script);
        Assert.Contains(errors, e => e.Contains(why, StringComparison.Ordinal) && e.StartsWith("Line 1", StringComparison.Ordinal));
    }

    [Fact]
    public void Statements_after_go_count_their_lines_from_the_script()
    {
        var p = Compile("SELECT 1;", "GO", "", "SELECT 2;");
        var second = Statement(p, 4);
        Assert.Equal(1, second.Batch);
        Assert.Equal(3, second.BatchStartLine);
        Assert.Equal(2, p.Code.OfType<EndBatchInstruction>().Count());
    }

    [Fact]
    public void A_statement_never_shares_a_name_with_kilns_own_variables()
    {
        var p = Compile("SELECT @x;");
        Assert.Equal(ImmutableArray.Create("@x"), Statement(p, 1).Variables);
    }
}
