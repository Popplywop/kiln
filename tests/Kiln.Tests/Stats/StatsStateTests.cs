using ConsoleForge.Core;

using Kiln.Data.Execution;
using Kiln.Stats;

namespace Kiln.Tests.Stats;

/// <summary>Statistics lines folded into statements by order, and the table drawn from them.</summary>
public class StatsStateTests
{
    private static StatisticsLine Table(string name, long scans = 1, long logical = 10, long physical = 0, long lobLogical = 0) =>
        new TableIoLine(new TableIo(name) { Scans = scans, Logical = logical, Physical = physical, LobLogical = lobLogical });

    private static StatisticsLine Exec(long cpu, long elapsed) => new ExecutionTimeLine(new StatisticsTime(cpu, elapsed));

    private static StatisticsLine Compile(long cpu, long elapsed) => new CompileTimeLine(new StatisticsTime(cpu, elapsed));

    private static StatsState Fold(params (int Batch, StatisticsLine Line)[] lines) =>
        lines.Aggregate(new StatsState(), (s, l) => s.Add(l.Batch, l.Line));

    [Fact]
    public void ALineOfTablesEndsAtItsExecutionTime()
    {
        var s = Fold((0, Compile(5, 6)), (0, Table("A", logical: 3)), (0, Table("B", logical: 4)), (0, Exec(1, 2)));

        var st = Assert.Single(s.Statements);
        Assert.Equal(1, st.Number);
        Assert.Equal(new StatisticsTime(5, 6), st.Compile);
        Assert.Equal(new StatisticsTime(1, 2), st.Execution);
        Assert.Equal(["A", "B"], st.Tables.Select(t => t.Name));
        Assert.Null(s.Open);
    }

    [Fact]
    public void TheNextExecutionTimeStartsTheNextStatement()
    {
        var s = Fold((0, Compile(0, 0)), (0, Exec(0, 0)), (0, Table("A")), (0, Exec(3, 4)), (0, Table("B")), (0, Exec(5, 6)));

        // The first reads nothing and took no time (a DECLARE): counted, not shown.
        Assert.Equal([2, 3], s.Statements.Select(x => x.Number));
        Assert.Equal(3, s.Counted);
        Assert.Equal("B", s.Statements.Last().Tables.Single().Name);
    }

    [Fact]
    public void AStatementWithOnlyATimeIsShownWhenItTookTime()
    {
        var s = Fold((0, Exec(0, 63)));
        Assert.Single(s.Statements);
        Assert.True(s.HasData);
    }

    [Fact]
    public void ARunOfZeroTimeStatementsHasNoData()
    {
        var s = Fold((0, Compile(0, 0)), (0, Exec(0, 0)), (0, Exec(0, 0)));
        Assert.False(s.HasData);
        Assert.Empty(s.Lines);
    }

    [Fact]
    public void AColumnstoreSegmentLineJoinsTheRowOfItsTable()
    {
        var s = Fold((0, Table("Fact", logical: 7)), (0, new TableIoLine(new TableIo("Fact") { SegmentReads = 3, SegmentSkipped = 9 })), (0, Exec(1, 1)));

        var fact = Assert.Single(Assert.Single(s.Statements).Tables);
        Assert.Equal((7L, 3L, 9L), (fact.Logical, fact.SegmentReads, fact.SegmentSkipped));
        Assert.Contains(s.Lines, l => l.Text.Contains("Segments read"));
    }

    [Fact]
    public void ASelfJoinKeepsItsTwoLinesOfTheSameName()
    {
        var s = Fold((0, Table("T", logical: 5)), (0, Table("T", logical: 6)), (0, Exec(1, 1)));
        Assert.Equal(2, Assert.Single(s.Statements).Tables.Count);
    }

    [Fact]
    public void ABatchThatBrokeOffDoesNotSwallowTheNextBatch()
    {
        var s = Fold((0, Table("A")), (1, Table("B")), (1, Exec(1, 1)));

        Assert.Equal([1, 2], s.Statements.Select(x => x.Number));
        Assert.Equal([0, 1], s.Statements.Select(x => x.BatchIndex));
        Assert.Null(s.Statements.First().Execution);
    }

    [Fact]
    public void ARecompileInTheMiddleOfAStatementAddsToItsCompileTime()
    {
        var s = Fold((0, Compile(2, 3)), (0, Table("A")), (0, Compile(1, 1)), (0, Exec(1, 1)));
        Assert.Equal(new StatisticsTime(3, 4), Assert.Single(s.Statements).Compile);
    }

    [Fact]
    public void TotalsAddUpEveryCounterAndTheLastRowSaysSo()
    {
        var s = Fold((0, Table("A", scans: 2, logical: 3, physical: 1, lobLogical: 4)), (0, Table("B", scans: 5, logical: 7, physical: 2, lobLogical: 1)), (0, Exec(1, 2)));

        var total = Assert.Single(s.Statements).Total;
        Assert.Equal((7L, 10L, 3L, 5L), (total.Scans, total.Logical, total.Physical, total.LobLogical));
        var lines = s.Lines;
        Assert.Equal(StatsLineKind.Total, lines.Last(l => l.Kind != StatsLineKind.Blank).Kind);
        Assert.Matches(@"^Total\s+7\s+10\s+3\s+0\s+5", lines.Last(l => l.Kind == StatsLineKind.Total).Text);
    }

