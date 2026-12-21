// The runner is the thing under test and tests pass their own tokens where cancellation matters, so the
// xUnit "use TestContext.Current.CancellationToken" advice would only add noise here.
#pragma warning disable xUnit1051

using System.Diagnostics;

using Kiln.Data.Execution;

namespace Kiln.Tests.Execution;

public class QueryRunnerTests
{
    private static string Describe(QueryEvent e) => e switch
    {
        BatchStarted b => $"batch {b.BatchIndex}.{b.Iteration}",
        ResultSetStarted r => $"rs {r.ResultSetIndex}",
        RowsReceived r => $"rows {r.Rows.Count}",
        ResultSetCompleted r => $"rs-done {r.RowCount}",
        RecordsAffected r => $"affected {r.Count}",
        InfoMessage m => $"info {m.Message}",
        QueryError m => $"error {m.Number}",
        BatchCompleted b => b.HadError ? "batch-done error" : "batch-done",
        QueryCompleted => "done",
        QueryCancelled => "cancelled",
        _ => e.GetType().Name,
    };

    [Fact]
    public async Task MultipleResultSetsInOrder()
    {
        await using var session = await TestServer.OpenAsync();
        var events = await TestServer.RunAsync(session, "select 1 as a, 'x' as b; select 2 as c union all select 3;");

        var sets = events.OfType<ResultSetStarted>().ToList();
        Assert.Equal(2, sets.Count);
        Assert.Equal([0, 1], sets.Select(s => s.ResultSetIndex));
        Assert.Equal(["a", "b"], sets[0].Columns.Select(c => c.Name));
        Assert.Equal(["int", "varchar"], sets[0].Columns.Select(c => c.TypeName));
        Assert.Equal(["c"], sets[1].Columns.Select(c => c.Name));
        Assert.Equal(new object?[] { 1, "x" }, events.OfType<RowsReceived>().First().Rows.Single());
        Assert.Equal([1L, 2L], events.OfType<ResultSetCompleted>().Select(r => r.RowCount));
        Assert.IsType<QueryCompleted>(events[^1]);
    }

    [Fact]
    public async Task ColumnMetadata()
    {
        await using var session = await TestServer.OpenAsync();
        var events = await TestServer.RunAsync(session,
            "select cast(1.5 as decimal(10,3)) d, cast('x' as nvarchar(20)) n, cast(null as int) i, cast(sysdatetime() as datetime2(3)) t, 1 + 1");
        var columns = events.OfType<ResultSetStarted>().Single().Columns;
        Assert.Equal("decimal", columns[0].TypeName);
        Assert.Equal(10, columns[0].Precision);
        Assert.Equal(3, columns[0].Scale);
        Assert.Equal("nvarchar", columns[1].TypeName);
        Assert.Equal(20, columns[1].Size);
        Assert.True(columns[2].AllowsNull);
        Assert.Equal("datetime2", columns[3].TypeName);
        Assert.Equal(3, columns[3].Scale);
        Assert.Equal("(No column name)", columns[4].DisplayName);
    }

    [Fact]
    public async Task ValuesKeepTheirRawTypes()
    {
        await using var session = await TestServer.OpenAsync();
        var events = await TestServer.RunAsync(session,
            "select cast(null as int), cast(1.50 as decimal(10,2)), cast(12345678901234567890123456789012345678 as decimal(38,0)), cast(1 as bit), 0xAB, cast('2024-03-05' as date), cast('00:00:01.5' as time(3))");
        var row = events.OfType<RowsReceived>().Single().Rows.Single();
        Assert.Null(row[0]);
        Assert.Equal(1.50m, row[1]);
        Assert.Equal("12345678901234567890123456789012345678", CellFormatter.Format(row[2], "decimal"));
        Assert.Equal(true, row[3]);
        Assert.Equal(new byte[] { 0xAB }, row[4]);
        Assert.Equal("2024-03-05", CellFormatter.Format(row[5], "date"));
        Assert.Equal("00:00:01.500", CellFormatter.Format(row[6], "time", 3));
    }

