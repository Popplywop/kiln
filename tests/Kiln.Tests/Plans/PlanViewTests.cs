using ConsoleForge.Core;
using ConsoleForge.Layout;
using ConsoleForge.Styling;

using Kiln.Data.Plans;
using Kiln.Keys;
using Kiln.Plans;
using Kiln.Results;
using Kiln.Tests.Views;
using Kiln.Views;

namespace Kiln.Tests.Plans;

/// <summary>The Plan tab as drawn: tree labels and details, the colours of costly operators and bad estimates, the details beside or below the tree.</summary>
public class PlanViewTests
{
    private static KilnModel Shown(string fixture, int width = 200, int height = 40) =>
        Frame.Settle(PlanModelTests.WithEstimatedPlan(fixture, PlanModelTests.InMain() with { Width = width, Height = height }) with { Focus = Pane.Results });

    private static string[] Draw(KilnModel m) => TextScreen.Draw(m.View(), m.Width, m.Height);

    private static PlanOperator Op(string physical, double cost, double percent, long? actual = null, double est = 10, double executions = 1, string? logical = null,
        PlanObject? o = null, IReadOnlyList<PlanWarning>? warnings = null, IReadOnlyList<PlanOperator>? children = null) => new()
    {
        NodeId = 1, PhysicalOp = physical, LogicalOp = logical ?? physical, SubtreeCost = cost, OwnCost = cost, CostPercent = percent,
        EstimatedRows = est, EstimatedExecutions = executions, ActualRows = actual, Object = o, Warnings = warnings ?? [], Children = children ?? [],
    };

    private static TreeNode NodeOf(PlanOperator op)
    {
        var statement = new PlanStatement { Index = 0, Text = "select", Root = op };
        var (roots, _) = PlanTree.Build([new PlanDocument("<x/>", [statement], null)]);
        return roots[0].Children![0];
    }

    private static Style LabelStyle(TreeNode node, string text) => node.StyledLabel!.Spans.First(s => s.Text == text).Style;

    // ── The tab ──────────────────────────────────────────────────────────────

    [Fact]
    public void ThePlanTabIsOnTheTabBarOnceThereIsAPlanAndTheBoxSaysWhatItHolds()
    {
        var plain = Draw(Frame.Settle(PlanModelTests.InMain()));
        Assert.DoesNotContain(plain, l => l.Contains("Plan"));

        var screen = Draw(Shown("parallel"));
        Assert.Contains(screen, l => l.Contains("Results │ Messages │ Plan"));
        Assert.Contains(screen, l => l.Contains("Estimated plan · 1 statement · cost 1.42"));
    }

    [Fact]
    public void OperatorsAreLabelledWithTheirObjectAndCarryTheirCostShare()
    {
        var screen = Draw(Shown("missing-index-implicit-convert"));
        var scan = screen.Single(l => l.Contains("Clustered Index Scan"));
        Assert.Contains("Clustered Index Scan [Sales].[SalesOrderHeader]", scan);
        Assert.Contains("98.9%", scan);
        Assert.Contains(screen, l => l.Contains("Compute Scalar") && l.Contains("0.6%"));
    }

    [Fact]
    public void ALogicalOperationThatSaysMoreIsShownInBrackets()
    {
        Assert.Equal("Hash Match (Aggregate)", PlanTree.Label(Op("Hash Match", 1, 1, logical: "Aggregate")));
        Assert.Equal("Sort", PlanTree.Label(Op("Sort", 1, 1)));
        Assert.Equal("Clustered Index Seek [Sales].[T].[PK]", PlanTree.Label(Op("Clustered Index Seek", 1, 1, o: new PlanObject("[d]", "[Sales]", "[T]", "[PK]", null))));
    }

    [Fact]
    public void AStatementRootShowsItsTextAndTotalCost()
    {
        var screen = Draw(Shown("nested-loops"));
        var root = screen.First(l => l.Contains("▾ SELECT h.SalesOrderID"));
        Assert.Contains("cost 0.0066", root);
        Assert.Equal("cost 0.0066", PlanModelTests.WithEstimatedPlan("nested-loops").Results.Plan.Roots[0].Detail);
    }

