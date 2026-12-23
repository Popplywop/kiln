using System.Collections.Immutable;

using Kiln.Data.Debugging;

namespace Kiln.Tests.Debugging;

/// <summary>Stepping into procedures and functions, driven by <see cref="FakeDebugServer"/>: frames, binding, hand-back, unwinding.</summary>
public class DebugCallTests
{
    private readonly FakeDebugServer _server = new();

    private DebugState Start(params string[] lines) => DebugDriver.Start(string.Join("\n", lines), _server);

    private void Proc(string name, params string[] lines) => _server.Modules[name] = string.Join("\n", lines);

    // dbo.p: line 4 adds @a to @b, line 5 returns 7.
    private void AddProc() => Proc("dbo.p",
        "CREATE PROCEDURE dbo.p @a int, @b int OUTPUT",
        "AS",
        "BEGIN",
        "    SET @b = @a + @b;",
        "    RETURN 7;",
        "END");

    private static DebugBreakpoints InModule(string key, params int[] lines) =>
        new(ImmutableHashSet<int>.Empty, new Dictionary<string, IReadOnlySet<int>> { [key] = lines.ToImmutableHashSet() });

    // ── Step into, over and out ──────────────────────────────────────────────

    [Fact]
    public void Step_into_an_exec_pauses_on_the_procedures_first_statement_with_its_parameters_bound()
    {
        AddProc();
        var s = Start("DECLARE @x int = 1, @rc int;", "EXEC @rc = dbo.p @a = 5, @b = @x OUTPUT;", "PRINT @x;").Step(_server);
        Assert.Equal(2, s.Line());

        s = s.Into(_server);
        Assert.Equal(DebugStatus.Paused, s.Status);
        Assert.Equal(2, s.Frames.Count);
        Assert.Equal("dbo.p", s.Frame.Program.Name);
        Assert.Equal(4, s.Line());
        Assert.Equal(5L, s.Var("@a"));
        Assert.Equal(1L, s.Var("@b"));
        Assert.Null(s.Frame.Find("@x"));
        Assert.Equal("@a = 5, @b = 1", s.Frame.Call!.Arguments);
    }

    [Fact]
    public void Returning_hands_output_parameters_and_the_return_code_back_to_the_caller()
    {
        AddProc();
        var s = Start("DECLARE @x int = 1, @rc int;", "EXEC @rc = dbo.p @a = 5, @b = @x OUTPUT;", "PRINT @x;").Step(_server).Into(_server);
        s = s.Step(_server);
        Assert.Equal(5, s.Line());
        Assert.Equal(6L, s.Var("@b"));

        s = s.Step(_server);
        Assert.Single(s.Frames);
        Assert.Equal(3, s.Line());
        Assert.Equal(6L, s.Var("@x"));
        Assert.Equal(7L, s.Var("@rc"));
    }

    [Fact]
    public void A_parameter_not_given_takes_its_default_and_positional_arguments_bind_in_order()
    {
        Proc("dbo.d",
            "CREATE PROCEDURE dbo.d @a int, @b int = 10",
            "AS",
            "PRINT @a + @b;");
        var s = Start("EXEC dbo.d 1;").Into(_server);
        Assert.Equal(3, s.Line());
        Assert.Equal(1L, s.Var("@a"));
        Assert.Equal(10L, s.Var("@b"));
        s.Step(_server);
        Assert.Equal(["11"], _server.Printed);
    }

    [Fact]
    public void Step_over_runs_the_exec_as_one_statement()
    {
        AddProc();
        var s = Start("DECLARE @x int = 1;", "EXEC dbo.p @a = 5, @b = @x OUTPUT;", "PRINT @x;").Step(_server).Step(_server);
        Assert.Single(s.Frames);
        Assert.Equal(3, s.Line());
        Assert.DoesNotContain(_server.Requests, r => r.Kind == DebugRequestKind.Resolve);
        Assert.Contains(_server.Requests, r => r.Sql.StartsWith("EXEC dbo.p", StringComparison.Ordinal));
    }