    [Fact]
    public async Task SpatialAndHierarchyidDoNotBreakTheRow()
    {
        await using var session = await TestServer.OpenAsync();
        var events = await TestServer.RunAsync(session, "select geography::Point(1, 2, 4326) g, hierarchyid::Parse('/1/') h, 7 as n");
        Assert.DoesNotContain(events, e => e is QueryError);
        var row = events.OfType<RowsReceived>().Single().Rows.Single();
        Assert.Equal(7, row[2]);
        Assert.NotNull(row[0]);
    }

    [Fact]
    public async Task PrintComesBeforeAndAfterTheResultSetItSurrounds()
    {
        await using var session = await TestServer.OpenAsync();
        var events = await TestServer.RunAsync(session, "print 'before'; select 1 as a; print 'between'; select 2 as b; print 'after';");

        Assert.Equal(
            [
                "batch 0.1", "info before", "rs 0", "rows 1", "rs-done 1", "affected 1", "info between",
                "rs 1", "rows 1", "rs-done 1", "affected 1", "info after", "batch-done", "done",
            ],
            events.Select(Describe));
        var print = events.OfType<InfoMessage>().First();
        Assert.Equal(0, print.Severity);
        Assert.Equal(0, print.Number);
        Assert.Equal(1, print.ScriptLine);
    }

    [Fact]
    public async Task LowSeverityRaiserrorIsAMessageNotAnError()
    {
        await using var session = await TestServer.OpenAsync();
        var events = await TestServer.RunAsync(session, "raiserror('careful %d', 10, 2, 7) with nowait;");
        var info = Assert.Single(events.OfType<InfoMessage>());
        Assert.Equal("careful 7", info.Message);
        // The server sends severity 10 as class 0 in an info token, so it reads 0, same as PRINT.
        Assert.Equal(0, info.Severity);
        Assert.Equal(2, info.State);
        Assert.Equal(50000, info.Number);
        Assert.DoesNotContain(events, e => e is QueryError);
    }

    [Fact]
    public async Task ErrorIsReportedAndTheNextBatchStillRuns()
    {
        await using var session = await TestServer.OpenAsync();
        var script = "select 1 as a\nraiserror('boom', 16, 3);\nselect 2 as b\nGO\nselect 3 as c";
        var events = await TestServer.RunAsync(session, script);

        var error = Assert.Single(events.OfType<QueryError>());
        Assert.Equal("boom", error.Message);
        Assert.Equal(16, error.Severity);
        Assert.Equal(3, error.State);
        Assert.Equal(50000, error.Number);
        Assert.Equal(0, error.BatchIndex);
        Assert.Equal(2, error.ScriptLine);
        // RAISERROR does not abort the batch: the select after it ran, in order, and so did batch 1.
        Assert.Equal(["a", "b", "c"], events.OfType<ResultSetStarted>().Select(r => r.Columns[0].Name));
        var completed = events.OfType<BatchCompleted>().ToList();
        Assert.True(completed[0].HadError);
        Assert.False(completed[1].HadError);
        Assert.Equal(1, events.OfType<QueryCompleted>().Single().ErrorCount);

        var order = events.Select(Describe).ToList();
        Assert.True(order.IndexOf("rs 0") < order.IndexOf("error 50000") && order.IndexOf("error 50000") < order.IndexOf("rs 1"));
    }

    [Fact]
    public async Task StatementAbortingErrorLetsLaterBatchesRun()
    {
        await using var session = await TestServer.OpenAsync();
        var events = await TestServer.RunAsync(session, "select 1/0 as x;\nGO\nselect 'ok' as y");
        var error = Assert.Single(events.OfType<QueryError>());
        Assert.Equal(8134, error.Number);
        Assert.Equal(1, error.ScriptLine);
        Assert.Contains(events.OfType<ResultSetStarted>(), r => r.Columns[0].Name == "y");
        Assert.IsType<QueryCompleted>(events[^1]);
    }

