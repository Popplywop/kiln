using ConsoleForge.Core;

using Kiln.Data.Execution;
using Kiln.Keys;
using Kiln.Results;
using Kiln.Tests.Plans;
using Kiln.Tests.Views;
using Kiln.Views;

namespace Kiln.Tests.Stats;

/// <summary>STATISTICS IO and TIME through the model: the toggle, the run it asks for, the Stats tab it fills, the Messages it dims.</summary>
public class StatsModelTests
{
    private static KilnModel Send(KilnModel m, IMsg msg) => (KilnModel)m.Update(msg).Model;

    private static KeyMsg Alt(ConsoleKey key) => new(key, null, false, true, false);

    private static KeyMsg Plain(ConsoleKey key) => new(key, null, false, false, false);

    private const string TableLine =
        "Table 'SalesOrderDetail'. Scan count 13, logical reads 83, physical reads 0, page server reads 0, read-ahead reads 0, page server read-ahead reads 0, lob logical reads 0, lob physical reads 0, lob page server reads 0, lob read-ahead reads 0, lob page server read-ahead reads 0.";

    private const string ExecutionLine = "\n SQL Server Execution Times:\n   CPU time = 6 ms,  elapsed time = 18 ms.";

    private const string CompileLine = "SQL Server parse and compile time: \n   CPU time = 64 ms, elapsed time = 64 ms.";

    private static InfoMessage Info(string text, int batch = 0) => new() { BatchIndex = batch, Message = text };

    private static KilnModel Ran(KilnModel? from = null, params QueryEvent[] events)
    {
        var m = PlanModelTests.Running(from ?? PlanModelTests.InMain());
        m = events.Aggregate(m, (acc, e) => Send(acc, new QueryEventMsg(1, e)));
        return Send(m, new RunFinishedMsg(1, "master"));
    }

    private static readonly QueryEvent[] OneStatement =
    [
        new BatchStarted(0, 1, 1, 1), Info(CompileLine), Info(TableLine), Info(ExecutionLine),
        new BatchCompleted(0, 1, TimeSpan.Zero, false), new QueryCompleted(TimeSpan.FromMilliseconds(30), 0),
    ];

    // ── The toggle ───────────────────────────────────────────────────────────

    [Fact]
    public void AltSTurnsStatisticsOnForEveryRunUntilItIsTurnedOff()
    {
        var m = Send(PlanModelTests.InMain(), Alt(ConsoleKey.S));
        Assert.True(m.IncludeStatistics);
        Assert.True(m.KeyContext.Statistics);
        Assert.True(Send(m, Plain(ConsoleKey.F5)).PendingRun!.Value.Statistics);

        var off = Send(m, Alt(ConsoleKey.S));
        Assert.False(off.IncludeStatistics);
        Assert.False(Send(off, Plain(ConsoleKey.F5)).PendingRun!.Value.Statistics);
    }

    [Fact]
    public void AnEstimatedPlanRunIsNeverCounted()
    {
        var m = Send(PlanModelTests.InMain(), Alt(ConsoleKey.S));
        var run = Send(m, new KeyMsg(ConsoleKey.L, null, false, false, true));
        Assert.False(run.PendingRun!.Value.Statistics);
    }

    [Fact]
    public void ARunStartedWithTheToggleOnCarriesItInItsState()
    {
        var m = Send(PlanModelTests.InMain() with { Session = null }, Alt(ConsoleKey.S));
        // A buffer with a session starts the run itself; this one waits to connect, which keeps the request.
        Assert.True(Send(m, new RunScriptMsg()).PendingRun!.Value.Statistics);
    }

    [Fact]
    public void TheSettingIsOnTheStatusBarAndInThePalette()
    {
        var m = Send(PlanModelTests.InMain(), Alt(ConsoleKey.S));
        Assert.Contains("stats on", StatusBar.Left(m));
        Assert.DoesNotContain("stats on", StatusBar.Left(PlanModelTests.InMain()));
        Assert.Contains(CommandPaletteState.From(KilnKeys.For(m.KeyContext)).Entries, e => e.Description == "include statistics IO/TIME (on)" && e.Key == "alt+s");
        Assert.Contains(CommandPaletteState.From(KilnKeys.For(PlanModelTests.InMain().KeyContext)).Entries, e => e.Description == "include statistics IO/TIME (off)");
    }

