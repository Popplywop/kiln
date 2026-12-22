using ConsoleForge.Core;
using ConsoleForge.Layout;

using Kiln.Activity;
using Kiln.Data.Activity;
using Kiln.Keys;
using Kiln.Tests.Plans;
using Kiln.Tests.Views;
using Kiln.Views;

using static Kiln.Tests.Activity.ActivityTreeTests;

namespace Kiln.Tests.Activity;

/// <summary>
/// The activity monitor through the model, with sessions made up: opening, the refresh clock, the cursor staying on its session,
/// the filters, the details and the kill question. No server and no real timer: the model is handed the messages the
/// commands and the clock would deliver, and the commands it asks for are not run (their replies are sent by hand).
/// </summary>
public class ActivityModelTests
{
    private static readonly DateTimeOffset T0 = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);

    private static (KilnModel Model, ICmd? Cmd) Step(KilnModel m, IMsg msg)
    {
        var (model, cmd) = m.Update(msg);
        return ((KilnModel)model, cmd);
    }

    private static KilnModel Send(KilnModel m, IMsg msg) => Step(m, msg).Model;

    private static KeyMsg Plain(ConsoleKey key, char? c = null) => new(key, c, false, false, false);

    private static KeyMsg Letter(char c) => Plain(ConsoleKey.A, c);

    private static KeyMsg Alt(ConsoleKey key) => new(key, null, false, true, false);

    private static ActivityOverlay Overlay(KilnModel m) => Assert.IsType<ActivityOverlay>(m.Overlay);

    private static string Key(KilnModel m) => Overlay(m).Key;

    private static readonly ActivitySession[] Sessions =
    [
        S(52, login: "alice", statement: "select 1"),
        S(55, tran: 1, login: "bob", statement: "update t set a = 1"),
        S(60, blockedBy: 55, status: "suspended", login: "carol", statement: "select * from t"),
        S(5, user: false, status: "background", login: "sa"),
        S(53, login: "me", statement: "select @@spid"),
    ];

    private static KilnModel Opened(params ActivitySession[] sessions)
    {
        // Kiln's own session is 99 here, so the made-up sessions are all somebody else's unless a test says otherwise.
        var m = Send(PlanModelTests.InMain() with { Width = 160, Height = 45, Info = new SessionInfo("srv", "master", 99) }, new ActivityMsg());
        return Send(m, new ActivityLoadedMsg(Key(m), new ActivitySnapshot(sessions.Length == 0 ? Sessions : sessions), T0));
    }

    // ── Opening ──────────────────────────────────────────────────────────────

    [Fact]
    public void ItOpensOnTheBuffersServerAndAsksForTheSessions()
    {
        var (m, cmd) = Step(PlanModelTests.InMain(), new ActivityMsg());

        var overlay = Overlay(m);
        Assert.Equal("srv", overlay.Server);
        Assert.True(overlay.Loading);
        Assert.Null(overlay.Snapshot);
        Assert.NotNull(cmd);
        Assert.Contains(55, overlay.OwnSpids);
    }

    [Fact]
    public void WithoutAConnectionItSaysSo()
    {
        var m = Send(PlanModelTests.InMain() with { Opener = null }, new ActivityMsg());
        Assert.Null(m.Overlay);
        Assert.True(m.NoticeIsError);
        Assert.Contains("Not connected", m.Notice);
    }

    [Fact]
    public void AltTAndThePaletteAndTheExCommandOpenIt()
    {
        Assert.IsType<ActivityOverlay>(Send(PlanModelTests.InMain(), Alt(ConsoleKey.T)).Overlay);
        Assert.Contains(CommandPaletteState.From(KilnKeys.For(PlanModelTests.InMain().KeyContext)).Entries, e => e.Description == "activity monitor…" && e.Key == "alt+t");

        var vim = PlanModelTests.InMain();
        vim = vim with { Editor = vim.Editor.WithVim(true) };
        foreach (var command in new[] { "activity", "act" })
        {
            var m = vim;
            foreach (var c in ":" + command) m = Send(m, Letter(c));
            m = Send(m, Plain(ConsoleKey.Enter, '\r'));
            Assert.IsType<ActivityOverlay>(m.Overlay);
        }
    }

    [Fact]
    public void TheSessionsReplaceTheLoadingStateAndAreInBlockingOrder()
    {
        var m = Opened();
        var overlay = Overlay(m);

        Assert.False(overlay.Loading);
        Assert.Equal(T0, overlay.LoadedAt);
        // System session 5 is hidden; 55 heads a chain with 60 beneath it.
        Assert.Equal([55, 60, 52, 53], overlay.Rows.Select(r => r.Spid));
        Assert.Equal(55, overlay.SelectedSpid);
    }

    [Fact]
    public void AReplyForAnotherServerOrAfterClosingIsIgnored()
    {
        var m = Send(PlanModelTests.InMain(), new ActivityMsg());

        Assert.Null(Overlay(Send(m, new ActivityLoadedMsg("other server", new ActivitySnapshot(Sessions), T0))).Snapshot);

        var closed = Send(m, Plain(ConsoleKey.Escape));
        Assert.Null(closed.Overlay);
        Assert.Null(Send(closed, new ActivityLoadedMsg(Key(m), new ActivitySnapshot(Sessions), T0)).Overlay);
    }

    [Fact]
    public void AFailedReadShowsTheErrorAndKeepsTheLastSnapshot()
    {
        var m = Opened();
        m = Send(m, new ActivityFailedMsg(Key(m), "Login timeout expired"));

        var overlay = Overlay(m);
        Assert.Equal("Login timeout expired", overlay.Error);
        Assert.False(overlay.Loading);
        Assert.NotNull(overlay.Snapshot);
        Assert.Null(Overlay(Send(m, new ActivityLoadedMsg(Key(m), new ActivitySnapshot(Sessions), T0))).Error);
    }

    // ── The clock ────────────────────────────────────────────────────────────

    [Fact]
    public void WhileItIsOpenTheModelAsksForAFiveSecondClockAndStopsWhenItCloses()
    {
        var m = Opened();
        var sub = Assert.Single(m.Subscriptions(), s => s.Key == "kiln/activity");
        Assert.NotNull(sub.Sub);
        Assert.Equal(TimeSpan.FromSeconds(5), KilnModel.ActivityInterval);

        Assert.DoesNotContain(PlanModelTests.InMain().Subscriptions(), s => s.Key == "kiln/activity");
        Assert.DoesNotContain(Send(m, Plain(ConsoleKey.Escape)).Subscriptions(), s => s.Key == "kiln/activity");
    }

    [Fact]
    public void ATickReadsAgainUnlessAReadIsAlreadyOnItsWayOrAQuestionIsUp()
    {
        var m = Opened();
        var (ticked, cmd) = Step(m, new ActivityTickMsg(T0.AddSeconds(5)));
        Assert.True(Overlay(ticked).Loading);
        Assert.NotNull(cmd);

        // The read is still out: the next tick does not start a second.
        Assert.Null(Step(ticked, new ActivityTickMsg(T0.AddSeconds(10))).Cmd);

        // The rows must not move while someone is deciding.
        var asking = Send(m, Letter('k'));
        Assert.NotNull(Overlay(asking).Confirm);
        Assert.Null(Step(asking, new ActivityTickMsg(T0.AddSeconds(5))).Cmd);
    }

    [Fact]
    public void ATickWithNothingOpenDoesNothing()
    {
        var (m, cmd) = Step(PlanModelTests.InMain(), new ActivityTickMsg(T0));
        Assert.Null(m.Overlay);
        Assert.Null(cmd);
    }

    [Fact]
    public void RReadsAgainByHand()
    {
        var (m, cmd) = Step(Opened(), Letter('r'));
        Assert.True(Overlay(m).Loading);
        Assert.NotNull(cmd);
        Assert.Null(Step(m, Letter('r')).Cmd);
    }

    // ── The cursor ───────────────────────────────────────────────────────────

    [Fact]
    public void ArrowKeysMoveTheCursorAndItStaysOnItsSessionWhenTheRowsMove()
    {
        var m = Send(Opened(), Plain(ConsoleKey.DownArrow));
        Assert.Equal(60, Overlay(m).SelectedSpid);
        m = Send(m, Plain(ConsoleKey.DownArrow));
        Assert.Equal(52, Overlay(m).SelectedSpid);
        m = Send(m, Plain(ConsoleKey.End));
        Assert.Equal(53, Overlay(m).SelectedSpid);

        // A new session appears above; the cursor is still on 53.
        var more = new List<ActivitySession>(Sessions) { S(51) };
        m = Send(m, new ActivityLoadedMsg(Key(m), new ActivitySnapshot(more), T0.AddSeconds(5)));
        Assert.Equal(53, Overlay(m).SelectedSpid);
        Assert.Equal(53, Overlay(m).Selected!.Spid);
    }

    [Fact]
    public void WhenItsSessionEndsTheCursorTakesTheRowThatIsNowThere()
    {
        var m = Send(Send(Opened(), Plain(ConsoleKey.DownArrow)), Plain(ConsoleKey.DownArrow)); // on 52
        m = Send(m, new ActivityLoadedMsg(Key(m), new ActivitySnapshot([S(53), S(54)]), T0));

        // It was third of four; there are two now, so the cursor lands on the last.
        Assert.Equal(54, Overlay(m).SelectedSpid);
        // Nothing left: nothing selected.
        m = Send(m, new ActivityLoadedMsg(Key(m), new ActivitySnapshot([]), T0));
        Assert.Null(Overlay(m).SelectedSpid);
        Assert.Empty(Overlay(m).Rows);
    }

    [Fact]
    public void ALongListScrollsWithTheCursor()
    {
        var many = Enumerable.Range(100, 80).Select(i => S(i)).ToArray();
        var m = Opened(many);
        var rows = Overlay(m).ViewRows;
        Assert.True(rows < 80);

        m = Send(m, Plain(ConsoleKey.PageDown));
        Assert.True(Overlay(m).Scroll > 0 || Overlay(m).SelectedSpid > 100);
        m = Send(m, Plain(ConsoleKey.End));
        Assert.Equal(179, Overlay(m).SelectedSpid);
        Assert.Equal(80 - rows, Overlay(m).Scroll);
        Assert.Equal(100, Overlay(Send(m, Plain(ConsoleKey.Home))).SelectedSpid);
    }

    // ── Filters ──────────────────────────────────────────────────────────────

    [Fact]
    public void SAndXChangeWhatIsListedAndKeepTheCursorWhereItCan()
    {
        var m = Send(Opened(), Letter('x'));
        Assert.Contains(5, Overlay(m).Rows.Select(r => r.Spid));
        Assert.True(Overlay(m).Filter.ShowSystem);

        m = Send(m, Letter('s'));
        // Sleeping sessions go, except the one heading a chain; the running (suspended) one stays.
        Assert.True(Overlay(m).Filter.HideSleeping);
        Assert.DoesNotContain(52, Overlay(m).Rows.Select(r => r.Spid));
        Assert.Contains(55, Overlay(m).Rows.Select(r => r.Spid));
        Assert.Equal(55, Overlay(m).SelectedSpid);

        m = Send(Send(m, Letter('s')), Letter('x'));
        Assert.Equal(new ActivityFilter(), Overlay(m).Filter);
    }

    // ── Details ──────────────────────────────────────────────────────────────

    [Fact]
    public void EnterOpensTheDetailsAndAsksForTheInputBufferEscGoesBackThenCloses()
    {
        var (m, cmd) = Step(Opened(), Plain(ConsoleKey.Enter));
        Assert.Equal(55, Overlay(m).Detail!.Spid);
        Assert.NotNull(cmd);

        m = Send(m, new ActivityInputMsg(Key(m), 55, "update t set a = 1 where id = 7", null));
        Assert.Equal("update t set a = 1 where id = 7", Overlay(m).Detail!.InputBuffer);
        Assert.Null(Overlay(m).Detail!.InputState);

        m = Send(m, Plain(ConsoleKey.Escape));
        Assert.Null(Overlay(m).Detail);
        Assert.Null(Send(m, Plain(ConsoleKey.Escape)).Overlay);
    }

    [Fact]
    public void AnInputBufferForAnotherSessionOrAFailureIsHandledQuietly()
    {
        var m = Send(Opened(), Plain(ConsoleKey.Enter));
        Assert.Null(Overlay(Send(m, new ActivityInputMsg(Key(m), 99, "nope", null))).Detail!.InputBuffer);
        Assert.Contains("could not read it: boom", Overlay(Send(m, new ActivityInputMsg(Key(m), 55, null, "boom"))).Detail!.InputState);
    }

    [Fact]
    public void TheDetailsNameWhoBlocksWhoAndShowTheStatementAndTheInputBuffer()
    {
        var m = Send(Send(Opened(), Plain(ConsoleKey.DownArrow)), Plain(ConsoleKey.Enter));
        m = Send(m, new ActivityInputMsg(Key(m), 60, "select * from t where x = 1", null));
        var a = Overlay(m);
        var lines = ActivityView.DetailLines(a, a.Selected!, 100).Select(l => l.PlainText).ToList();

        Assert.Contains(lines, l => l.Contains("Session 60") && l.Contains("blocked by 55"));
        Assert.Contains(lines, l => l.Contains("Login") && l.Contains("carol"));
        Assert.Contains(lines, l => l.Contains("Waiting on") && l.Contains("LCK_M_S"));
        Assert.Contains(lines, l => l.Contains("select * from t"));
        Assert.Contains(lines, l => l.Contains("select * from t where x = 1"));
        Assert.Contains(lines, l => l.Trim() == "Input buffer");
    }

    [Fact]
    public void LongTextInTheDetailsIsWrappedAndScrolls()
    {
        var long_ = string.Join(" ", Enumerable.Repeat("select a, b, c from some_table where x = 1", 60));
        var m = Opened(S(55, statement: long_)) with { Height = 18 };
        m = Send(m, Plain(ConsoleKey.Enter));
        var a = Overlay(m);
        var lines = ActivityView.DetailLines(a, a.Selected!, 60);

        Assert.All(lines, l => Assert.True(l.PlainText.Length <= 62, l.PlainText));
        Assert.True(lines.Count > 20);
        var down = Send(m, Plain(ConsoleKey.PageDown));
        Assert.True(Overlay(down).Detail!.Scroll > 0);
        Assert.Equal(0, Overlay(Send(down, Plain(ConsoleKey.Home))).Detail!.Scroll);
    }

    // ── Kill ─────────────────────────────────────────────────────────────────

    [Fact]
    public void KAsksBeforeKillingAndNamesTheSessionLoginHostAndStatement()
    {
        var m = Send(Opened(), Letter('k'));
        var confirm = Overlay(m).Confirm;
        Assert.NotNull(confirm);
        Assert.Equal(55, confirm.Session.Spid);

        var screen = TextScreen.Draw(Frame.Settle(m).View(), m.Width, m.Height);
        Assert.Contains(screen, l => l.Contains("Kill session 55?"));
        Assert.Contains(screen, l => l.Contains("login bob on HOST"));
        Assert.Contains(screen, l => l.Contains("update t set a = 1"));
        Assert.Contains(screen, l => l.Contains("1 open transaction"));
        Assert.Contains(screen, l => l.Contains("[y] kill") && l.Contains("[n] cancel"));
    }

    [Fact]
    public void NAndEscCancelTheQuestionAndNothingIsSent()
    {
        var asking = Send(Opened(), Letter('k'));
        foreach (var no in new KeyMsg[] { Letter('n'), Plain(ConsoleKey.Escape) })
        {
            var (m, cmd) = Step(asking, no);
            Assert.Null(Overlay(m).Confirm);
            Assert.False(Overlay(m).Killing);
            Assert.Null(cmd);
        }
        // Another key leaves the question up.
        Assert.NotNull(Overlay(Send(asking, Plain(ConsoleKey.DownArrow))).Confirm);
    }

    [Fact]
    public void YSendsTheKillAndTheAnswerRefreshesTheList()
    {
        var asking = Send(Opened(), Letter('k'));
        var (killing, cmd) = Step(asking, Letter('y'));

        Assert.NotNull(cmd);
        Assert.True(Overlay(killing).Killing);
        Assert.Null(Overlay(killing).Confirm);
        // Keys wait for the answer.
        Assert.True(Overlay(Send(killing, Plain(ConsoleKey.DownArrow))).Killing);
        Assert.NotNull(Overlay(Send(killing, Plain(ConsoleKey.Escape))));

        var (done, read) = Step(killing, new ActivityKilledMsg(Key(killing), 55));
        Assert.False(Overlay(done).Killing);
        Assert.Contains("Killed session 55", Overlay(done).Message);
        Assert.False(Overlay(done).MessageIsError);
        Assert.True(Overlay(done).Loading);
        Assert.NotNull(read);
    }

    [Fact]
    public void ARefusedKillShowsTheServersWordsAndNothingElseChanges()
    {
        var killing = Send(Send(Opened(), Letter('k')), Letter('y'));
        var m = Send(killing, new ActivityKillFailedMsg(Key(killing), 55, "The user does not have permission to perform this action."));

        var a = Overlay(m);
        Assert.False(a.Killing);
        Assert.True(a.MessageIsError);
        Assert.Contains("Could not kill session 55: The user does not have permission to perform this action.", a.Message);
        Assert.Equal(55, a.SelectedSpid);
        // The message goes with the next key.
        Assert.Null(Overlay(Send(m, Plain(ConsoleKey.DownArrow))).Message);
    }

    [Fact]
    public void KRefusesKilnsOwnSessionsWithoutAsking()
    {
        var m = Send(Opened(), Letter('k'));
        Assert.NotNull(Overlay(m).Confirm);

        var own = Opened(S(99, login: "me"), S(100));
        var (refused, cmd) = Step(own, Letter('k'));
        Assert.Null(Overlay(refused).Confirm);
        Assert.True(Overlay(refused).MessageIsError);
        Assert.Contains("Kiln's own", Overlay(refused).Message);
        Assert.Null(cmd);
        // And y does nothing on a question that is not up.
        Assert.False(Overlay(Send(refused, Letter('y'))).Killing);
    }

    [Fact]
    public void KRefusesSystemSessionsAndAnEmptyList()
    {
        var system = Send(Send(Opened(S(5, user: false, status: "background"), S(60)), Letter('x')), Plain(ConsoleKey.Home));
        Assert.Equal(5, Overlay(system).SelectedSpid);
        var refused = Send(system, Letter('k'));
        Assert.Null(Overlay(refused).Confirm);
        Assert.Contains("system session", Overlay(refused).Message);

        var empty = Send(Opened(S(5, user: false, status: "background")), Letter('k'));
        Assert.Contains("No session selected", Overlay(empty).Message);
    }

    [Fact]
    public void KillingFromTheDetailsClosesThemWhenItWorks()
    {
        var m = Send(Send(Opened(), Plain(ConsoleKey.Enter)), Letter('k'));
        Assert.NotNull(Overlay(m).Confirm);
        m = Send(m, Letter('y'));
        m = Send(m, new ActivityKilledMsg(Key(m), 55));
        Assert.Null(Overlay(m).Detail);
    }

    // ── As drawn ─────────────────────────────────────────────────────────────

    private static string[] Draw(KilnModel m) => TextScreen.Draw(Frame.Settle(m).View(), m.Width, m.Height);

    [Fact]
    public void TheListShowsTheTreeTheSummaryAndTheStatementUnderTheCursor()
    {
        var screen = Draw(Opened());

        Assert.Contains(screen, l => l.Contains("Activity · srv"));
        Assert.Contains(screen, l => l.Contains("4 of 5 sessions") && l.Contains("1 head blocker") && l.Contains("1 blocked") && l.Contains("sleeping shown") && l.Contains("system hidden"));
        Assert.Contains(screen, l => l.Contains("Spid") && l.Contains("Login") && l.Contains("Status") && l.Contains("Blk") && l.Contains("Wait"));
        var head = screen.First(l => l.Contains("bob"));
        var blocked = screen.First(l => l.Contains("carol"));
        Assert.Contains("55", head);
        Assert.Contains("└ 60", blocked);
        Assert.Contains("LCK_M_S", blocked);
        // The cursor is on 55: its statement is under the list.
        Assert.Contains(screen, l => l.Contains("session 55 · bob on HOST"));
        Assert.Contains(screen, l => l.Contains("update t set a = 1") && !l.Contains("bob"));
        Assert.Contains(screen, l => l.Contains("enter details") && l.Contains("k kill") && l.Contains("r refresh"));
    }

    [Fact]
    public void ANarrowWindowDropsColumnsButKeepsTheSpidAndTheStatus()
    {
        var m = Send(PlanModelTests.InMain() with { Width = 70, Height = 30 }, new ActivityMsg());
        m = Send(m, new ActivityLoadedMsg(Key(m), new ActivitySnapshot(Sessions), T0));
        var screen = Draw(m);

        Assert.Contains(screen, l => l.Contains("Spid") && l.Contains("Status"));
        Assert.DoesNotContain(screen, l => l.Contains("Program"));
    }

    [Fact]
    public void WithoutThePermissionTheDialogSaysWhatToAskFor()
    {
        var m = Send(PlanModelTests.InMain(), new ActivityMsg());
        m = Send(m, new ActivityLoadedMsg(Key(m), new ActivitySnapshot([], Permitted: false), T0));
        var screen = Draw(m);

        Assert.Contains(screen, l => l.Contains("VIEW SERVER STATE"));
        Assert.Contains(screen, l => l.Contains("GRANT VIEW SERVER STATE TO"));
        Assert.DoesNotContain(screen, l => l.Contains("Spid"));
    }

    [Fact]
    public void ALoadingMonitorSaysSoAndAFailureIsRed()
    {
        var m = Send(PlanModelTests.InMain(), new ActivityMsg());
        Assert.Contains(Draw(m), l => l.Contains("reading…"));

        m = Send(m, new ActivityFailedMsg(Key(m), "A network-related error"));
        Assert.Contains(Draw(m), l => l.Contains("Could not read the sessions: A network-related error"));
    }

    [Fact]
    public void ANoticeAfterAKillIsDrawn()
    {
        var m = Send(Send(Opened(), Letter('k')), Letter('y'));
        m = Send(m, new ActivityKillFailedMsg(Key(m), 55, "Only user processes can be killed."));
        Assert.Contains(Draw(m), l => l.Contains("Could not kill session 55: Only user processes can be killed."));
    }

    [Fact]
    public void FormattingOfTimesAndTextIsShort()
    {
        Assert.Equal("45 ms", ActivityView.Duration(45));
        Assert.Equal("3.4 s", ActivityView.Duration(3400));
        Assert.Equal("2m05s", ActivityView.Duration(125_000));
        Assert.Equal("1h02m", ActivityView.Duration(3_720_000));
        Assert.Equal("3d4h", ActivityView.Duration((3 * 24 + 4) * 3_600_000L));
        Assert.Equal("select a from t where x = 1", ActivityView.Collapse("  select a\r\n\tfrom   t\n where x = 1  \n"));
    }
}
