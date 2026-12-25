using System.Collections.Immutable;

using Kiln.Data.Debugging;

namespace Kiln.Tests.Debugging;

/// <summary>The interpreter's control flow, driven by <see cref="FakeDebugServer"/>: no SQL Server needed.</summary>
public class DebugStateTests
{
    private readonly FakeDebugServer _server = new();

    private DebugState Start(params string[] lines) => DebugDriver.Start(string.Join("\n", lines), _server);

    // ── Stepping ─────────────────────────────────────────────────────────────

    [Fact]
    public void Starting_pauses_on_the_first_statement_without_running_anything()
    {
        var s = Start("DECLARE @a int = 1;", "SET @a = @a + 1;");
        Assert.Equal(DebugStatus.Paused, s.Status);
        Assert.Equal(1, s.Line());
        Assert.Empty(_server.Requests);
    }

    [Fact]
    public void A_step_runs_one_statement_and_stops_at_the_next()
    {
        var s = Start("DECLARE @a int = 1;", "SET @a = @a + 1;", "PRINT @a;").Step(_server);
        Assert.Equal(2, s.Line());
        Assert.Equal(1L, s.Var("@a"));
        s = s.Step(_server);
        Assert.Equal(3, s.Line());
        Assert.Equal(2L, s.Var("@a"));
        s = s.Step(_server);
        Assert.Equal(DebugStatus.Finished, s.Status);
        Assert.Equal(["2"], _server.Printed);
    }

    [Fact]
    public void A_statement_gets_the_variables_it_mentions_and_no_others()
    {
        var s = Start("DECLARE @a int = 1, @b int = 2;", "SET @a = @a + 5;").Step(_server).Step(_server);
        var last = _server.Requests[^1];
        Assert.Equal(["@a"], last.Inputs.Select(v => v.Name));
        Assert.Equal(6L, s.Var("@a"));
        Assert.Equal(2L, s.Var("@b"));
    }

    [Fact]
    public void A_declare_without_a_value_runs_nothing_on_the_server()
    {
        var s = Start("DECLARE @a int;", "SET @a = 3;").Step(_server);
        Assert.Empty(_server.Requests);
        Assert.Null(s.Var("@a"));
        Assert.Equal(2, s.Line());
    }

    // ── IF and WHILE ─────────────────────────────────────────────────────────

    [Theory]
    [InlineData(1, "1")]
    [InlineData(2, "2")]
    public void An_if_takes_one_branch(int value, string printed)
    {
        var s = Start($"DECLARE @a int = {value};", "IF @a = 1", "  PRINT 1;", "ELSE", "  PRINT 2;");
        s = s.Go(DebugMode.Continue, _server);
        Assert.Equal(DebugStatus.Finished, s.Status);
        Assert.Equal([printed], _server.Printed);
    }

    [Fact]
    public void Stepping_through_an_if_stops_at_its_test_then_at_the_branch_taken()
    {
        var s = Start("DECLARE @a int = 2;", "IF @a = 1", "  PRINT 1;", "ELSE", "  PRINT 2;", "PRINT 3;").Step(_server);
        Assert.Equal(2, s.Line());
        s = s.Step(_server);
        Assert.Equal(5, s.Line());
        s = s.Step(_server);
        Assert.Equal(6, s.Line());
    }

    [Fact]
    public void A_while_loop_runs_until_its_test_is_false()
    {
        var s = Start("DECLARE @i int = 0;", "WHILE @i < 3", "BEGIN", "  SET @i = @i + 1;", "  PRINT @i;", "END", "PRINT 99;");
        s = s.Go(DebugMode.Continue, _server);
        Assert.Equal(DebugStatus.Finished, s.Status);
        Assert.Equal(["1", "2", "3", "99"], _server.Printed);
    }

    [Fact]
    public void Break_leaves_the_loop_and_continue_goes_back_to_its_test()
    {
        Start(
            "DECLARE @i int = 0;",
            "WHILE @i < 10",
            "BEGIN",
            "  SET @i = @i + 1;",
            "  IF @i = 2 CONTINUE;",
            "  IF @i = 4 BREAK;",
            "  PRINT @i;",
            "END",
            "PRINT 99;").Go(DebugMode.Continue, _server);
        Assert.Equal(["1", "3", "99"], _server.Printed);
    }