    [Fact]
    public async Task ErrorInsideProcedureNamesItAndHasNoScriptLine()
    {
        await using var session = await TestServer.OpenAsync();
        var events = await TestServer.RunAsync(session,
            "create procedure #p as raiserror('inside', 16, 1);\nGO\nexec #p");
        var error = Assert.Single(events.OfType<QueryError>());
        Assert.StartsWith("#p", error.Procedure);
        Assert.Null(error.ScriptLine);
    }

    [Fact]
    public async Task SyntaxErrorIsReported()
    {
        await using var session = await TestServer.OpenAsync();
        var events = await TestServer.RunAsync(session, "select * from from");
        var error = Assert.Single(events.OfType<QueryError>());
        Assert.Equal(156, error.Number);
        Assert.Equal(15, error.Severity);
        Assert.IsType<QueryCompleted>(events[^1]);
    }

    [Fact]
    public async Task RecordsAffectedForInsertAndUpdate()
    {
        await using var session = await TestServer.OpenAsync();
        var events = await TestServer.RunAsync(session,
            "create table #t (id int); insert #t values (1),(2),(3); update #t set id = id + 1 where id > 1; delete #t where id = 99;");
        Assert.Equal([3L, 2L, 0L], events.OfType<RecordsAffected>().Select(r => r.Count));
        Assert.DoesNotContain(events, e => e is ResultSetStarted);
    }

    [Fact]
    public async Task NoCountSuppressesRecordsAffected()
    {
        await using var session = await TestServer.OpenAsync();
        var events = await TestServer.RunAsync(session, "set nocount on; select 1 as a;");
        Assert.DoesNotContain(events, e => e is RecordsAffected);
    }

    [Fact]
    public async Task GoWithCountRunsTheBatchThatManyTimes()
    {
        await using var session = await TestServer.OpenAsync();
        var events = await TestServer.RunAsync(session, "select 1 as a\nGO 3\nselect 2 as b");
        var starts = events.OfType<BatchStarted>().ToList();
        Assert.Equal([(0, 1), (0, 2), (0, 3), (1, 1)], starts.Select(s => (s.BatchIndex, s.Iteration)));
        Assert.Equal(3, starts[0].Repeat);
        Assert.Equal(4, events.OfType<ResultSetStarted>().Count());
        Assert.Equal([0, 1, 2, 3], events.OfType<ResultSetStarted>().Select(r => r.ResultSetIndex));
    }

    [Fact]
    public async Task ScriptLinesAccountForBatchOffsetAndStartLine()
    {
        await using var session = await TestServer.OpenAsync();
        var runner = new QueryRunner(session);
        var events = new List<QueryEvent>();
        await foreach (var e in runner.RunAsync("select 1 as a\nGO\n\nraiserror('x', 11, 1)", startLine: 10)) events.Add(e);
        Assert.Equal(13, events.OfType<QueryError>().Single().ScriptLine);
        Assert.Equal([10, 12], events.OfType<BatchStarted>().Select(b => b.StartLine));
    }

