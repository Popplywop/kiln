using ConsoleForge.Core;

using Kiln.Connection;
using Kiln.Data.Execution;
using Kiln.Data.Plans;
using Kiln.Editor;
using Kiln.Keys;
using Kiln.Results;
using Kiln.Running;

namespace Kiln.Tests.Plans;

/// <summary>Plans through the model: asked for with a key, routed to the Plan tab out of the result sets, kept per buffer.</summary>
public class PlanModelTests
{
    private static readonly DateTimeOffset T0 = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);
    private static readonly ColumnInfo PlanColumn = new(0, ShowPlanParser.ResultColumn, "xml", -1, null, null, false);
    private static readonly ColumnInfo DataColumn = new(0, "n", "int", 4, 10, 0, false);

    internal static KilnModel InMain(string text = "select 1") =>
        (KilnModel.Start(new ConnectState(), EditorState.Open(null, text)) with
        {
            Screen = Screen.Main,
            Info = new SessionInfo("srv", "master", 55),
            // A buffer with no session of its own connects on its first run: the run waits as PendingRun,
            // which is as far as a test without a server can take it.
            Opener = new SessionOpener("Server=nowhere"),
            Width = 140,
            Height = 40,
        }).Relayout();

    private static KilnModel Send(KilnModel m, IMsg msg) => (KilnModel)m.Update(msg).Model;

    private static KeyMsg Ctrl(ConsoleKey key) => new(key, null, false, false, true);

    private static KeyMsg Alt(ConsoleKey key) => new(key, null, false, true, false);

    private static KeyMsg Plain(ConsoleKey key, char? c = null) => new(key, c, false, false, false);

    // A model whose active buffer has a run in flight, as if the subscription had started.
    internal static KilnModel Running(KilnModel m, PlanMode plan = PlanMode.None) => m with
    {
        Run = new RunState { Id = 1, Handle = new RunHandle(), Script = "select 1", Started = T0, Now = T0, Plan = plan },
        NextRunId = 2,
    };

    private static KilnModel Event(KilnModel m, QueryEvent e) => Send(m, new QueryEventMsg(m.Run!.Id, e));

    private static IEnumerable<QueryEvent> PlanSet(int index, string xml) =>
    [
        new ResultSetStarted(0, index, [PlanColumn]),
        new RowsReceived(0, index, [[xml]]),
        new ResultSetCompleted(0, index, 1),
    ];

    private static KilnModel Fold(KilnModel m, IEnumerable<QueryEvent> events) => events.Aggregate(m, Event);

    /// <summary>A model that has just finished an estimated run which returned <paramref name="fixture"/>.</summary>
    internal static KilnModel WithEstimatedPlan(string fixture = "nested-loops", KilnModel? from = null)
    {
        var m = Running(from ?? InMain(), PlanMode.Estimated);
        m = Fold(m, [new BatchStarted(0, 1, 1, 1), .. PlanSet(0, PlanFixtures.Xml(fixture)), new BatchCompleted(0, 1, TimeSpan.Zero, false), new QueryCompleted(TimeSpan.FromMilliseconds(30), 0)]);
        return Send(m, new RunFinishedMsg(1, "master"));
    }

    [Fact]
    public void AnEstimatedPlanGoesToThePlanTabAndNotTheGrid()
    {
        var m = WithEstimatedPlan();

        Assert.Empty(m.Results.Sets);
        Assert.True(m.Results.Plan.HasPlan);
        Assert.Equal(ResultsTab.Plan, m.Results.Tab);
        Assert.Equal(1, m.Results.Plan.StatementCount);
        Assert.Equal(0, m.Results.TotalRows);
        Assert.True(m.KeyContext.HasPlan);
        Assert.True(m.KeyContext.OnPlan);
    }

    [Fact]
    public void AnActualPlanComesAfterTheDataAndLeavesTheGridInFront()
    {
        var m = Running(InMain(), PlanMode.Actual);
        m = Fold(m,
        [
            new BatchStarted(0, 1, 1, 1),
            new ResultSetStarted(0, 0, [DataColumn]), new RowsReceived(0, 0, [[1], [2]]), new ResultSetCompleted(0, 0, 2),
            .. PlanSet(1, PlanFixtures.Xml("actual")),
            new BatchCompleted(0, 1, TimeSpan.Zero, false), new QueryCompleted(TimeSpan.Zero, 0),
        ]);

        var set = Assert.Single(m.Results.Sets);
        Assert.Equal("n", set.Columns[0].Name);
        Assert.Equal(2, set.Rows.Count);
        Assert.True(m.Results.Plan.HasPlan);
        Assert.True(m.Results.Plan.IsActual);
        Assert.Equal(ResultsTab.Results, m.Results.Tab);
        Assert.Equal(2, m.Results.TotalRows);
    }

    [Fact]
    public void ADataSetAfterThePlanSetKeepsItsOwnIndex()
    {
        var m = Running(InMain(), PlanMode.Actual);
        m = Fold(m,
        [
            .. PlanSet(0, PlanFixtures.Xml("scan")),
            new ResultSetStarted(0, 1, [DataColumn]), new RowsReceived(0, 1, [[7]]), new ResultSetCompleted(0, 1, 1),
        ]);
        Assert.Equal(7, Assert.Single(m.Results.Sets).Rows[0][0]);
    }

    [Fact]
    public void TheRowCountOfAPlanSetIsNotAMessageButTheOneOfADataSetIs()
    {
        var m = Running(InMain(), PlanMode.Actual);
        m = Fold(m,
        [
            new ResultSetStarted(0, 0, [DataColumn]), new RowsReceived(0, 0, [[1]]), new ResultSetCompleted(0, 0, 1), new RecordsAffected(0, 1),
            .. PlanSet(1, PlanFixtures.Xml("scan")), new RecordsAffected(0, 1),
        ]);
        Assert.Single(m.Results.Log); // the data set's "(1 row affected)" only
        Assert.Equal("(1 row affected)", m.Results.Log[0].Text);
    }

    [Fact]
    public void WithNocountOnTheNextRowCountIsNotTakenForThePlansOne()
    {
        var m = Running(InMain(), PlanMode.Actual);
        m = Fold(m,
        [
            .. PlanSet(0, PlanFixtures.Xml("scan")),
            new ResultSetStarted(0, 1, [DataColumn]), new RowsReceived(0, 1, [[1]]), new ResultSetCompleted(0, 1, 1), new RecordsAffected(0, 1),
        ]);
        Assert.Equal(["(1 row affected)"], m.Results.Log.Select(l => l.Text));
    }

    [Fact]
    public void XmlThatIsNotAPlanIsReportedInMessagesAndShowsNoTab()
    {
        var m = Running(InMain(), PlanMode.Estimated);
        m = Fold(m, [.. PlanSet(0, "<nonsense/>"), new QueryCompleted(TimeSpan.Zero, 0)]);

        Assert.False(m.Results.Plan.HasPlan);
        Assert.Equal(ResultsTab.Messages, m.Results.Tab);
        Assert.Contains(m.Results.Log, l => l.Kind == LogKind.Error && l.Text.Contains("plan could not be read"));
    }

    [Fact]
    public void ANewRunDropsThePlanOfTheLastOne()
    {
        var m = WithEstimatedPlan();
        var fresh = m.Results.ForNewRun();
        Assert.False(fresh.Plan.HasPlan);
        Assert.Empty(fresh.PlanSets);
        // The tab it was on has nothing to show until the next plan.
        Assert.Equal(ResultsTab.Results, fresh.Tab);
        Assert.Equal(ResultsTab.Messages, (m.Results with { Tab = ResultsTab.Messages }).ForNewRun().Tab);
    }

    [Fact]
    public void CtrlLAsksForTheEstimatedPlanOfTheScript()
    {
        var m = Send(InMain("select 1\nselect 2"), Ctrl(ConsoleKey.L));
        var waiting = m.PendingRun!.Value;
        Assert.Equal(PlanMode.Estimated, waiting.Plan);
        Assert.Equal("select 1\nselect 2", waiting.Script);
    }

    [Fact]
    public void TheEstimatedPlanOfTheStatementUnderTheCursorIsInThePalette()
    {
        var m = InMain("select 1;\nselect 2;");
        m = Send(m, new EstimatedStatementPlanMsg());
        Assert.Equal(PlanMode.Estimated, m.PendingRun!.Value.Plan);
        Assert.Equal("select 1;", m.PendingRun.Value.Script);

        var entries = CommandPaletteState.From(KilnKeys.For(InMain().KeyContext)).Entries;
        Assert.Contains(entries, e => e.Description == "estimated plan" && e.Key == "ctrl+l");
        Assert.Contains(entries, e => e.Description == "estimated plan for statement");
        Assert.Contains(entries, e => e.Description.StartsWith("include actual plan") && e.Key == "alt+m");
    }

    [Fact]
    public void AltMTurnsTheActualPlanOnForEveryRunUntilItIsTurnedOff()
    {
        var m = Send(InMain(), Alt(ConsoleKey.M));
        Assert.True(m.IncludeActualPlan);
        Assert.True(m.KeyContext.ActualPlan);

        var run = Send(m, Plain(ConsoleKey.F5));
        Assert.Equal(PlanMode.Actual, run.PendingRun!.Value.Plan);

        // Asking for the estimate is still the estimate.
        Assert.Equal(PlanMode.Estimated, Send(m, Ctrl(ConsoleKey.L)).PendingRun!.Value.Plan);

        var off = Send(m, Alt(ConsoleKey.M));
        Assert.False(off.IncludeActualPlan);
        Assert.Equal(PlanMode.None, Send(off, Plain(ConsoleKey.F5)).PendingRun!.Value.Plan);
    }

    [Fact]
    public void TheActualPlanSettingIsOnTheStatusBarAndThePaletteEntry()
    {
        var m = Send(InMain(), Alt(ConsoleKey.M));
        Assert.Contains("actual plan on", Kiln.Views.StatusBar.Left(m));
        Assert.Contains(CommandPaletteState.From(KilnKeys.For(m.KeyContext)).Entries, e => e.Description == "include actual plan (on)");
        Assert.DoesNotContain("actual plan on", Kiln.Views.StatusBar.Left(InMain()));
    }

    [Fact]
    public void F7GoesRoundTheTabsThereAre()
    {
        var plain = InMain();
        Assert.Equal(ResultsTab.Messages, Send(plain, Plain(ConsoleKey.F7)).Results.Tab);
        Assert.Equal(ResultsTab.Results, Send(Send(plain, Plain(ConsoleKey.F7)), Plain(ConsoleKey.F7)).Results.Tab);

        var m = WithEstimatedPlan();
        Assert.Equal(ResultsTab.Results, Send(m, Plain(ConsoleKey.F7)).Results.Tab);
        var messages = Send(Send(m, Plain(ConsoleKey.F7)), Plain(ConsoleKey.F7));
        Assert.Equal(ResultsTab.Messages, messages.Results.Tab);
        Assert.Equal(ResultsTab.Plan, Send(messages, Plain(ConsoleKey.F7)).Results.Tab);
    }

    [Fact]
    public void ShowPlanFromThePaletteBringsUpTheTabAndMovesFocusThere()
    {
        var m = WithEstimatedPlan() with { Focus = Pane.Editor };
        m = Send(m, Plain(ConsoleKey.F7)); // away from the plan
        m = Send(m, new ShowPlanMsg());
        Assert.Equal(ResultsTab.Plan, m.Results.Tab);
        Assert.Equal(Pane.Results, m.Focus);

        var none = Send(InMain(), new ShowPlanMsg());
        Assert.Contains("No plan", none.Notice);
    }

    [Fact]
    public void ArrowKeysMoveTheCursorThroughThePlanWhenResultsHaveTheKeys()
    {
        var m = WithEstimatedPlan() with { Focus = Pane.Results };
        var first = m.Results.Plan.Nav.SelectedId;
        Assert.Equal("p0.0", first);
        m = Send(m, Plain(ConsoleKey.DownArrow));
        Assert.Equal("p0.0:0", m.Results.Plan.Nav.SelectedId);
        Assert.Equal("Nested Loops", m.Results.Plan.Selected!.Operator!.PhysicalOp);
        m = Send(m, Plain(ConsoleKey.DownArrow));
        Assert.Equal(1, m.Results.Plan.Selected!.Operator!.NodeId);
    }

    [Fact]
    public void MissingIndexKeyOpensTheCreateStatementInANewBuffer()
    {
        var m = WithEstimatedPlan("missing-index-implicit-convert") with { Focus = Pane.Results };
        Assert.True(m.KeyContext.MissingIndex);
        var (next, cmd) = m.Update(Plain(ConsoleKey.M, 'm'));
        var model = (KilnModel)next;

        Assert.Equal(2, model.Buffers.Count);
        Assert.Equal(Pane.Editor, model.Focus);
        var text = model.Editor.FullText;
        Assert.StartsWith("USE [AdventureWorks2022]\nGO\n", text);
        Assert.Contains("CREATE NONCLUSTERED INDEX [IX_SalesOrderHeader_Status_Inc]", text);
        Assert.Contains("INCLUDE ([PurchaseOrderNumber], [TotalDue])", text);
        // The plan stays with the buffer it came from.
        Assert.False(model.Results.Plan.HasPlan);
        Assert.True(model.AllBuffers[0].Results.Plan.HasPlan);
        Assert.NotNull(cmd);
    }

    [Fact]
    public void MThatHasNoIndexToOfferSaysSo()
    {
        var m = WithEstimatedPlan("scan") with { Focus = Pane.Results };
        Assert.False(m.KeyContext.MissingIndex);
        var next = Send(m, new MissingIndexMsg());
        Assert.Single(next.Buffers);
        Assert.Contains("No missing index", next.Notice);
    }

    [Fact]
    public void CopyingThePlanTakesTheXmlOfTheDocumentTheCursorIsIn()
    {
        var m = WithEstimatedPlan("nested-loops");
        var (next, cmd) = m.Update(new CopyPlanXmlMsg());
        Assert.NotNull(cmd);
        Assert.Contains("Copied the plan XML", ((KilnModel)next).Notice);
        Assert.Equal(PlanFixtures.Xml("nested-loops"), m.Results.Plan.SelectedXml);

        Assert.Contains("No plan", Send(InMain(), new CopyPlanXmlMsg()).Notice);
    }

    [Fact]
    public void SavingThePlanAsksForAFileNextToTheScript()
    {
        var m = WithEstimatedPlan();
        var (_, cmd) = m.Update(new SavePlanMsg());
        Assert.NotNull(cmd);
        Assert.Contains("Saved plan to /tmp/x.sqlplan", Send(m, new PlanSavedMsg("/tmp/x.sqlplan")).Notice);
        Assert.True(Send(m, new PlanSaveFailedMsg("denied")).NoticeIsError);
    }

    [Fact]
    public async Task SavedPlansGoNextToTheScriptAndNeverOverwriteAnEarlierOne()
    {
        var dir = Directory.CreateTempSubdirectory("kiln-plans-").FullName;
        try
        {
            var xml = PlanFixtures.Xml("scan");
            var first = Assert.IsType<PlanSavedMsg>(await Commands.SavePlan(dir, "report", xml, 3)());
            var second = Assert.IsType<PlanSavedMsg>(await Commands.SavePlan(dir, "report", xml, 3)());

            Assert.Equal(Path.Combine(dir, "report.sqlplan"), first.Path);
            Assert.Equal(Path.Combine(dir, "report-2.sqlplan"), second.Path);
            Assert.Equal(3, first.BufferId);
            Assert.Equal(xml, await File.ReadAllTextAsync(first.Path, TestContext.Current.CancellationToken));
            Assert.True(ShowPlanParser.TryParse(await File.ReadAllTextAsync(second.Path, TestContext.Current.CancellationToken), out _));

            var failed = Assert.IsType<PlanSaveFailedMsg>(await Commands.SavePlan(Path.Combine(dir, "missing", "deeper"), "x", xml)());
            Assert.NotEmpty(failed.Error);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void ThePlanOfAFileBufferIsSavedBesideTheFile()
    {
        var m = WithEstimatedPlan(from: InMain() with { Editor = EditorState.Open("/tmp/some/dir/report.sql", "select 1") });
        var (_, cmd) = m.Update(new SavePlanMsg());
        Assert.NotNull(cmd);
    }

    [Fact]
    public void PlanEntriesAreOnlyEnabledWhenThereIsAPlan()
    {
        bool Enabled(KilnModel m, string description) => KilnKeys.For(m.KeyContext).Bindings.Any(b => b.HelpDescription == description);
        Assert.False(Enabled(InMain(), "copy plan XML"));
        Assert.False(Enabled(InMain(), "save plan as .sqlplan"));
        Assert.False(Enabled(InMain(), "show execution plan"));
        var m = WithEstimatedPlan();
        Assert.True(Enabled(m, "copy plan XML"));
        Assert.True(Enabled(m, "save plan as .sqlplan"));
        Assert.True(Enabled(m, "show execution plan"));
    }

    [Fact]
    public void PlansBelongToTheirBuffer()
    {
        var m = WithEstimatedPlan();
        m = Send(m, new NewBufferMsg());
        Assert.False(m.Results.Plan.HasPlan);
        m = Send(m, new SwitchBufferMsg(0));
        Assert.True(m.Results.Plan.HasPlan);
        Assert.Equal(ResultsTab.Plan, m.Results.Tab);
    }

    [Fact]
    public void AnEstimatedRunOfOneBufferDoesNotReachAnother()
    {
        var m = Running(InMain(), PlanMode.Estimated);
        m = Send(m, new NewBufferMsg());
        // The run of buffer 1 reports while buffer 2 is in front.
        m = Send(m, new QueryEventMsg(1, new ResultSetStarted(0, 0, [PlanColumn])));
        m = Send(m, new QueryEventMsg(1, new RowsReceived(0, 0, [[PlanFixtures.Xml("scan")]])));
        Assert.False(m.Results.Plan.HasPlan);
        m = Send(m, new SwitchBufferMsg(0));
        Assert.True(m.Results.Plan.HasPlan);
    }

    [Fact]
    public void TheTreeRegionSetsHowFarAPageKeyGoes()
    {
        var m = WithEstimatedPlan();
        m = Send(m, new RegionChangedMsg(Kiln.Views.PlanView.TreeKey, new ConsoleForge.Layout.Region(0, 0, 60, 7)));
        Assert.Equal(7, m.Results.Plan.Nav.ViewportHeight);
    }
}