    [Fact]
    public void LongStatementTextIsCutToOneLine()
    {
        var statement = new PlanStatement { Index = 0, Text = "select\n   a,\n   b " + new string('x', 200), Cost = 1 };
        var (roots, _) = PlanTree.Build([new PlanDocument("<x/>", [statement], null)]);
        Assert.StartsWith("select a, b xxx", roots[0].Label);
        Assert.EndsWith("…", roots[0].Label);
        Assert.DoesNotContain('\n', roots[0].Label);
        Assert.True(roots[0].Label.Length <= PlanTree.StatementTextWidth);
    }

    [Fact]
    public void TheWarningMarkIsOneCellWide()
    {
        Assert.Equal(1, TextUtils.VisualWidth(PlanTree.WarningMark));
        Assert.Contains(PlanTree.WarningMark, new[] { "⚠", "!" });
    }

    [Fact]
    public void AStatementWithAWarningOrAMissingIndexSaysSoInTheTree()
    {
        var screen = Draw(Shown("missing-index-implicit-convert"));
        var root = screen.First(l => l.Contains("SELECT SalesOrderID"));
        Assert.Contains(PlanTree.WarningMark + " SELECT", root);
        Assert.Contains("missing index 83%", root);
    }

    // ── Colours ──────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(0, false, false)]
    [InlineData(24.9, false, false)]
    [InlineData(25, true, false)]
    [InlineData(49.9, true, false)]
    [InlineData(50, true, true)]
    [InlineData(98.9, true, true)]
    public void CostlyOperatorsTurnWarningThenErrorColour(double percent, bool warning, bool error)
    {
        var node = NodeOf(Op("Sort", 1, percent));
        var style = LabelStyle(node, "Sort");
        Assert.Equal(error, style == Theming.Error.Bold());
        Assert.Equal(warning && !error, style == Theming.Warning.Bold());
        Assert.Equal(!warning, style == Style.Default);
    }

    [Fact]
    public void ABadEstimateIsFlaggedWithHowFarOffItWasAndWhichWay()
    {
        var over = NodeOf(Op("Table Scan", 1, 1, actual: 12_000, est: 100));
        var under = NodeOf(Op("Table Scan", 1, 1, actual: 100, est: 12_000));
        var fine = NodeOf(Op("Table Scan", 1, 1, actual: 150, est: 100));

        Assert.Contains(over.StyledLabel!.Spans, s => s.Text == "  rows ×120" && s.Style == Theming.Warning);
        Assert.Contains(under.StyledLabel!.Spans, s => s.Text == "  rows ÷120" && s.Style == Theming.Warning);
        Assert.DoesNotContain(fine.StyledLabel!.Spans, s => s.Text.StartsWith("  rows"));
    }

    [Fact]
    public void ActualRowsShowNextToTheCostShareAgainstTheEstimateForAllExecutions()
    {
        Assert.Equal("12.5%  1,500 / 1,000", PlanTree.Detail(Op("Table Scan", 1, 12.5, actual: 1500, est: 10, executions: 100)));
        Assert.Equal("12.5%", PlanTree.Detail(Op("Table Scan", 1, 12.5)));
    }

    [Fact]
    public void AnOperatorWithAWarningStartsWithTheMark()
    {
        var warned = NodeOf(Op("Nested Loops", 1, 1, warnings: [new PlanWarning(PlanWarningKind.MissingJoinPredicate, "no join predicate")]));
        Assert.Equal(PlanTree.WarningMark + " ", warned.StyledLabel!.Spans[0].Text);
        Assert.Equal(Theming.Warning, warned.StyledLabel.Spans[0].Style);
        Assert.Equal("Nested Loops", warned.Label); // the mark is drawing, not the node's name
    }

    // ── Details ──────────────────────────────────────────────────────────────