    [Fact]
    public void Step_out_runs_the_rest_of_the_procedure_and_pauses_in_the_caller_after_the_call()
    {
        AddProc();
        var s = Start("DECLARE @x int = 1;", "EXEC dbo.p 5, @x OUTPUT;", "PRINT @x;").Step(_server).Into(_server);
        s = s.Out(_server);
        Assert.Single(s.Frames);
        Assert.Equal(3, s.Line());
        Assert.Equal(6L, s.Var("@x"));
    }

    [Fact]
    public void Step_out_at_the_script_runs_to_the_end()
    {
        var s = Start("PRINT 1;", "PRINT 2;").Out(_server);
        Assert.Equal(DebugStatus.Finished, s.Status);
    }

    [Fact]
    public void Stepping_over_the_last_statement_of_a_procedure_pauses_in_the_caller()
    {
        Proc("dbo.one", "CREATE PROCEDURE dbo.one AS", "PRINT 1;");
        var s = Start("EXEC dbo.one;", "PRINT 2;").Into(_server);
        Assert.Equal(2, s.Line());
        Assert.Equal(2, s.Frames.Count);
        s = s.Step(_server);
        Assert.Single(s.Frames);
        Assert.Equal(2, s.Line());
    }

    [Fact]
    public void Procedures_nest_and_each_frame_has_its_own_variables()
    {
        Proc("dbo.caller",
            "CREATE PROCEDURE dbo.caller @n int",
            "AS",
            "DECLARE @local int = @n + 1;",
            "EXEC dbo.callee @local;",
            "PRINT @local;");
        Proc("dbo.callee",
            "CREATE PROCEDURE dbo.callee @m int",
            "AS",
            "DECLARE @local int = 100;",
            "PRINT @m + @local;");
        var s = Start("EXEC dbo.caller 1;").Into(_server).Step(_server);
        Assert.Equal(4, s.Line());
        s = s.Into(_server);
        Assert.Equal(3, s.Frames.Count);
        Assert.Equal(2L, s.Var("@m"));
        s = s.Step(_server);
        Assert.Equal(100L, s.Var("@local"));
        Assert.Equal(2L, s.Frames[1].Find("@local")!.Value);
        s = s.Out(_server);
        Assert.Equal(2, s.Frames.Count);
        Assert.Equal(5, s.Line());
        s = s.Out(_server);
        Assert.Equal(DebugStatus.Finished, s.Status);
        Assert.Equal(["102", "2"], _server.Printed);
    }

    [Fact]
    public void Inside_a_procedure_nestlevel_counts_the_frames()
    {
        Proc("dbo.n", "CREATE PROCEDURE dbo.n AS", "SELECT @@NESTLEVEL, @@PROCID;");
        var s = Start("EXEC dbo.n;").Into(_server).Step(_server);
        Assert.Matches(@"^SELECT \(@@NESTLEVEL \+ 1\), \d+;?$", _server.Requests[^1].Sql.Trim());
    }

    // ── Functions ────────────────────────────────────────────────────────────

    [Fact]
    public void Step_into_a_scalar_function_assigned_to_a_variable_hands_its_value_back()
    {
        _server.Modules["dbo.f"] = "CREATE FUNCTION dbo.f(@v int, @w int = 3) RETURNS int\nAS\nBEGIN\n    RETURN @v + @w;\nEND";
        var s = Start("DECLARE @x int = 1, @y int;", "SET @y = dbo.f(@x, DEFAULT);", "PRINT @y;").Step(_server).Into(_server);
        Assert.Equal("dbo.f", s.Frame.Program.Name);
        Assert.Equal(4, s.Line());
        Assert.Equal(3L, s.Var("@w"));
        s = s.Step(_server);
        Assert.Single(s.Frames);
        Assert.Equal(3, s.Line());
        Assert.Equal(4L, s.Var("@y"));
    }

    [Fact]
    public void A_function_inside_a_larger_expression_is_one_step()
    {
        _server.Modules["dbo.f"] = "CREATE FUNCTION dbo.f(@v int) RETURNS int AS BEGIN RETURN @v; END";
        var s = Start("DECLARE @y int;", "SET @y = dbo.f(1) + 1;", "PRINT 2;").Step(_server).Into(_server);
        Assert.Equal(3, s.Line());
        Assert.Single(s.Frames);
        Assert.DoesNotContain(_server.Requests, r => r.Kind == DebugRequestKind.Resolve);
    }