    // ── The tab ──────────────────────────────────────────────────────────────

    [Fact]
    public void StatisticsGoToTheStatsTabAndStayInMessagesDimmed()
    {
        var m = Ran(null, OneStatement);

        Assert.True(m.Results.Stats.HasData);
        Assert.Equal(["Results", "Messages", "Stats"], ResultTabs.Labels(m.Results));
        var statement = Assert.Single(m.Results.Stats.Statements);
        Assert.Equal("SalesOrderDetail", Assert.Single(statement.Tables).Name);
        Assert.Equal(new StatisticsTime(6, 18), statement.Execution);
        // The raw lines are still in Messages, in the muted kind; the blank line the server leads with is not.
        Assert.Contains(m.Results.Log, l => l.Kind == LogKind.Stats && l.Text.StartsWith("Table 'SalesOrderDetail'", StringComparison.Ordinal));
        Assert.Contains(m.Results.Log, l => l.Kind == LogKind.Stats && l.Text.Contains("CPU time = 6 ms", StringComparison.Ordinal));
        Assert.DoesNotContain(m.Results.Log, l => l.Text.Trim().Length == 0);
        Assert.True(m.KeyContext.HasStats);
    }

    [Fact]
    public void WithNoResultSetTheMessagesStayInFront()
    {
        // The statistics are there to look at, not to take the pane from what the user ran.
        Assert.Equal(ResultsTab.Messages, Ran(null, OneStatement).Results.Tab);
    }

    [Fact]
    public void TheServersOwnLinesOutsideTheScriptAreDropped()
    {
        var m = Ran(null, Info(CompileLine, batch: -1), Info(ExecutionLine, batch: -1), new QueryCompleted(TimeSpan.Zero, 0));

        Assert.False(m.Results.Stats.HasData);
        Assert.DoesNotContain(m.Results.Log, l => l.Kind == LogKind.Stats);
        Assert.Equal(["Results", "Messages"], ResultTabs.Labels(m.Results));
    }

    [Fact]
    public void APrintThatIsNotStatisticsStaysAnOrdinaryMessage()
    {
        var m = Ran(null, Info("hello"), Info("Table 'x' is not stats"), new QueryCompleted(TimeSpan.Zero, 0));
        Assert.False(m.Results.Stats.HasData);
        Assert.All(m.Results.Log.Where(l => l.Text is "hello"), l => Assert.Equal(LogKind.Info, l.Kind));
    }

    [Fact]
    public void TheNextRunStartsTheTabOverAndLeavesItWhenItIsGone()
    {
        var m = Send(Ran(null, OneStatement), Plain(ConsoleKey.F7));
        Assert.Equal(ResultsTab.Stats, m.Results.Tab);

        var started = Send(m, new RunScriptMsg());
        // The run waits for its session here; what a started run does to the pane is what ForNewRun says.
        var fresh = m.Results.ForNewRun();
        Assert.False(fresh.Stats.HasData);
        Assert.Equal(ResultsTab.Results, fresh.Tab);
        Assert.NotNull(started.PendingRun);
    }

    [Fact]
    public void F7GoesRoundIncludingTheStatsTab()
    {
        var m = Ran(null, OneStatement);
        var tabs = new List<ResultsTab> { m.Results.Tab };
        for (var i = 0; i < 3; i++)
        {
            m = Send(m, Plain(ConsoleKey.F7));
            tabs.Add(m.Results.Tab);
        }
        Assert.Equal([ResultsTab.Messages, ResultsTab.Stats, ResultsTab.Results, ResultsTab.Messages], tabs);
    }

    [Fact]
    public void WithAPlanAsWellTheStatsTabComesAfterIt()
    {
        var m = PlanModelTests.WithEstimatedPlan();
        m = Ran(m, OneStatement);
        m = m with { Results = m.Results with { Plan = PlanModelTests.WithEstimatedPlan().Results.Plan } };

        Assert.Equal(["Results", "Messages", "Plan", "Stats"], ResultTabs.Labels(m.Results));
        Assert.Equal(ResultsTab.Stats, ResultTabs.At(m.Results, 3));
        Assert.Equal(ResultsTab.Plan, ResultTabs.At(m.Results, 2));
        Assert.Null(ResultTabs.At(m.Results, 4));
    }