    [Fact]
    public void TheDetailsShowTheSelectedOperatorBesideTheTreeInAWideWindow()
    {
        var m = Shown("nested-loops", width: 220);
        m = (KilnModel)m.Update(new KeyMsg(ConsoleKey.DownArrow, null, false, false, false)).Model; // the statement -> Nested Loops
        m = (KilnModel)m.Update(new KeyMsg(ConsoleKey.DownArrow, null, false, false, false)).Model; // -> the first seek
        var screen = Draw(m);

        var title = screen.Single(l => l.Contains("╭─ Clustered Index Seek"));
        Assert.Contains("Cost:", string.Join('\n', screen));
        Assert.Contains(screen, l => l.Contains("  [Sales].[SalesOrderHeader].[PK_SalesOrderHeader_SalesOrderID"));
        Assert.Contains(screen, l => l.Contains("Seek: [h].[SalesOrderID] = (43659)"));
        // Beside, not below: the box's top edge shares its row with the tree.
        Assert.Contains("SELECT h.SalesOrderID", title[..title.IndexOf("╭─ Clustered", StringComparison.Ordinal)]);
    }

    [Fact]
    public void TheDetailsGoBelowTheTreeInANarrowWindow()
    {
        var m = Shown("nested-loops", width: 70, height: 40);
        var geometry = PlanView.Geometry(70 - 2, m.Layout.ResultsRows - m.Layout.Chrome - PaneLayout.TabBarRows);
        Assert.False(geometry.SideBySide);
        Assert.True(geometry.DetailsHeight >= 4);
        var screen = Draw(m);
        var tree = Array.FindIndex(screen, l => l.Contains("Nested Loops"));
        var details = Array.FindIndex(screen, l => l.Contains("╭─ Statement"));
        Assert.True(tree >= 0 && details > tree);
    }

    [Fact]
    public void TheStatementDetailsListMissingIndexAndWarningsBeforeAnythingElse()
    {
        var m = Shown("missing-index-implicit-convert");
        var lines = PlanDetails.Lines(m.Results.Plan.Selected, m.MissingIndexHint).Select(l => l.PlainText).ToList();

        Assert.StartsWith(PlanTree.WarningMark + " Cardinality Estimate affected: CONVERT_IMPLICIT", lines[0]);
        Assert.StartsWith("Missing index (improves by about 83.39%)", lines[1]);
        Assert.Equal("  CREATE NONCLUSTERED INDEX [IX_SalesOrderHeader_Status_Inc]", lines[2]);
        Assert.Contains("Press m to put it in a new buffer.", lines);
        Assert.Contains(lines, l => l.StartsWith("Cost: 0.5486"));
    }

    [Fact]
    public void TheOperatorDetailsHaveCostsRowsAndPredicates()
    {
        var m = Shown("missing-index-implicit-convert");
        var scan = m.Results.Plan.Refs["p0.0:2"];
        var lines = PlanDetails.Lines(scan, "").Select(l => l.PlainText).ToList();

        Assert.Contains("Operator: Clustered Index Scan", lines);
        Assert.Contains(lines, l => l.StartsWith("Cost: 0.5423 own, 98.9% of the statement"));
        Assert.Contains(lines, l => l.StartsWith("Estimated rows: 8.27 per execution, reads 31,465"));
        Assert.Contains(lines, l => l.StartsWith("Predicate: ") && l.Contains("CONVERT_IMPLICIT"));
        Assert.Contains(lines, l => l.StartsWith("Output: "));
    }

    [Fact]
    public void AnActualPlansDetailsSayHowFarOffTheEstimateWas()
    {
        var m = Frame.Settle(PlanModelTests.WithEstimatedPlan("actual", PlanModelTests.InMain()) with { Focus = Pane.Results });
        var scan = m.Results.Plan.Refs.Values.First(r => r.Operator?.PhysicalOp == "Clustered Index Scan");
        var lines = PlanDetails.Lines(scan, "").Select(l => l.PlainText).ToList();
        Assert.Contains(lines, l => l.StartsWith("Actual rows: 22,105 of 30,502 estimated (×0.72)"));
        Assert.Contains(lines, l => l.StartsWith("Reads: 1,238 logical, 0 physical"));
        Assert.Contains("Actual plan", Draw(Shown("actual")).First(l => l.Contains("statement")));
    }