    // ── Breakpoints in modules ───────────────────────────────────────────────

    [Fact]
    public void Continue_steps_into_a_procedure_that_has_a_breakpoint_and_stops_there()
    {
        AddProc();
        var bps = InModule("db.dbo.p", 5);
        var s = Start("DECLARE @x int = 1;", "EXEC dbo.p 5, @x OUTPUT;", "PRINT @x;").Go(DebugMode.Continue, _server, bps);
        Assert.Equal(DebugStatus.Paused, s.Status);
        Assert.Equal(2, s.Frames.Count);
        Assert.Equal(5, s.Line());
        s = s.Go(DebugMode.Continue, _server, bps);
        Assert.Equal(DebugStatus.Finished, s.Status);
        Assert.Equal(["6"], _server.Printed);
    }

    [Fact]
    public void Step_over_an_exec_stops_at_a_breakpoint_inside_it_but_not_elsewhere_in_it()
    {
        AddProc();
        var bps = InModule("db.dbo.p", 5);
        var s = Start("DECLARE @x int = 1;", "EXEC dbo.p 5, @x OUTPUT;", "PRINT @x;").Go(DebugMode.StepOver, _server, bps);
        s = s.Go(DebugMode.StepOver, _server, bps);
        Assert.Equal(5, s.Line());
        Assert.Equal(2, s.Frames.Count);
    }

    [Fact]
    public void A_procedure_without_breakpoints_is_not_looked_up_by_continue()
    {
        AddProc();
        var bps = InModule("db.dbo.other", 1);
        Start("DECLARE @x int = 1;", "EXEC dbo.p 5, @x OUTPUT;").Go(DebugMode.Continue, _server, bps);
        Assert.DoesNotContain(_server.Requests, r => r.Kind == DebugRequestKind.Resolve);
    }

    // ── Errors ───────────────────────────────────────────────────────────────

    [Fact]
    public void An_error_in_a_procedure_goes_to_the_callers_catch_with_the_procedure_named()
    {
        Proc("dbo.bad",
            "CREATE PROCEDURE dbo.bad",
            "AS",
            "THROW 50001, 'boom', 1;",
            "PRINT 'not reached';");
        var s = Start(
            "DECLARE @p nvarchar(128), @line int;",
            "BEGIN TRY",
            "    EXEC dbo.bad;",
            "END TRY",
            "BEGIN CATCH",
            "    SET @p = ERROR_PROCEDURE();",
            "    SET @line = ERROR_LINE();",
            "END CATCH").Step(_server).Into(_server);
        Assert.Equal(2, s.Frames.Count);
        s = s.Step(_server);
        Assert.True(_server.Requests[^1].InTry);
        Assert.Single(s.Frames);
        Assert.Equal(6, s.Line());
        s = s.Step(_server).Step(_server);
        Assert.Equal("bad", s.Var("@p"));
        Assert.Equal(3L, s.Var("@line"));
        Assert.Empty(_server.Printed);
    }

    [Fact]
    public void An_error_that_aborts_the_batch_inside_a_procedure_leaves_every_frame()
    {
        Proc("dbo.abort",
            "CREATE PROCEDURE dbo.abort AS",
            "BEGIN",
            "    CREATE TABLE #made (a int);",
            "    EXEC abort_batch;",
            "END");
        var s = Start("EXEC dbo.abort;", "PRINT 1;", "GO", "PRINT 2;").Into(_server).Step(_server).Step(_server);
        Assert.NotNull(s.Error);
        Assert.Equal("abort", s.Error!.Procedure);
        Assert.Equal(2, s.Frames.Count);
        s = s.Step(_server);
        Assert.Single(s.Frames);
        Assert.Equal(4, s.Line());
        Assert.Contains("DROP TABLE #made", _server.Housekeeping);
    }