    [Fact]
    public void Stepping_onto_a_break_stops_on_it()
    {
        var s = Start("DECLARE @i int = 0;", "WHILE @i < 10", "BEGIN", "  BREAK;", "END", "PRINT 1;");
        s = s.Step(_server).Step(_server);
        Assert.Equal(4, s.Line());
        s = s.Step(_server);
        Assert.Equal(6, s.Line());
    }

    // ── Breakpoints and continue ─────────────────────────────────────────────

    [Fact]
    public void Continue_stops_at_a_breakpoint_each_time_a_loop_reaches_it()
    {
        var s = Start("DECLARE @i int = 0;", "WHILE @i < 3", "BEGIN", "  SET @i = @i + 1;", "END", "PRINT @i;");
        s = s.Go(DebugMode.Continue, _server, 4);
        Assert.Equal(4, s.Line());
        Assert.Equal(0L, s.Var("@i"));
        s = s.Go(DebugMode.Continue, _server, 4);
        Assert.Equal(1L, s.Var("@i"));
        s = s.Go(DebugMode.Continue, _server, 4).Go(DebugMode.Continue, _server, 4);
        Assert.Equal(DebugStatus.Finished, s.Status);
        Assert.Equal(["3"], _server.Printed);
    }

    [Fact]
    public void A_breakpoint_on_any_line_of_a_statement_stops_on_it()
    {
        var s = Start("DECLARE @a int = 1;", "SET @a =", "  @a + 1;", "PRINT @a;");
        s = s.Go(DebugMode.Continue, _server, 3);
        Assert.Equal(2, s.Line());
    }

    [Fact]
    public void Step_out_of_the_script_runs_to_the_end_but_still_stops_at_a_breakpoint()
    {
        var s = Start("PRINT 1;", "PRINT 2;", "PRINT 3;").Go(DebugMode.StepOut, _server, 3);
        Assert.Equal(3, s.Line());
        s = s.Go(DebugMode.StepOut, _server);
        Assert.Equal(DebugStatus.Finished, s.Status);
    }

    // ── TRY and CATCH ────────────────────────────────────────────────────────

    [Fact]
    public void An_error_inside_try_goes_to_catch_with_the_error_for_error_message()
    {
        var s = Start(
            "BEGIN TRY",
            "  PRINT 1/0;",
            "  PRINT 2;",
            "END TRY",
            "BEGIN CATCH",
            "  PRINT ERROR_MESSAGE();",
            "END CATCH",
            "PRINT 3;");
        Assert.True(_server.Requests.Count == 0);
        s = s.Step(_server);
        Assert.Equal(6, s.Line());
        Assert.Equal("Divide by zero error encountered.", s.Frame.Caught.Single().Message);
        Assert.True(_server.Requests[0].InTry);
        s = s.Go(DebugMode.Continue, _server);
        Assert.Equal(["Divide by zero error encountered.", "3"], _server.Printed);
        // Leaving the CATCH block forgets the error, as ERROR_MESSAGE() does.
        Assert.Null(_server.Requests[^1].Handling);
    }

    [Fact]
    public void Try_without_an_error_skips_its_catch()
    {
        Start("BEGIN TRY", "  PRINT 1;", "END TRY", "BEGIN CATCH", "  PRINT 2;", "END CATCH", "PRINT 3;").Go(DebugMode.Continue, _server);
        Assert.Equal(["1", "3"], _server.Printed);
    }

    [Fact]
    public void Throw_with_no_arguments_rethrows_to_the_outer_catch()
    {
        var s = Start(
            "BEGIN TRY",
            "  BEGIN TRY",
            "    THROW 50001, 'inner', 1;",
            "  END TRY",
            "  BEGIN CATCH",
            "    THROW;",
            "  END CATCH",
            "END TRY",
            "BEGIN CATCH",
            "  PRINT ERROR_MESSAGE();",
            "END CATCH").Go(DebugMode.Continue, _server);
        Assert.Equal(DebugStatus.Finished, s.Status);
        Assert.Equal(["inner"], _server.Printed);
    }

