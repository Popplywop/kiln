using System.Collections.Immutable;

using Kiln.Data.Debugging;
using Kiln.Data.Execution;
using Kiln.Tests.Execution;

namespace Kiln.Tests.Debugging;

/// <summary>The interpreter with the real executor on a real server. Skipped without <c>KILN_TEST_CONNECTION</c>.</summary>
public sealed class DebugIntegrationTests : IAsyncLifetime
{
    private readonly string _table = "kiln_debug_" + Guid.NewGuid().ToString("N");
    private readonly List<QueryEvent> _events = [];
    private SqlSession? _session;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("KILN_TEST_CONNECTION"))) return;
        await using var s = await TestServer.OpenAsync();
        await TestServer.RunAsync(s, $"CREATE TABLE tempdb.dbo.{_table} (id int IDENTITY, v int)", ct: Ct);
    }

    public async ValueTask DisposeAsync()
    {
        if (_session is not null) await _session.DisposeAsync();
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("KILN_TEST_CONNECTION"))) return;
        await using var s = await TestServer.OpenAsync();
        await TestServer.RunAsync(s, $"DROP TABLE IF EXISTS tempdb.dbo.{_table}", ct: Ct);
    }

    private async Task<DebugExecutor> Executor()
    {
        _session ??= await TestServer.OpenAsync();
        return new DebugExecutor(_session);
    }

    private async Task<DebugState> Settle(DebugAdvance advance, IReadOnlySet<int>? breakpoints = null)
    {
        var executor = await Executor();
        var bps = breakpoints ?? ImmutableHashSet<int>.Empty;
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

    private async Task<DebugState> Run(string script, params int[] breakpoints)
    {
        var compiled = DebugCompiler.Compile(script, tag: "it");
        Assert.Empty(compiled.Errors);
        var started = await Settle(DebugState.Start(compiled.Program!));
        var bps = breakpoints.ToImmutableHashSet();
        return await Settle(started.Go(DebugMode.Continue, bps), bps);
    }

    private IEnumerable<object?[]> Rows(int set) =>
        _events.OfType<RowsReceived>().Where(r => r.ResultSetIndex == set).SelectMany(r => r.Rows);

    private async Task<long> CountSeenByAnotherSession()
    {
        await using var other = await TestServer.OpenAsync();
        var events = await TestServer.RunAsync(other, $"SET LOCK_TIMEOUT 2000; SELECT count(*) FROM tempdb.dbo.{_table}", ct: Ct);
        Assert.DoesNotContain(events, e => e is QueryError);
        return Convert.ToInt64(events.OfType<RowsReceived>().Single().Rows.Single()[0]);
    }

    [Fact]
    public async Task A_loop_inserts_into_a_temp_table_that_lasts_from_statement_to_statement()
    {
        var s = await Run("""
            CREATE TABLE #loop (i int);
            DECLARE @i int = 0;
            WHILE @i < 3
            BEGIN
                INSERT #loop VALUES (@i);
                SET @i += 1;
            END
            SELECT count(*) AS n FROM #loop;
            """);
        Assert.Equal(DebugStatus.Finished, s.Status);
        Assert.Equal(3, s.Frame.Find("@i")!.Value);
        Assert.Equal(3, Rows(0).Single()[0]);
        Assert.DoesNotContain(_events, e => e is QueryError);
        // Three inserts and the SELECT; the debugger's own reads say nothing.
        Assert.Equal(4, _events.OfType<RecordsAffected>().Count());
    }

    [Fact]
    public async Task Try_catch_catches_a_divide_by_zero_and_error_message_works_in_the_catch()
    {
        var s = await Run("""
            DECLARE @m nvarchar(200), @n int, @line int;
            BEGIN TRY
                SELECT 1/0;
            END TRY
            BEGIN CATCH
                SELECT @m = ERROR_MESSAGE(), @n = ERROR_NUMBER(), @line = ERROR_LINE();
            END CATCH
            """);
        Assert.Equal(DebugStatus.Finished, s.Status);
        Assert.Equal("Divide by zero error encountered.", s.Frame.Find("@m")!.Value);
        Assert.Equal(8134, s.Frame.Find("@n")!.Value);
        Assert.Equal(3, s.Frame.Find("@line")!.Value);
        // A caught error never reaches the Messages, as in a real run.
        Assert.DoesNotContain(_events, e => e is QueryError);
    }

    [Fact]
    public async Task Select_assigns_a_variable_from_a_table()
    {
        await TestServer.SkipUnlessAdventureWorksAsync();
        var s = await Run("""
            USE AdventureWorks2022;
            DECLARE @name nvarchar(50), @price money;
            SELECT TOP (1) @name = Name, @price = ListPrice FROM Production.Product WHERE ProductID = 680;
            """);
        Assert.Equal("HL Road Frame - Black, 58", s.Frame.Find("@name")!.Value);
        Assert.Equal(1431.50m, s.Frame.Find("@price")!.Value);
    }

    [Fact]
    public async Task A_table_variable_lives_across_statements_and_in_a_loop()
    {
        var s = await Run("""
            DECLARE @i int = 0, @n int;
            WHILE @i < 2
            BEGIN
                DECLARE @t TABLE (v int);
                INSERT @t VALUES (@i);
                SET @i += 1;
            END
            SELECT @n = count(*) FROM @t;
            """);
        Assert.Null(s.Error);
        Assert.Equal(DebugStatus.Finished, s.Status);
        Assert.Equal(2, s.Frame.Find("@n")!.Value);
        Assert.True(s.Frame.Find("@t")!.IsTable);
    }

    [Fact]
    public async Task A_cursor_fetches_into_variables()
    {
        var s = await Run("""
            DECLARE @v int, @sum int = 0;
            DECLARE c CURSOR LOCAL FOR SELECT v FROM (VALUES (1), (2), (3)) AS x(v);
            OPEN c;
            FETCH NEXT FROM c INTO @v;
            WHILE @@FETCH_STATUS = 0
            BEGIN
                SET @sum += @v;
                FETCH NEXT FROM c INTO @v;
            END
            CLOSE c;
            DEALLOCATE c;
            """);
        Assert.Equal(DebugStatus.Finished, s.Status);
        Assert.Equal(6, s.Frame.Find("@sum")!.Value);
        Assert.DoesNotContain(_events, e => e is QueryError);
    }

    [Fact]
    public async Task Rowcount_and_scope_identity_are_the_previous_statements()
    {
        var s = await Run($"""
            DECLARE @rows int, @id numeric(38, 0);
            INSERT tempdb.dbo.{_table} (v) VALUES (1), (2);
            SET @rows = @@ROWCOUNT;
            SET @id = SCOPE_IDENTITY();
            """);
        Assert.Equal(2, s.Frame.Find("@rows")!.Value);
        // numeric(38, 0) is wider than System.Decimal, so it comes back as SqlDecimal.
        Assert.Equal("2", s.Frame.Find("@id")!.Value!.ToString());
    }

    [Fact]
    public async Task A_watch_is_evaluated_with_the_current_variables()
    {
        var compiled = DebugCompiler.Compile("DECLARE @a int = 20;\nCREATE TABLE #w (x int); INSERT #w VALUES (1), (2);\nSELECT 1;");
        var s = await Settle(DebugState.Start(compiled.Program!));
        s = await Settle(s.Go(DebugMode.StepOver, ImmutableHashSet<int>.Empty));
        s = await Settle(s.Go(DebugMode.StepOver, ImmutableHashSet<int>.Empty));
        s = await Settle(s.Go(DebugMode.StepOver, ImmutableHashSet<int>.Empty));
        var executor = await Executor();
        var value = await executor.WatchAsync("@a + (SELECT count(*) FROM #w)", s.WatchRequest("@a + (SELECT count(*) FROM #w)", out _)!, Ct);
        Assert.Null(value.Error);
        Assert.Equal(22, value.Value);
        var bad = await executor.WatchAsync("nope", s.WatchRequest("no_such_column", out _)!, Ct);
        Assert.Contains("no_such_column", bad.Error, StringComparison.Ordinal);
    }

    // The watch's rows with `script` stepped to its last statement.
    private async Task<WatchValue> WatchAtTheEnd(string script, int steps, string watch, long maxRows = DebugState.DefaultWatchRows)
    {
        var s = await Settle(DebugState.Start(DebugCompiler.Compile(script).Program!));
        for (var i = 0; i < steps; i++) s = await Settle(s.Go(DebugMode.StepOver, ImmutableHashSet<int>.Empty));
        var request = s.WatchRequest(watch, out var error, maxRows);
        Assert.Null(error);
        return await (await Executor()).WatchAsync(watch, request!, Ct);
    }

    private const string FillsTemp = "CREATE TABLE #w (id int, name nvarchar(10));\nINSERT #w VALUES (1, N'a'), (2, NULL), (3, N'c');\nDECLARE @min int = 2;\nSELECT 1;";

    [Theory]
    [InlineData("#w", 3)]
    [InlineData("SELECT * FROM #w", 3)]
    [InlineData("SELECT DISTINCT id, name FROM #w WHERE id >= @min ORDER BY id; -- the rest", 2)]
    [InlineData("WITH x AS (SELECT * FROM #w) SELECT id, name FROM x WHERE id < 3", 2)]
    [InlineData("SELECT id, name FROM #w UNION ALL SELECT 9, N'z'", 4)]
    [InlineData("SELECT id, name FROM #w ORDER BY id OFFSET 1 ROWS", 2)]
    public async Task A_watched_temp_table_returns_its_rows(string watch, int rows)
    {
        var value = await WatchAtTheEnd(FillsTemp, 3, watch);
        Assert.Null(value.Error);
        Assert.Equal(["id", "name"], value.Rows!.Columns.Select(c => c.Name));
        Assert.Equal(rows, value.Rows.Rows.Count);
        Assert.False(value.Rows.More);
    }

    [Theory]
    [InlineData("SELECT * FROM #w ORDER BY id")]
    [InlineData("SELECT id, name FROM #w UNION ALL SELECT 9, N'z'")]
    public async Task A_watch_with_more_rows_than_the_limit_is_cut_and_says_so(string watch)
    {
        var value = await WatchAtTheEnd(FillsTemp, 3, watch, maxRows: 2);
        Assert.Equal(2, value.Rows!.Rows.Count);
        Assert.True(value.Rows.More);
    }

    [Fact]
    public async Task Exactly_the_limit_is_not_more()
    {
        var value = await WatchAtTheEnd(FillsTemp, 3, "#w", maxRows: 3);
        Assert.Equal(3, value.Rows!.Rows.Count);
        Assert.False(value.Rows.More);
    }

    [Fact]
    public async Task A_table_variable_can_be_watched_by_name()
    {
        var value = await WatchAtTheEnd("DECLARE @t TABLE (v int);\nINSERT @t VALUES (5), (6);\nSELECT 1;", 2, "@t");
        Assert.Null(value.Error);
        Assert.Equal([5, 6], value.Rows!.Rows.Select(r => r[0]));
    }

    [Fact]
    public async Task A_watch_on_a_table_that_is_not_there_yet_shows_the_servers_error()
    {
        var value = await WatchAtTheEnd("SELECT 1;\nSELECT 2;", 1, "#later");
        Assert.Null(value.Rows);
        Assert.Contains("#later", value.Error, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("#later")]
    [InlineData("(SELECT COUNT(*) FROM #later)")]
    [InlineData("1 / 0")]
    public async Task A_failing_watch_leaves_the_scripts_work_and_its_xact_abort_alone(string watch)
    {
        var value = await WatchAtTheEnd("SET XACT_ABORT ON;\nCREATE TABLE #w (id int);\nINSERT #w VALUES (1);\nSELECT 1;", 3, watch);
        Assert.NotNull(value.Error);
        Assert.DoesNotContain("rolled back", value.Error, StringComparison.Ordinal);

        var executor = await Executor();
        var after = DebugState.Start(DebugCompiler.Compile("SELECT 1;").Program!).State;
        Assert.Equal(1, (await executor.WatchAsync("n", after.WatchRequest("(SELECT COUNT(*) FROM #w)", out _)!, Ct)).Value);
        // Read outside a watch, which turns it off for itself.
        var option = new List<object?[]>();
        await foreach (var e in executor.RunAsync(new DebugRequest(DebugRequestKind.Raw, "SELECT @@OPTIONS & 16384", 1, [], [], false, new SystemValues(), null), 0, Ct))
            if (e is DebugQueryEvent { Event: RowsReceived r }) option.AddRange(r.Rows);
        Assert.Equal(16384, Assert.Single(option)[0]);
    }

    [Fact]
    public async Task A_watch_whose_error_the_server_always_rolls_back_for_says_so()
    {
        var value = await WatchAtTheEnd(FillsTemp, 3, "CAST('x' AS int)");
        Assert.Contains("rolled back the script's changes", value.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Rolling_back_at_the_end_leaves_nothing_changed()
    {
        var s = await Run($"""
            INSERT tempdb.dbo.{_table} (v) VALUES (1);
            BEGIN TRAN;
            INSERT tempdb.dbo.{_table} (v) VALUES (2);
            COMMIT;
            """);
        Assert.Equal(DebugStatus.Finished, s.Status);
        Assert.Equal(1, s.System.TranCount);
        var executor = await Executor();
        Assert.Equal(0, await executor.EndAsync(commit: false, s.Frame.Program.CleanupSql, Ct));
        Assert.Equal(0, await CountSeenByAnotherSession());
    }

    [Fact]
    public async Task Committing_at_the_end_keeps_the_work()
    {
        await Run($"INSERT tempdb.dbo.{_table} (v) VALUES (1);");
        var executor = await Executor();
        Assert.Equal(0, await executor.EndAsync(commit: true, null, Ct));
        Assert.Equal(1, await CountSeenByAnotherSession());
    }

    [Fact]
    public async Task An_error_outside_try_pauses_and_a_conversion_error_aborts_the_batch()
    {
        var s = await Run("""
            DECLARE @a int = 1;
            SELECT 1/0;
            SET @a = 2;
            SET @a = CONVERT(int, 'x');
            SET @a = 3;
            GO
            SELECT 'next batch' AS b;
            """);
        Assert.Equal(DebugStatus.Paused, s.Status);
        Assert.Equal(2, s.CurrentSpan!.Value.StartLine);
        Assert.Equal(8134, s.Error!.Number);
        Assert.Single(_events.OfType<QueryError>());
        Assert.Equal(2, _events.OfType<QueryError>().Single().ScriptLine);

        s = await Settle(s.Go(DebugMode.Continue, ImmutableHashSet<int>.Empty));
        Assert.Equal(4, s.CurrentSpan!.Value.StartLine);
        Assert.Equal(245, s.Error!.Number);
        Assert.Equal(2, s.Frame.Find("@a")!.Value);

        s = await Settle(s.Go(DebugMode.Continue, ImmutableHashSet<int>.Empty));
        Assert.Equal(DebugStatus.Finished, s.Status);
        Assert.Equal("next batch", Rows(_events.OfType<ResultSetStarted>().Last().ResultSetIndex).Single()[0]);
    }

    [Fact]
    public async Task Xact_abort_rolls_back_the_debug_transaction_and_says_so()
    {
        var s = await Run($"""
            SET XACT_ABORT ON;
            INSERT tempdb.dbo.{_table} (v) VALUES (1);
            SELECT 1/0;
            """);
        Assert.Equal(DebugStatus.Paused, s.Status);
        Assert.Equal(0, s.System.TranCount);
        Assert.Contains(s.Notes, n => n.Contains("rolled back the debugger's transaction", StringComparison.Ordinal));
        Assert.Equal(0, await CountSeenByAnotherSession());
        var executor = await Executor();
        await executor.EndAsync(false, null, Ct);
        await TestServer.RunAsync(_session!, "SET XACT_ABORT OFF", ct: Ct);
    }

    [Fact]
    public async Task Result_sets_of_later_statements_are_numbered_after_the_earlier_ones()
    {
        await Run("SELECT 1 AS a;\nSELECT 2 AS b;\nSELECT 3 AS c;");
        Assert.Equal([0, 1, 2], _events.OfType<ResultSetStarted>().Select(s => s.ResultSetIndex));
        Assert.Equal(3, Rows(2).Single()[0]);
    }

    [Fact]
    public async Task Rethrow_from_catch_to_an_outer_catch_keeps_the_original_error()
    {
        var s = await Run("""
            DECLARE @n int;
            BEGIN TRY
                BEGIN TRY
                    SELECT CONVERT(int, 'abc') AS boom;
                END TRY
                BEGIN CATCH
                    THROW;
                END CATCH
            END TRY
            BEGIN CATCH
                SET @n = ERROR_NUMBER();
            END CATCH
            """);
        Assert.Equal(DebugStatus.Finished, s.Status);
        Assert.Equal(245, s.Frame.Find("@n")!.Value);
    }
}