    [Fact]
    public void ShowStatsFromThePaletteBringsUpTheTab()
    {
        var m = Ran(null, OneStatement) with { Focus = Pane.Editor };
        m = Send(m, new ShowStatsMsg());
        Assert.Equal(ResultsTab.Stats, m.Results.Tab);
        Assert.Equal(Pane.Results, m.Focus);

        Assert.Contains("No statistics", Send(PlanModelTests.InMain(), new ShowStatsMsg()).Notice);
        Assert.Contains(CommandPaletteState.From(KilnKeys.For(m.KeyContext)).Entries, e => e.Description == "show statistics");
    }

    [Fact]
    public void ArrowKeysScrollTheStatsTabWhenResultsHaveTheKeys()
    {
        var events = new List<QueryEvent> { new BatchStarted(0, 1, 1, 1) };
        for (var i = 0; i < 60; i++) events.Add(Info(TableLine.Replace("SalesOrderDetail", "T" + i, StringComparison.Ordinal)));
        events.Add(Info(ExecutionLine));
        var m = Ran(null, [.. events]);
        m = Frame.Settle((m with { Focus = Pane.Results, Results = m.Results.WithTab(ResultsTab.Stats) }).Relayout());

        Assert.True(m.Results.Stats.Lines.Count > m.Results.Stats.Viewport);
        var down = Send(m, Plain(ConsoleKey.DownArrow));
        Assert.Equal(1, down.Results.Stats.Top);
        Assert.Equal(0, Send(down, Plain(ConsoleKey.Home)).Results.Stats.Top);
    }

    // ── As drawn ─────────────────────────────────────────────────────────────

    [Fact]
    public void TheTabShowsTheTableAndTheTimes()
    {
        var m = Ran(null, OneStatement);
        m = Frame.Settle(m with { Focus = Pane.Results, Results = m.Results.WithTab(ResultsTab.Stats), Width = 150, Height = 40 });
        var screen = TextScreen.Draw(m.View(), m.Width, m.Height);

        Assert.Contains(screen, l => l.Contains("Results │ Messages │ Stats"));
        Assert.Contains(screen, l => l.Contains("Statistics · 1 statement"));
        Assert.Contains(screen, l => l.Contains("Statement 1 · batch 1 · compile: cpu 64 ms, elapsed 64 ms · execution: cpu 6 ms, elapsed 18 ms"));
        Assert.Contains(screen, l => l.Contains("Table") && l.Contains("Scans") && l.Contains("Logical") && l.Contains("Physical") && l.Contains("Read-ahead") && l.Contains("LOB logical"));
        Assert.Contains(screen, l => l.Contains("SalesOrderDetail") && l.Contains("13") && l.Contains("83"));
    }

    [Fact]
    public void ADrawnStatsTabKeepsTheLinesInTheRowsThereAre()
    {
        var events = new List<QueryEvent> { new BatchStarted(0, 1, 1, 1) };
        for (var i = 0; i < 60; i++) events.Add(Info(TableLine.Replace("SalesOrderDetail", "Tab" + i, StringComparison.Ordinal)));
        events.Add(Info(ExecutionLine));
        var m = Ran(null, [.. events]);
        m = Frame.Settle((m with { Focus = Pane.Results, Results = m.Results.WithTab(ResultsTab.Stats), Width = 150, Height = 24 }).Relayout());
        var screen = TextScreen.Draw(m.View(), m.Width, m.Height);

        Assert.Contains(screen, l => l.Contains("Tab0 "));
        Assert.DoesNotContain(screen, l => l.Contains("Tab59 "));
        var scrolled = Send(Send(m, Plain(ConsoleKey.End)), Plain(ConsoleKey.End));
        Assert.Contains(TextScreen.Draw(scrolled.View(), scrolled.Width, scrolled.Height), l => l.Contains("Tab59 "));
    }
}