    [Fact]
    public void Nesting_deeper_than_32_levels_raises_error_217()
    {
        Proc("dbo.r",
            "CREATE PROCEDURE dbo.r AS",
            "EXEC dbo.r;",
            "PRINT 'never';");
        var bps = InModule("db.dbo.r", 3);
        var s = Start("EXEC dbo.r;").Go(DebugMode.Continue, _server, bps);
        Assert.Equal(217, s.Error?.Number);
        Assert.Equal(DebugState.MaxNesting + 1, s.Frames.Count);
    }

    // ── What a return removes ────────────────────────────────────────────────

    [Fact]
    public void Temp_tables_a_procedure_creates_are_dropped_when_it_returns()
    {
        Proc("dbo.t",
            "CREATE PROCEDURE dbo.t AS",
            "BEGIN",
            "    DECLARE @v TABLE (a int);",
            "    CREATE TABLE #mine (a int);",
            "    PRINT 1;",
            "END");
        var s = Start("CREATE TABLE #theirs (a int);", "EXEC dbo.t;", "PRINT 2;").Step(_server).Into(_server).Out(_server);
        Assert.Equal(3, s.Line());
        Assert.Contains("DROP TABLE #mine", _server.Housekeeping);
        Assert.Contains(_server.Housekeeping, h => h.StartsWith("DROP TABLE #kiln_dbg_t_", StringComparison.Ordinal));
        Assert.DoesNotContain("DROP TABLE #theirs", _server.Housekeeping);
    }

    [Fact]
    public void Stopping_inside_a_procedure_cleans_up_every_frame()
    {
        Proc("dbo.t", "CREATE PROCEDURE dbo.t AS", "BEGIN", "    CREATE TABLE #mine (a int);", "    PRINT 1;", "END");
        var s = Start("DECLARE @v TABLE (a int);", "EXEC dbo.t;").Step(_server).Into(_server).Step(_server);
        Assert.Contains("DROP TABLE #mine", s.EndCleanupSql);
        Assert.Contains("#kiln_dbg_t_", s.EndCleanupSql);
    }

    // ── What is not stepped into ─────────────────────────────────────────────

    [Fact]
    public void A_clr_procedure_runs_as_one_step_with_a_notice()
    {
        Proc("dbo.clr", "CREATE PROCEDURE dbo.clr AS EXTERNAL NAME a.b.c");
        _server.ModuleTypes["dbo.clr"] = "PC";
        var s = Start("EXEC dbo.clr;", "PRINT 1;").Into(_server);
        Assert.Single(s.Frames);
        Assert.Equal(2, s.Line());
        Assert.Contains(s.Notes, n => n.Contains("CLR", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("EXEC ('SELECT 1');", "dynamic SQL")]
    [InlineData("EXEC sp_executesql N'SELECT 1';", "dynamic SQL")]
    [InlineData("EXEC KILN_LOOPBACK.master.dbo.sp_who;", "linked server")]
    public void Calls_that_cannot_be_stepped_into_say_why(string statement, string why)
    {
        var s = Start(statement, "PRINT 1;").Into(_server);
        Assert.Equal(2, s.Line());
        Assert.Contains(s.Notes, n => n.Contains(why, StringComparison.Ordinal));
    }

    [Fact]
    public void A_call_the_binding_refuses_runs_as_one_step_so_the_server_raises_its_own_error()
    {
        AddProc();
        var s = Start("EXEC dbo.p 1, 2, 3;", "PRINT 1;").Into(_server);
        Assert.Single(s.Frames);
        Assert.Contains(s.Notes, n => n.Contains("too many arguments", StringComparison.Ordinal));
    }

    [Fact]
    public void A_procedure_in_another_database_switches_the_session_there_and_back()
    {
        _server.Modules["dbo.far"] = "CREATE PROCEDURE dbo.far AS\nPRINT 1;";
        var s = Start("EXEC other.dbo.far;", "PRINT 2;").Into(_server);
        Assert.Equal(2, s.Frames.Count);
        Assert.Equal(["USE [other]"], _server.Housekeeping);
        s = s.Step(_server);
        Assert.Equal(["USE [other]", "USE [db]"], _server.Housekeeping);
    }
}