    [Fact]
    public void An_uncaught_rethrow_pauses_with_the_error_and_skips_the_rest_of_the_batch()
    {
        var s = Start("BEGIN TRY", "  THROW 50001, 'boom', 1;", "END TRY", "BEGIN CATCH", "  THROW;", "END CATCH", "PRINT 1;", "GO", "PRINT 2;")
            .Go(DebugMode.Continue, _server);
        Assert.Equal(DebugStatus.Paused, s.Status);
        Assert.Equal(5, s.Line());
        Assert.Equal("boom", s.Error!.Message);
        Assert.True(s.ErrorFromKiln);
        s = s.Go(DebugMode.Continue, _server);
        Assert.Equal(["2"], _server.Printed);
    }

    // ── Errors outside TRY ───────────────────────────────────────────────────

    [Fact]
    public void An_error_outside_try_pauses_on_the_failing_statement_and_the_next_step_goes_on()
    {
        var s = Start("PRINT 1/0;", "PRINT 2;").Go(DebugMode.Continue, _server);
        Assert.Equal(DebugStatus.Paused, s.Status);
        Assert.Equal(1, s.Line());
        Assert.Equal(8134, s.Error!.Number);
        Assert.False(s.ErrorFromKiln);
        s = s.Step(_server);
        Assert.Null(s.Error);
        Assert.Equal(2, s.Line());
        s = s.Step(_server);
        Assert.Equal(["2"], _server.Printed);
    }

    [Fact]
    public void An_error_that_aborts_the_batch_goes_on_at_the_next_batch()
    {
        var s = Start("DECLARE @a int = 1;", "EXEC abort_batch;", "PRINT @a;", "GO", "PRINT 7;").Go(DebugMode.Continue, _server);
        Assert.Equal(2, s.Line());
        s = s.Go(DebugMode.Continue, _server);
        Assert.Equal(["7"], _server.Printed);
    }

    [Fact]
    public void An_error_in_an_if_test_leaves_the_whole_if()
    {
        var s = Start("IF 1/0 = 1", "  PRINT 1;", "ELSE", "  PRINT 2;", "PRINT 3;").Go(DebugMode.Continue, _server);
        Assert.Equal(1, s.Line());
        s.Go(DebugMode.Continue, _server);
        Assert.Equal(["3"], _server.Printed);
    }

    // ── RETURN, GOTO, GO ─────────────────────────────────────────────────────

    [Fact]
    public void Return_ends_the_batch_and_the_next_batch_runs()
    {
        Start("PRINT 1;", "RETURN;", "PRINT 2;", "GO", "PRINT 3;").Go(DebugMode.Continue, _server);
        Assert.Equal(["1", "3"], _server.Printed);
    }

    [Fact]
    public void Goto_jumps_to_its_label()
    {
        Start("PRINT 1;", "GOTO skip;", "PRINT 2;", "skip:", "PRINT 3;").Go(DebugMode.Continue, _server);
        Assert.Equal(["1", "3"], _server.Printed);
    }

    [Fact]
    public void Go_ends_the_variables_scope()
    {
        var s = Start("DECLARE @a int = 1;", "GO", "PRINT 5;").Step(_server);
        Assert.Equal(3, s.Line());
        Assert.Empty(s.Frame.Variables);
    }

    [Fact]
    public void Go_with_a_count_runs_its_batch_that_many_times()
    {
        Start("DECLARE @a int = 4;", "PRINT @a;", "GO 3").Go(DebugMode.Continue, _server);
        Assert.Equal(["4", "4", "4"], _server.Printed);
    }

    [Fact]
    public void A_loop_that_never_reaches_the_server_pauses_instead_of_hanging()
    {
        var s = Start("again:", "GOTO again;").Go(DebugMode.Continue, _server);
        Assert.Equal(DebugStatus.Paused, s.Status);
        Assert.Contains(s.Notes, n => n.Contains("never reached the server", StringComparison.Ordinal));
    }

    // ── Declarations in loops ────────────────────────────────────────────────

    [Fact]
    public void A_declare_without_a_value_in_a_loop_keeps_the_value_from_the_last_pass()
    {
        Start(
            "DECLARE @i int = 0;",
            "WHILE @i < 2",
            "BEGIN",
            "  DECLARE @kept int;",
            "  SET @i = @i + 1;",
            "  IF @i = 1 SET @kept = 42;",
            "  PRINT @kept;",
            "END").Go(DebugMode.Continue, _server);
        Assert.Equal(["42", "42"], _server.Printed);
    }

    // ── Transactions ─────────────────────────────────────────────────────────

