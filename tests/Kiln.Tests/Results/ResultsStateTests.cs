using Kiln.Data.Execution;
using Kiln.Results;

namespace Kiln.Tests.Results;

[Collection(TimingCollection.Name)]
public class ResultsStateTests
{
    private static readonly ColumnInfo[] OneColumn = [new(0, "n", "int", 4, 10, 0, false)];

    private static IReadOnlyList<object?[]> Rows(int start, int count) =>
        [.. Enumerable.Range(start, count).Select(i => new object?[] { i })];

    private static ResultsState Fold(ResultsState state, params QueryEvent[] events) =>
        events.Aggregate(state, (s, e) => s.Apply(e));

    private static ResultsState Sized() => new ResultsState().WithGridViewport(10, 80);

    [Fact]
    public void Rows_stream_into_the_set_they_belong_to()
    {
        var s = Fold(Sized(),
            new ResultSetStarted(0, 0, OneColumn),
            new RowsReceived(0, 0, Rows(0, 1000)),
            new RowsReceived(0, 0, Rows(1000, 500)),
            new ResultSetCompleted(0, 0, 1500));

        var set = Assert.Single(s.Sets);
        Assert.Equal(1500, set.Rows.Count);
        Assert.Equal(1500, set.Grid.RowCount);
        Assert.True(set.Completed);
        Assert.Equal(1499, set.Rows[1499][0]);
    }

    [Fact]
    public void Hundred_thousand_rows_in_batches_stay_cheap()
    {
        var s = Fold(Sized(), new ResultSetStarted(0, 0, OneColumn));
        var clock = System.Diagnostics.Stopwatch.StartNew();
        for (var b = 0; b < 100; b++) s = s.Apply(new RowsReceived(0, 0, Rows(b * 1000, 1000)));
        clock.Stop();

        Assert.Equal(100_000, s.TotalRows);
        Assert.True(clock.ElapsedMilliseconds < 1000, $"took {clock.ElapsedMilliseconds} ms");
    }

    [Fact]
    public void Column_widths_come_from_the_first_rows_only()
    {
        var wide = new object?[] { new string('x', 100) };
        var s = Fold(Sized(), new ResultSetStarted(0, 0, [new(0, "c", "nvarchar", 100, null, null, true)]),
            new RowsReceived(0, 0, [new object?[] { "ab" }]));
        Assert.Equal(ResultSetState.MinColumnText, s.Sets[0].ColumnWidths[0]);

        s = s.Apply(new RowsReceived(0, 0, [wide]));
        Assert.Equal(ResultSetState.MaxColumnText, s.Sets[0].ColumnWidths[0]);
    }

    [Fact]
    public void Several_sets_are_kept_and_switching_is_clamped()
    {
        var s = Fold(Sized(),
            new ResultSetStarted(0, 0, OneColumn), new RowsReceived(0, 0, Rows(0, 2)),
            new ResultSetStarted(0, 1, OneColumn), new RowsReceived(0, 1, Rows(0, 5)));

        Assert.Equal(2, s.Sets.Count);
        Assert.Equal(0, s.Current);
        Assert.Equal(2, s.CurrentSet!.Rows.Count);
        s = s.MoveSet(1);
        Assert.Equal(5, s.CurrentSet!.Rows.Count);
        Assert.Equal(1, s.MoveSet(1).Current);
        Assert.Equal(0, s.MoveSet(-5).Current);
    }

    [Fact]
    public void Messages_get_ssms_style_lines()
    {
        var s = Fold(Sized(),
            new InfoMessage { BatchIndex = 0, Message = "hello" },
            new RecordsAffected(0, 1),
            new RecordsAffected(0, 1234),
            new QueryError { BatchIndex = 0, Number = 208, Severity = 16, State = 1, LineNumber = 1, ScriptLine = 7, Message = "Invalid object name 'x'." });

        Assert.Equal(
            ["hello", "(1 row affected)", "(1,234 rows affected)", "Msg 208, Level 16, State 1, Line 7", "Invalid object name 'x'."],
            s.Log.Select(l => l.Text));
        Assert.Equal(LogKind.Error, s.Log[^1].Kind);
        Assert.Equal(1, s.ErrorCount);
    }

    [Fact]
    public void Completion_adds_the_completion_time_and_error_note()
    {
        var start = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero);
        var s = Sized().Apply(new QueryError { BatchIndex = 0, Message = "x", Severity = 16 })
            .Apply(new QueryCompleted(TimeSpan.FromSeconds(2), 1), start);

        Assert.Contains(s.Log, l => l.Text == "Query completed with errors.");
        Assert.Contains(s.Log, l => l.Text.StartsWith("Completion time: 2026-", StringComparison.Ordinal));
    }

    [Fact]
    public void A_run_with_only_messages_ends_on_the_messages_tab()
    {
        var s = Sized().WithTab(ResultsTab.Results)
            .Apply(new InfoMessage { BatchIndex = 0, Message = "hi" })
            .Apply(new QueryCompleted(TimeSpan.Zero, 0));
        Assert.Equal(ResultsTab.Messages, s.Tab);
    }

    [Fact]
    public void A_run_with_a_grid_ends_on_the_results_tab_even_if_messages_were_showing()
    {
        var s = Sized().WithTab(ResultsTab.Messages).ForNewRun();
        s = Fold(s, new ResultSetStarted(0, 0, OneColumn), new InfoMessage { BatchIndex = 0, Message = "hi" }, new QueryCompleted(TimeSpan.Zero, 0));
        Assert.Equal(ResultsTab.Results, s.Tab);
    }

    [Fact]
    public void Cancelling_is_noted_as_an_error_line()
    {
        var s = Sized().Apply(new QueryCancelled(TimeSpan.FromSeconds(1)));
        Assert.Contains(s.Log, l => l is { Kind: LogKind.Error, Text: "Query cancelled." });
        Assert.Equal(ResultsTab.Messages, s.Tab);
    }

    [Fact]
    public void A_new_run_clears_sets_and_log_but_keeps_the_layout()
    {
        var s = Fold(Sized(), new ResultSetStarted(0, 0, OneColumn), new InfoMessage { BatchIndex = 0, Message = "hi" }).ForNewRun();
        Assert.Empty(s.Sets);
        Assert.Empty(s.Log);
        Assert.Equal(10, s.Viewport);
        Assert.Equal(80, s.ViewportWidth);
    }

    [Fact]
    public void The_log_follows_its_tail_until_the_user_scrolls_up()
    {
        var s = Sized();
        for (var i = 0; i < 30; i++) s = s.Apply(new InfoMessage { BatchIndex = 0, Message = $"m{i}" });
        Assert.Equal(29, s.LogScroll.SelectedIndex);

        s = s with { LogScroll = s.LogScroll.MoveTo(3) };
        s = s.Apply(new InfoMessage { BatchIndex = 0, Message = "more" });
        Assert.Equal(3, s.LogScroll.SelectedIndex);
    }
}
