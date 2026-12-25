using System.Collections.Immutable;

using Kiln.Data.Debugging;
using Kiln.Data.Execution;
using Kiln.Tests.Execution;

namespace Kiln.Tests.Debugging;

/// <summary>
/// Stepping into procedures and functions with the real executor: test procedures are created in tempdb for each test
/// and dropped after. Skipped without <c>KILN_TEST_CONNECTION</c>.
/// </summary>
public sealed class DebugCallIntegrationTests : IAsyncLifetime
{
    private readonly string _g = Guid.NewGuid().ToString("N")[..12];
    private readonly List<QueryEvent> _events = [];
    private SqlSession? _session;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static bool HasServer => !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("KILN_TEST_CONNECTION"));

    private string Add => "kz_add_" + _g;

    private string Caller => "kz_caller_" + _g;

    private string Bad => "kz_bad_" + _g;

    private string Temp => "kz_temp_" + _g;

    private string Fn => "kz_f_" + _g;

    public async ValueTask InitializeAsync()
    {
        if (!HasServer) return;
        await using var s = await TestServer.OpenAsync();
        foreach (var sql in new[]
        {
            $"""
            CREATE PROCEDURE dbo.{Add} @a int, @b int = 10 OUTPUT
            AS
            BEGIN
                SET NOCOUNT ON;
                SET @b = @a + @b;
                RETURN 7;
            END
            """,
            $"""
            CREATE PROCEDURE dbo.{Caller} @n int
            AS
            BEGIN
                DECLARE @r int = 0;
                EXEC dbo.{Add} @n, @r OUTPUT;
                SELECT @r AS r, @@NESTLEVEL AS lvl;
            END
            """,
            $"""
            CREATE PROCEDURE dbo.{Bad}
            AS
            BEGIN
                THROW 50001, 'boom', 1;
            END
            """,
            $"""
            CREATE PROCEDURE dbo.{Temp}
            AS
            BEGIN
                CREATE TABLE #kz_made (a int);
                INSERT #kz_made VALUES (1);
            END
            """,
            $"""
            CREATE FUNCTION dbo.{Fn}(@v int) RETURNS int
            AS
            BEGIN
                RETURN @v * 2;
            END
            """,
        })
        {
            var events = await TestServer.RunAsync(s, "USE tempdb;", ct: Ct);
            events = await TestServer.RunAsync(s, sql, ct: Ct);
            Assert.DoesNotContain(events, e => e is QueryError);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_session is not null) await _session.DisposeAsync();
        if (!HasServer) return;
        await using var s = await TestServer.OpenAsync();
        await TestServer.RunAsync(s,
            $"USE tempdb; DROP PROCEDURE IF EXISTS dbo.{Add}, dbo.{Caller}, dbo.{Bad}, dbo.{Temp}; DROP FUNCTION IF EXISTS dbo.{Fn};", ct: Ct);
    }

    private async Task<DebugExecutor> Executor(string database = "tempdb")
    {
        if (_session is null)
        {
            _session = await TestServer.OpenAsync();
            await TestServer.RunAsync(_session, $"USE [{database}];", ct: Ct);
        }
        return new DebugExecutor(_session);
    }

    private async Task<DebugState> Settle(DebugAdvance advance, DebugBreakpoints? breakpoints = null)
    {
        var executor = await Executor();
        var bps = breakpoints ?? DebugBreakpoints.None;
        var (state, request) = advance;
        while (request is not null)
        {
            DebugOutcome? outcome = null;
            var sets = _events.OfType<ResultSetStarted>().Count();
            await foreach (var e in executor.RunAsync(request, sets, Ct))
            {
                if (e is DebugQueryEvent q) _events.Add(q.Event);
                else if (e is DebugCompleted done) outcome = done.Outcome;
            }
            (state, request) = state.Apply(outcome!, bps);
        }
        return state;
    }

    private async Task<DebugState> Start(string script)
    {
        var compiled = DebugCompiler.Compile(script, tag: "it");
        Assert.Empty(compiled.Errors);
        return await Settle(DebugState.Start(compiled.Program!, "it"));
    }

    private Task<DebugState> Go(DebugState s, DebugMode mode, DebugBreakpoints? breakpoints = null) =>
        Settle(s.Go(mode, breakpoints ?? DebugBreakpoints.None), breakpoints);

    private static void SkipWithoutServer() => Assert.SkipWhen(!HasServer, "KILN_TEST_CONNECTION is not set; integration tests need a SQL Server.");

    private object?[] LastRow() => _events.OfType<RowsReceived>().Last().Rows.Last();

    private void NoErrors() => Assert.DoesNotContain(_events, e => e is QueryError);

    [Fact]
    public async Task Output_parameters_and_the_return_code_come_back_from_a_stepped_into_procedure()
    {
        SkipWithoutServer();
        var s = await Start($"DECLARE @x int = 1, @rc int;\nEXEC @rc = dbo.{Add} @a = 5, @b = @x OUTPUT;\nSELECT @x AS x, @rc AS rc;");
        s = await Go(s, DebugMode.StepOver);
        s = await Go(s, DebugMode.StepInto);
        Assert.Equal(2, s.Frames.Count);
        Assert.Equal(5, s.Frame.Find("@a")!.Value);
        Assert.Equal(1, s.Frame.Find("@b")!.Value);
        Assert.Equal(4, s.CurrentSpan!.Value.StartLine);
        s = await Go(s, DebugMode.Continue);
        Assert.Equal(DebugStatus.Finished, s.Status);
        NoErrors();
        Assert.Equal([6, 7], LastRow());
    }

    [Fact]
    public async Task A_procedure_stepped_into_in_a_doomed_transaction_returns_and_leaves_it_doomed()
    {
        SkipWithoutServer();
        var s = await Start($"""
            BEGIN TRY
                BEGIN TRAN;
                SELECT CONVERT(int, 'x') AS x;
            END TRY
            BEGIN CATCH
                DECLARE @x int = 1;
                EXEC dbo.{Add} @a = 5, @b = @x OUTPUT;
                SELECT @x AS x, @@TRANCOUNT AS trans, XACT_STATE() AS state;
                SELECT 1 AS a INTO #kz_refused;
                ROLLBACK;
                SELECT @@TRANCOUNT AS trans, XACT_STATE() AS state;
            END CATCH
            """);
        var deepest = 0;
        var errors = new List<int>();
        for (var i = 0; i < 40 && s.Status != DebugStatus.Finished; i++)
        {
            s = await Go(s, DebugMode.StepInto);
            deepest = Math.Max(deepest, s.Frames.Count);
            if (s.Error is { } e) errors.Add(e.Number);
        }
        Assert.Equal(DebugStatus.Finished, s.Status);
        Assert.Equal(2, deepest);
        Assert.Equal([3930], errors);
        var rows = _events.OfType<RowsReceived>().SelectMany(r => r.Rows).Select(r => string.Join(',', r)).ToList();
        Assert.Equal(["6,1,-1", "0,0"], rows);
    }

    [Fact]
    public async Task Nested_procedures_step_in_twice_and_out_twice_with_their_nesting_level()
    {
        SkipWithoutServer();
        var s = await Start($"EXEC dbo.{Caller} 3;\nSELECT 'done';");
        s = await Go(s, DebugMode.StepInto);
        s = await Go(s, DebugMode.StepOver);
        Assert.Equal(5, s.CurrentSpan!.Value.StartLine);
        s = await Go(s, DebugMode.StepInto);
        Assert.Equal(3, s.Frames.Count);
        Assert.Equal(3, s.Frame.Find("@a")!.Value);
        Assert.Equal(0, s.Frame.Find("@b")!.Value);
        s = await Go(s, DebugMode.StepOut);
        Assert.Equal(2, s.Frames.Count);
        Assert.Equal(3, s.Frame.Find("@r")!.Value);
        s = await Go(s, DebugMode.StepOut);
        Assert.Single(s.Frames);
        NoErrors();
        // SELECT @r, @@NESTLEVEL ran in the caller's frame, one level down, as it would in a real run.
        Assert.Equal([3, 1], _events.OfType<RowsReceived>().Single(r => r.Rows[0].Length == 2).Rows[0]);
    }

    [Fact]
    public async Task An_error_in_a_procedure_is_caught_by_the_callers_catch_which_sees_the_procedure()
    {
        SkipWithoutServer();
        var s = await Start($"BEGIN TRY\n    EXEC dbo.{Bad};\nEND TRY\nBEGIN CATCH\n    SELECT ERROR_PROCEDURE() AS p, ERROR_NUMBER() AS n, ERROR_LINE() AS l;\nEND CATCH");
        s = await Go(s, DebugMode.StepInto);
        Assert.Equal(2, s.Frames.Count);
        s = await Go(s, DebugMode.StepOver);
        Assert.Single(s.Frames);
        Assert.Null(s.Error);
        s = await Go(s, DebugMode.Continue);
        Assert.Equal(DebugStatus.Finished, s.Status);
        Assert.Equal([Bad, 50001, 4], LastRow());
    }

    [Fact]
    public async Task A_temp_table_a_procedure_creates_is_gone_when_it_returns()
    {
        SkipWithoutServer();
        var s = await Start($"EXEC dbo.{Temp};\nSELECT CASE WHEN OBJECT_ID('tempdb..#kz_made') IS NULL THEN 'gone' ELSE 'there' END;");
        s = await Go(s, DebugMode.StepInto);
        s = await Go(s, DebugMode.StepOver);
        Assert.Equal(2, s.Frames.Count);
        Assert.Equal(5, s.CurrentSpan!.Value.StartLine);
        s = await Go(s, DebugMode.Continue);
        NoErrors();
        Assert.Equal(["gone"], LastRow());
    }

    [Fact]
    public async Task A_scalar_function_is_stepped_into_and_its_value_assigned()
    {
        SkipWithoutServer();
        var s = await Start($"DECLARE @y int;\nSET @y = dbo.{Fn}(4);\nSELECT @y;");
        s = await Go(s, DebugMode.StepOver);
        s = await Go(s, DebugMode.StepInto);
        Assert.Equal(2, s.Frames.Count);
        Assert.Equal(4, s.Frame.Find("@v")!.Value);
        s = await Go(s, DebugMode.StepOver);
        Assert.Single(s.Frames);
        Assert.Equal(8, s.Frame.Find("@y")!.Value);
    }

    [Fact]
    public async Task A_breakpoint_in_a_procedure_is_hit_by_continue()
    {
        SkipWithoutServer();
        var bps = new DebugBreakpoints(ImmutableHashSet<int>.Empty,
            new Dictionary<string, IReadOnlySet<int>> { [DebugModule.KeyOf("tempdb", "dbo", Add)] = ImmutableHashSet.Create(6) });
        var s = await Start($"DECLARE @x int = 10;\nEXEC dbo.{Add} 2, @x OUTPUT;");
        s = await Go(s, DebugMode.Continue, bps);
        Assert.Equal(DebugStatus.Paused, s.Status);
        Assert.Equal(2, s.Frames.Count);
        Assert.Equal(6, s.CurrentSpan!.Value.StartLine);
        Assert.Equal(12, s.Frame.Find("@b")!.Value);
    }

    [Fact]
    public async Task AdventureWorks_bill_of_materials_is_stepped_into_with_real_parameters()
    {
        await TestServer.SkipUnlessAdventureWorksAsync();
        await Executor("AdventureWorks2022");
        var s = await Start("DECLARE @when datetime = '2010-05-26';\nEXEC dbo.uspGetBillOfMaterials @StartProductID = 749, @CheckDate = @when;");
        s = await Go(s, DebugMode.StepOver);
        s = await Go(s, DebugMode.StepInto);
        Assert.Equal(2, s.Frames.Count);
        Assert.Equal("dbo.uspGetBillOfMaterials", s.Frame.Program.Name);
        Assert.Equal(749, s.Frame.Find("@StartProductID")!.Value);
        Assert.Equal(new DateTime(2010, 5, 26), s.Frame.Find("@CheckDate")!.Value);
        Assert.Equal("adventureworks2022.dbo.uspgetbillofmaterials", s.Frame.Program.Module!.Key);
        s = await Go(s, DebugMode.Continue);
        Assert.Equal(DebugStatus.Finished, s.Status);
        NoErrors();
        // The same eight components a plain EXEC returns.
        Assert.Equal(8, _events.OfType<RowsReceived>().Sum(r => r.Rows.Count));
    }
}