    [Fact]
    public void Commit_with_no_transaction_of_the_scripts_own_is_refused_as_the_server_would()
    {
        var s = Start("COMMIT;", "PRINT 1;").Go(DebugMode.Continue, _server);
        Assert.Equal(3902, s.Error!.Number);
        Assert.True(s.ErrorFromKiln);
        Assert.Empty(_server.Requests);
        Assert.Equal(1, _server.TranCount);
    }

    [Fact]
    public void Begin_tran_then_commit_reaches_the_server()
    {
        var s = Start("BEGIN TRAN;", "COMMIT;", "PRINT @@TRANCOUNT;").Go(DebugMode.Continue, _server);
        Assert.Equal(DebugStatus.Finished, s.Status);
        Assert.Equal(["0"], _server.Printed);
        Assert.Equal(1, _server.TranCount);
    }

    [Fact]
    public void As_it_runs_no_transaction_is_opened_and_a_rollback_is_only_the_scripts_own()
    {
        _server.TranCount = 0;
        var s = DebugDriver.Start("PRINT @@TRANCOUNT;\nBEGIN TRAN;\nPRINT @@TRANCOUNT;\nROLLBACK;\nPRINT @@TRANCOUNT;\nCOMMIT;", _server, SystemValues.AsItRuns()).Go(DebugMode.Continue, _server);
        Assert.Equal(["0", "1", "0"], _server.Printed);
        Assert.Equal(3902, s.Error!.Number);
        Assert.Empty(s.Notes);
        Assert.All(_server.Requests, r => Assert.DoesNotContain("BEGIN TRANSACTION", DebugBatch.Build(r).Sql, StringComparison.Ordinal));
    }

    [Fact]
    public void As_it_runs_a_transaction_that_was_open_before_counts_as_the_scripts()
    {
        _server.TranCount = 1;
        DebugDriver.Start("PRINT @@TRANCOUNT;\nCOMMIT;\nPRINT @@TRANCOUNT;", _server, SystemValues.AsItRuns(1)).Go(DebugMode.Continue, _server);
        Assert.Equal(["1", "0"], _server.Printed);
    }

    [Fact]
    public void A_script_rollback_that_ends_the_debug_transaction_is_noted()
    {
        var s = Start("BEGIN TRAN;", "ROLLBACK;", "PRINT 1;").Go(DebugMode.Continue, _server);
        Assert.Contains(s.Notes, n => n.Contains("rolled back the debugger's transaction", StringComparison.Ordinal));
        Assert.Equal(0, s.System.TranCount);
    }

    [Fact]
    public void Rowcount_is_what_the_previous_statement_left()
    {
        _server.RowsAffected = 5;
        Start("DECLARE @n int;", "UPDATE t SET a = 1;", "SET @n = @@ROWCOUNT;", "PRINT @n;").Go(DebugMode.Continue, _server);
        Assert.Equal(["5"], _server.Printed);
        Assert.Contains("@__kiln_rowcount", _server.Requests[1].Sql, StringComparison.Ordinal);
    }

    // ── Cancel, watches ──────────────────────────────────────────────────────

    [Fact]
    public void A_cancelled_statement_pauses_on_itself_unrun()
    {
        var (s, request) = Start("PRINT 1;", "PRINT 2;").Go(DebugMode.StepOver, ImmutableHashSet<int>.Empty);
        Assert.NotNull(request);
        s = s.Apply(new DebugOutcome(false, ImmutableDictionary<string, object?>.Empty, Cancelled: true), ImmutableHashSet<int>.Empty).State;
        Assert.Equal(DebugStatus.Paused, s.Status);
        Assert.Equal(1, s.Line());
    }

    [Fact]
    public async Task A_watch_binds_the_variables_it_mentions()
    {
        var s = Start("DECLARE @a int = 3, @b int = 4;", "PRINT 1;").Step(_server);
        var r = s.WatchRequest("@a + @b", out var error);
        Assert.Null(error);
        Assert.Equal(["@a", "@b"], r!.Inputs.Select(v => v.Name));
        Assert.Equal(7L, (await _server.WatchAsync("@a + @b", r, TestContext.Current.CancellationToken)).Value);
    }

    [Fact]
    public void A_watch_that_does_not_parse_says_why()
    {
        var s = Start("PRINT 1;");
        Assert.Null(s.WatchRequest("'unclosed", out var error));
        Assert.NotNull(error);
    }
}