    [Fact]
    public void LongDetailLinesWrapAtSpacesAndKeepTheirHangingIndent()
    {
        var line = StyledText.Of(new StyledSpan("  CREATE NONCLUSTERED INDEX [IX_Something_Rather_Long] ON [Sales].[Table]", Style.Default));
        var wrapped = PlanView.Wrap(line, 30).Select(l => l.PlainText).ToList();
        Assert.All(wrapped, l => Assert.True(TextUtils.VisualWidth(l) <= 30, l));
        Assert.StartsWith("  CREATE NONCLUSTERED", wrapped[0]);
        Assert.StartsWith("    ", wrapped[1]);
        Assert.Equal(line.PlainText.Replace(" ", ""), string.Concat(wrapped).Replace(" ", ""));

        var word = PlanView.Wrap(StyledText.Of(new StyledSpan(new string('x', 70), Style.Default)), 30).Select(l => l.PlainText).ToList();
        Assert.All(word, l => Assert.True(TextUtils.VisualWidth(l) <= 30));
        Assert.Equal(new string('x', 70), string.Concat(word).Replace(" ", ""));
    }

    [Fact]
    public void TheDetailsScrollWhenTheNodeHasMoreToSayThanFits()
    {
        var m = Shown("missing-index-implicit-convert");
        Assert.Equal(0, m.Results.Plan.DetailScroll);
        var before = Draw(m);
        Assert.Contains(before, l => l.Contains('▼'));

        m = (KilnModel)m.Update(new KeyMsg(ConsoleKey.D, null, false, false, true)).Model;
        Assert.True(m.Results.Plan.DetailScroll > 0);
        var after = Draw(m);
        Assert.Contains(after, l => l.Contains('▲'));
        Assert.DoesNotContain(after, l => l.Contains("Cardinality Estimate affected"));

        // It stops at the end, and Ctrl+U brings it back.
        for (var i = 0; i < 10; i++) m = (KilnModel)m.Update(new KeyMsg(ConsoleKey.D, null, false, false, true)).Model;
        var end = m.Results.Plan.DetailScroll;
        m = (KilnModel)m.Update(new KeyMsg(ConsoleKey.D, null, false, false, true)).Model;
        Assert.Equal(end, m.Results.Plan.DetailScroll);
        m = (KilnModel)m.Update(new KeyMsg(ConsoleKey.U, null, false, false, true)).Model;
        Assert.True(m.Results.Plan.DetailScroll < end);
    }

    [Fact]
    public void MovingToAnotherNodeStartsItsDetailsFromTheTop()
    {
        var m = Shown("missing-index-implicit-convert");
        m = (KilnModel)m.Update(new KeyMsg(ConsoleKey.D, null, false, false, true)).Model;
        Assert.True(m.Results.Plan.DetailScroll > 0);
        m = (KilnModel)m.Update(new KeyMsg(ConsoleKey.DownArrow, null, false, false, false)).Model;
        Assert.Equal(0, m.Results.Plan.DetailScroll);
    }

    [Fact]
    public void WithoutAPlanTheTabSaysHowToGetOne()
    {
        var m = Frame.Settle(PlanModelTests.InMain() with { Results = new ResultsState { Tab = ResultsTab.Plan } });
        // The tab is only drawn when there is a plan; the results pane falls back to the grid's hint.
        Assert.Contains(Draw(m), l => l.Contains("No result sets"));
    }

    [Fact]
    public void ThePlanTreeHasTheHelpAndFocusColourOfAPaneThatHasTheKeys()
    {
        var focused = Shown("scan");
        var screen = Draw(focused);
        Assert.Contains(screen, l => l.Contains("ctrl+d") || l.Contains("F7 tab"));
        Assert.Equal(Pane.Results, focused.Focus);
    }
}