    [Fact]
    public void AStatementOfOneTableHasNoTotalsRowOfItsOwn()
    {
        var s = Fold((0, Table("A")), (0, Exec(1, 1)));
        Assert.DoesNotContain(s.Lines, l => l.Kind == StatsLineKind.Total);
    }

    [Fact]
    public void SeveralStatementsGetAGrandTotalWithTheTimesAddedUp()
    {
        var s = Fold((0, Compile(4, 5)), (0, Table("A", logical: 10)), (0, Exec(1, 2)), (0, Table("B", logical: 20)), (0, Exec(3, 4)));

        var lines = s.Lines;
        Assert.Contains(lines, l => l.Kind == StatsLineKind.Heading && l.Text.StartsWith("Statement 1 · batch 1 · compile: cpu 4 ms, elapsed 5 ms · execution: cpu 1 ms, elapsed 2 ms", StringComparison.Ordinal));
        var all = lines.Single(l => l.Text.StartsWith("All 2 statements", StringComparison.Ordinal));
        Assert.Equal("All 2 statements · compile: cpu 4 ms, elapsed 5 ms · execution: cpu 4 ms, elapsed 6 ms", all.Text);
        Assert.Matches(@"^Total\s+2\s+30\s", lines.Last(l => l.Kind == StatsLineKind.Total).Text);
    }

    [Fact]
    public void OneStatementHasNoGrandTotal()
    {
        var s = Fold((0, Table("A")), (0, Exec(1, 1)));
        Assert.DoesNotContain(s.Lines, l => l.Text.StartsWith("All ", StringComparison.Ordinal));
    }

    [Fact]
    public void ColumnsAlignAcrossStatementsAndNumbersAreGrouped()
    {
        var s = Fold((0, Table("Small", logical: 3)), (0, Exec(1, 1)), (0, Table("Big", logical: 1_234_567)), (0, Exec(1, 1)));

        var rows = s.Lines.Where(l => l.Kind == StatsLineKind.Row).ToList();
        Assert.Equal(2, rows.Count);
        Assert.Equal(rows[0].Text.Length, rows[1].Text.Length);
        Assert.Contains("1,234,567", rows[1].Text);
    }

    [Fact]
    public void PageServerColumnsAppearOnlyWhenSomeTableUsedThem()
    {
        Assert.DoesNotContain(Fold((0, Table("A")), (0, Exec(1, 1))).Lines, l => l.Text.Contains("Page server"));

        var hyperscale = Fold((0, new TableIoLine(new TableIo("A") { PageServer = 3 })), (0, Exec(1, 1)));
        Assert.Contains(hyperscale.Lines, l => l.Text.Contains("Page server"));
    }

    [Fact]
    public void LobPhysicalAndReadAheadColumnsAppearOnlyWhenSomeTableUsedThem()
    {
        var plain = Fold((0, Table("A", lobLogical: 4)), (0, Exec(1, 1)));
        Assert.Contains(plain.Lines, l => l.Text.Contains("LOB logical"));
        Assert.DoesNotContain(plain.Lines, l => l.Text.Contains("LOB physical") || l.Text.Contains("LOB read-ahead"));

        var lob = Fold((0, new TableIoLine(new TableIo("A") { LobPhysical = 2 })), (0, Exec(1, 1)));
        Assert.Contains(lob.Lines, l => l.Text.Contains("LOB physical") && l.Text.Contains("LOB read-ahead"));
    }

    [Fact]
    public void ALongTableNameIsCutWithAnEllipsis()
    {
        var s = Fold((0, Table(new string('x', 80))), (0, Exec(1, 1)));
        var row = s.Lines.Single(l => l.Kind == StatsLineKind.Row).Text;
        Assert.StartsWith(new string('x', StatsState.NameWidth - 1) + "…", row, StringComparison.Ordinal);
    }

    [Fact]
    public void ScrollingStaysInsideTheText()
    {
        var s = Fold((0, Table("A")), (0, Table("B")), (0, Table("C")), (0, Exec(1, 1))).WithViewport(3);
        var count = s.Lines.Count;
        Assert.True(count > 3);

        Assert.Equal(0, s.Scrolled(-5).Top);
        Assert.Equal(count - 3, s.Scrolled(100).Top);
        Assert.Equal(1, s.HandleKey(new KeyMsg(ConsoleKey.DownArrow, null)).Top);
        Assert.Equal(count - 3, s.HandleKey(new KeyMsg(ConsoleKey.End, null)).Top);
        Assert.Same(s, s.HandleKey(new KeyMsg(ConsoleKey.UpArrow, null)));
        Assert.Equal(2, s.HandleKey(new KeyMsg(ConsoleKey.PageDown, null)).Top);
    }
}