    [Fact]
    public async Task CancellationStopsAWaitingQueryPromptly()
    {
        await using var session = await TestServer.OpenAsync();
        using var cts = new CancellationTokenSource();
        cts.CancelAfter(TimeSpan.FromMilliseconds(200));
        var sw = Stopwatch.StartNew();
        var events = await TestServer.RunAsync(session, "waitfor delay '00:00:30'; select 1;", ct: cts.Token);

        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(5), $"took {sw.Elapsed}");
        Assert.IsType<QueryCancelled>(events[^1]);
        Assert.DoesNotContain(events, e => e is QueryCompleted or QueryError or ResultSetStarted);
    }

    [Fact]
    public async Task SessionIsUsableAfterACancel()
    {
        await using var session = await TestServer.OpenAsync();
        using (var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(200)))
        {
            await TestServer.RunAsync(session, "waitfor delay '00:00:30'", ct: cts.Token);
        }
        var events = await TestServer.RunAsync(session, "select 42 as a");
        Assert.Equal(42, events.OfType<RowsReceived>().Single().Rows.Single()[0]);
        Assert.False(session.IsRunning);
    }

    [Fact]
    public async Task CancellingBeforeStartingStillEndsCleanly()
    {
        await using var session = await TestServer.OpenAsync();
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        var events = await TestServer.RunAsync(session, "select 1", ct: cts.Token);
        Assert.IsType<QueryCancelled>(events[^1]);
    }

    [Fact]
    public async Task StoppingEnumerationEarlyReleasesTheSession()
    {
        await using var session = await TestServer.OpenAsync();
        var runner = new QueryRunner(session, new QueryRunOptions(RowBatchSize: 10));
        await foreach (var e in runner.RunAsync("select top 100000 n = row_number() over (order by (select null)) from sys.all_objects a, sys.all_objects b"))
        {
            if (e is RowsReceived) break;
        }
        Assert.False(session.IsRunning);
        var events = await TestServer.RunAsync(session, "select 1");
        Assert.IsType<QueryCompleted>(events[^1]);
    }

    [Fact]
    public async Task TempTableSurvivesBetweenRunsOnOneSession()
    {
        await using var session = await TestServer.OpenAsync();
        await TestServer.RunAsync(session, "create table #keep (id int); insert #keep values (7);");
        var events = await TestServer.RunAsync(session, "select id from #keep");
        Assert.DoesNotContain(events, e => e is QueryError);
        Assert.Equal(7, events.OfType<RowsReceived>().Single().Rows.Single()[0]);
    }

    [Fact]
    public async Task TempTableIsNotSharedBetweenSessions()
    {
        await using var one = await TestServer.OpenAsync();
        await using var two = await TestServer.OpenAsync();
        await TestServer.RunAsync(one, "create table #mine (id int)");
        var events = await TestServer.RunAsync(two, "select * from #mine");
        Assert.Equal(208, Assert.Single(events.OfType<QueryError>()).Number);
    }

    [Fact]
    public async Task LargeResultStreamsInSeveralBatches()
    {
        await using var session = await TestServer.OpenAsync();
        var events = await TestServer.RunAsync(session,
            "with n as (select top (100000) row_number() over (order by (select null)) as i from sys.all_objects a cross join sys.all_objects b) select i from n",
            new QueryRunOptions(RowBatchSize: 5000));

        var batches = events.OfType<RowsReceived>().ToList();
        Assert.True(batches.Count >= 20, $"only {batches.Count} batches");
        Assert.All(batches, b => Assert.InRange(b.Rows.Count, 1, 5000));
        var rows = batches.SelectMany(b => b.Rows).ToList();
        Assert.Equal(100000, rows.Count);
        Assert.Equal(Enumerable.Range(1, 100000).Select(i => (long)i), rows.Select(r => (long)r[0]!));
        Assert.Equal(100000L, events.OfType<ResultSetCompleted>().Single().RowCount);
    }

    [Fact]
    public async Task SessionReportsDatabaseSpidAndFollowsUse()
    {
        await using var session = await TestServer.OpenAsync();
        Assert.True(session.Spid > 0);
        var events = await TestServer.RunAsync(session, "select @@spid");
        Assert.Equal((short)session.Spid, events.OfType<RowsReceived>().Single().Rows.Single()[0]);

        await session.ChangeDatabaseAsync("tempdb");
        Assert.Equal("tempdb", session.Database);
        await TestServer.RunAsync(session, "use master");
        Assert.Equal("master", session.Database);
    }

    [Fact]
    public async Task OverlappingRunsAreRejected()
    {
        await using var session = await TestServer.OpenAsync();
        using var cts = new CancellationTokenSource();
        var first = new QueryRunner(session).RunAsync("waitfor delay '00:00:30'", cancellationToken: cts.Token).GetAsyncEnumerator();
        var pending = first.MoveNextAsync().AsTask();
        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            await foreach (var _ in new QueryRunner(session).RunAsync("select 1")) { }
        });
        await cts.CancelAsync();
        while (await pending) pending = first.MoveNextAsync().AsTask();
        await first.DisposeAsync();
    }

    [Fact]
    public async Task EmptyScriptCompletesAtOnce()
    {
        await using var session = await TestServer.OpenAsync();
        var events = await TestServer.RunAsync(session, "  -- nothing\n");
        Assert.Equal(["done"], events.Select(Describe));
    }
}
