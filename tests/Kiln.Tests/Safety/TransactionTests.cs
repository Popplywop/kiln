using ConsoleForge.Core;

using Kiln.Connection;
using Kiln.Data.Execution;
using Kiln.Editor;
using Kiln.Running;
using Kiln.Tests.Views;
using Kiln.Views;

using static Kiln.Tests.Buffers.BufferTests;
using static Kiln.Tests.Connections.BufferConnectionTests;
using static Kiln.Tests.Connections.ChangeConnectionTests;

namespace Kiln.Tests.Safety;

/// <summary>Open transactions: how Kiln learns of them, shows them, and asks before leaving one behind.</summary>
public class TransactionTests
{
    private static KilnModel Open(int trans = 1, string text = "begin tran")
    {
        var m = WithSession(out _);
        return m with { Editor = EditorState.Open(null, text), OpenTransactions = trans };
    }

    private static KilnModel Finish(KilnModel m, int? tranCount, bool cancelled = false)
    {
        m = WithRun(m);
        m = Send(m, new QueryEventMsg(m.Run!.Id, cancelled ? new QueryCancelled(TimeSpan.FromSeconds(1)) : new QueryCompleted(TimeSpan.FromMilliseconds(5), 0)));
        return Send(m, new RunFinishedMsg(m.Run!.Id, "Sales", tranCount));
    }

    private static string[] Draw(KilnModel m) => TextScreen.Draw(m.View(), m.Width, m.Height);

    private static KilnModel Ex(KilnModel m, string command) =>
        Send(Type(Send(m with { Editor = m.Editor.WithVim(true) }, Key(ConsoleKey.Oem1, ':')), command[1..]), Key(ConsoleKey.Enter, '\r'));

    // ── Learning of them ─────────────────────────────────────────────────────

    [Fact]
    public void A_finished_run_brings_the_count_the_session_reported()
    {
        var m = Finish(Open(0), 2);
        Assert.Equal(2, m.OpenTransactions);
        Assert.Equal(0, Finish(m, 0).OpenTransactions);
    }

    [Fact]
    public void A_count_that_could_not_be_read_leaves_the_last_one_standing()
    {
        Assert.Equal(1, Finish(Open(1), null).OpenTransactions);
    }

    [Fact]
    public void A_cancelled_run_reports_it_too()
    {
        var m = Finish(Open(0), 1, cancelled: true);
        Assert.Equal(1, m.OpenTransactions);
        Assert.True(m.Last!.Cancelled);
    }

    [Fact]
    public void A_buffer_behind_gets_its_own_count_and_the_front_one_keeps_its_own()
    {
        var m = WithRun(Open(0));
        var runId = m.Run!.Id;
        var behind = NewBuffer(m);
        Assert.Equal(0, behind.OpenTransactions);

        behind = Send(behind, new RunFinishedMsg(runId, "Sales", 3));
        Assert.Equal(0, behind.OpenTransactions);
        Assert.Equal(3, behind.AllBuffers[0].OpenTransactions);
        Assert.Equal(3, Send(behind, new SwitchBufferMsg(0)).OpenTransactions);
    }

    [Fact]
    public void A_new_connection_starts_clean_and_the_old_transaction_goes_with_the_old_session()
    {
        var (connecting, _) = Step(Open(0), new ConnectBufferMsg(Other()));
        // The run that was in flight when the switch began ends with a transaction open, as the old session had.
        connecting = connecting with { OpenTransactions = 2 };
        var switched = Send(connecting, new BufferSwitchedMsg(connecting.ActiveId, connecting.Switching!.Token, Unopened(), new SessionInfo("127.0.0.1", "master", 61), new SessionOpener(Loopback, "other"), new Kiln.Data.Catalog.CatalogClient(Loopback)));
        Assert.Equal(0, switched.OpenTransactions);
    }

    // ── Showing them ─────────────────────────────────────────────────────────

    [Fact]
    public void The_status_bar_shows_tran_n_in_the_warning_colour_while_it_is_above_zero()
    {
        var m = Open(2) with { Width = 120, Height = 30 };
        Assert.Contains("TRAN 2", StatusBar.Left(m));
        var screen = TextScreen.Paint(m.View(), m.Width, m.Height, ConsoleForge.Styling.Theme.Adaptive);
        var col = Draw(m)[m.Height - 2].IndexOf("TRAN 2", StringComparison.Ordinal);
        Assert.True(col >= 0);
        Assert.Equal(Theming.Warning.Fg, screen.StyleAt(col, m.Height - 2).Fg);

        Assert.DoesNotContain("TRAN", StatusBar.Left(Open(0)));
    }

    [Fact]
    public void A_buffer_tab_and_the_buffer_list_carry_it_even_from_behind()
    {
        var two = NewBuffer(Open(1));
        Assert.Equal([1, 0], two.Tabs.Select(t => t.Transactions));
        Assert.Contains(" 1 [No Name] TRAN 1 ", BufferStrip.Plain(two.Tabs, 80));
        Assert.DoesNotContain("2 [No Name] TRAN", BufferStrip.Plain(two.Tabs, 80));
        var list = string.Join('\n', Draw(Send(two, new BuffersMsg())));
        Assert.Contains("TRAN 1", list);
    }

    // ── Asking before leaving one ────────────────────────────────────────────

    [Fact]
    public async Task Quitting_with_nothing_open_just_quits()
    {
        var (m, cmd) = Step(Open(0), Key(ConsoleKey.Q, 'q', ctrl: true));
        Assert.Null(m.Overlay);
        Assert.IsType<QuitMsg>(await cmd!());
    }

    [Fact]
    public void Ctrl_Q_with_a_transaction_open_asks_first()
    {
        var (m, cmd) = Step(Open(2), Key(ConsoleKey.Q, 'q', ctrl: true));
        var asked = Assert.IsType<ConfirmTransactionOverlay>(m.Overlay);
        Assert.IsType<QuitAction>(asked.Then);
        Assert.Equal([m.ActiveId], asked.BufferIds);
        Assert.Null(cmd);
        var text = string.Join('\n', Draw(m with { Width = 100, Height = 30 }));
        Assert.Contains("Open transaction", text);
        Assert.Contains("has an open transaction (TRAN 2)", text);
        Assert.Contains("[c] commit and quit", text);
        Assert.Contains("[r] roll back and quit", text);
        Assert.Contains("[a] quit anyway", text);
    }

    [Fact]
    public async Task Anyway_goes_on_and_escape_does_not()
    {
        var asked = Send(Open(), new QuitRequestedMsg());
        Assert.Null(Send(asked, Key(ConsoleKey.Escape)).Overlay);
        Assert.Equal(1, Send(asked, Key(ConsoleKey.Escape)).OpenTransactions);

        var (anyway, cmd) = Step(asked, Key(ConsoleKey.A, 'a'));
        Assert.Null(anyway.Overlay);
        Assert.IsType<QuitMsg>(await cmd!());
    }

    [Fact]
    public void Other_keys_and_chords_are_not_answers()
    {
        var asked = Send(Open(), new QuitRequestedMsg());
        foreach (var key in new[] { Key(ConsoleKey.Enter, '\r'), Key(ConsoleKey.X, 'x'), Key(ConsoleKey.C, 'c', ctrl: true), Key(ConsoleKey.R, 'r', alt: true) })
        {
            var (after, cmd) = Step(asked, key);
            Assert.IsType<ConfirmTransactionOverlay>(after.Overlay);
            Assert.Null(cmd);
        }
    }

    [Fact]
    public async Task Commit_runs_it_on_the_session_and_quits_only_when_it_worked()
    {
        var asked = Send(Open(2), new QuitRequestedMsg());
        var (ending, cmd) = Step(asked, Key(ConsoleKey.C, 'c'));
        Assert.Null(ending.Overlay);
        Assert.Equal("Committing…", ending.Notice);

        // The session was never opened, so the server cannot be asked: the reply says so, and nothing is left behind.
        var failed = Assert.IsType<TransactionsEndedMsg>(await cmd!());
        Assert.True(failed.Commit);
        Assert.IsType<QuitAction>(failed.Then);
        Assert.NotNull(Assert.Single(failed.Ends).Error);
        var (after, quit) = Step(ending, failed);
        Assert.Null(quit);
        Assert.True(after.NoticeIsError);
        Assert.StartsWith("Could not commit: ", after.Notice);
        Assert.Equal(2, after.OpenTransactions);

        var ok = new TransactionsEndedMsg(true, [new TransactionEnd(ending.ActiveId, 0, null)], new QuitAction());
        var (done, quits) = Step(ending, ok);
        Assert.Equal(0, done.OpenTransactions);
        Assert.IsType<QuitMsg>(await quits!());
    }

    [Fact]
    public async Task Roll_back_clears_the_indicator_and_goes_on()
    {
        var asked = Send(Open(1), new QuitRequestedMsg());
        var (ending, cmd) = Step(asked, Key(ConsoleKey.R, 'r'));
        Assert.Equal("Rolling back…", ending.Notice);
        Assert.False(Assert.IsType<TransactionsEndedMsg>(await cmd!()).Commit);

        var (done, quits) = Step(ending, new TransactionsEndedMsg(false, [new TransactionEnd(ending.ActiveId, 0, null)], new QuitAction()));
        Assert.Equal(0, done.OpenTransactions);
        Assert.IsType<QuitMsg>(await quits!());
    }

    [Fact]
    public void A_rollback_that_leaves_one_open_keeps_the_indicator()
    {
        var m = Send(Open(3), new TransactionsEndedMsg(true, [new TransactionEnd(Open().ActiveId, 1, null)], null));
        Assert.Equal(1, m.OpenTransactions);
        Assert.Equal("Committed.", m.Notice);
    }

    [Fact]
    public void Several_buffers_are_one_question_and_each_is_updated_where_it_is()
    {
        var a = Open(2);
        var b = NewBuffer(a) with { OpenTransactions = 1 };
        var asked = Assert.IsType<ConfirmTransactionOverlay>(Send(b, new QuitRequestedMsg()).Overlay);
        Assert.Equal(2, asked.BufferIds.Count);
        var text = string.Join('\n', Draw(Send(b, new QuitRequestedMsg()) with { Width = 100, Height = 30 }));
        Assert.Contains("2 buffers have an open transaction", text);
        Assert.Contains("TRAN 2", text);

        var ends = asked.BufferIds.Select(id => new TransactionEnd(id, 0, null)).ToList();
        var done = Send(b, new TransactionsEndedMsg(false, ends, null));
        Assert.Equal(0, done.OpenTransactions);
        Assert.Equal(0, done.AllBuffers[0].OpenTransactions);
    }

    [Fact]
    public void Only_the_buffers_with_a_transaction_are_asked_about()
    {
        var b = NewBuffer(Open(2));
        var asked = Assert.IsType<ConfirmTransactionOverlay>(Send(b, new QuitRequestedMsg()).Overlay);
        Assert.Equal([b.AllBuffers[0].Id], asked.BufferIds);
        var text = string.Join('\n', Draw(Send(b, new QuitRequestedMsg()) with { Width = 100, Height = 30 }));
        Assert.Contains("has an open transaction (TRAN 2)", text);
    }

    [Fact]
    public void A_failure_names_the_buffer_when_several_were_asked()
    {
        var b = NewBuffer(Open(2));
        var ids = b.AllBuffers.Select(x => x.Id).ToList();
        var m = Send(b, new TransactionsEndedMsg(true, [new TransactionEnd(ids[0], 0, null), new TransactionEnd(ids[1], null, "doomed")], null));
        Assert.Equal("Could not commit: buffer 2: doomed", m.Notice);
    }

    // ── Closing a buffer ─────────────────────────────────────────────────────

    [Fact]
    public void Closing_a_buffer_with_a_transaction_open_asks_and_one_without_does_not()
    {
        var two = NewBuffer(Open(1));
        var withTran = Send(two, new SwitchBufferMsg(0));
        var asked = Assert.IsType<ConfirmTransactionOverlay>(Send(withTran, new CloseBufferMsg()).Overlay);
        Assert.Equal(withTran.ActiveId, Assert.IsType<CloseBufferAction>(asked.Then).BufferId);
        Assert.Contains("[c] commit and close", string.Join('\n', Draw(Send(withTran, new CloseBufferMsg()) with { Width = 100, Height = 30 })));

        var clean = Send(two, new CloseBufferMsg());
        Assert.Null(clean.Overlay);
        Assert.Single(clean.Buffers);
    }

    [Fact]
    public void Anyway_closes_the_buffer_and_commit_closes_it_once_it_is_committed()
    {
        var withTran = Send(NewBuffer(Open(1)), new SwitchBufferMsg(0));
        var asked = Send(withTran, new CloseBufferMsg());

        var anyway = Send(asked, Key(ConsoleKey.A, 'a'));
        Assert.Single(anyway.Buffers);
        Assert.Equal(0, anyway.OpenTransactions);

        var (committing, _) = Step(asked, Key(ConsoleKey.C, 'c'));
        Assert.Equal(2, committing.Buffers.Count);
        var closed = Send(committing, new TransactionsEndedMsg(true, [new TransactionEnd(committing.ActiveId, 0, null)], new CloseBufferAction(committing.ActiveId)));
        Assert.Single(closed.Buffers);
    }

    [Fact]
    public void An_unsaved_buffer_is_asked_about_first_and_the_transaction_after()
    {
        var withTran = Type(Send(NewBuffer(Open(1)), new SwitchBufferMsg(0)), "x");
        var unsaved = Assert.IsType<ConfirmUnsavedOverlay>(Send(withTran, new CloseBufferMsg()).Overlay);
        var afterDiscard = Send(Send(withTran, new CloseBufferMsg()), Key(ConsoleKey.D, 'd'));
        var asked = Assert.IsType<ConfirmTransactionOverlay>(afterDiscard.Overlay);
        Assert.Equal(unsaved.Then, asked.Then);
    }

    [Fact]
    public void Closing_the_only_buffer_keeps_its_session_and_so_its_transaction()
    {
        var m = Send(Open(2), new CloseBufferMsg());
        Assert.Null(m.Overlay);
        Assert.Equal(2, m.OpenTransactions);
        Assert.Contains("TRAN 2", StatusBar.Left(m));
    }

    [Fact]
    public void Q_asks_with_the_buffer_in_front_and_q_bang_asks_nothing()
    {
        var asked = Ex(Open(1), ":q");
        Assert.IsType<ConfirmTransactionOverlay>(asked.Overlay);

        var (forced, cmd) = Step(Type(Send(Open(1) with { Editor = Open().Editor.WithVim(true) }, Key(ConsoleKey.Oem1, ':')), "q!"), Key(ConsoleKey.Enter, '\r'));
        Assert.Null(forced.Overlay);
        Assert.NotNull(cmd);
    }

    [Fact]
    public void Qa_and_wq_ask_too()
    {
        Assert.IsType<ConfirmTransactionOverlay>(Ex(Open(1), ":qa").Overlay);
        var clean = Open(1) with { Editor = EditorState.Open("/work/a.sql", "x") };
        Assert.IsType<ConfirmTransactionOverlay>(Ex(clean, ":wq").Overlay);
    }

    [Fact]
    public void Bd_on_a_buffer_behind_says_so_and_bd_bang_closes_it()
    {
        var b = Send(NewBuffer(Open(1)), new SwitchBufferMsg(1));
        var said = Ex(b, ":bd 1");
        Assert.True(said.NoticeIsError);
        Assert.Contains("a transaction open", said.Notice);
        Assert.Equal(2, said.Buffers.Count);
        Assert.Single(Ex(b, ":bd! 1").Buffers);
    }

    // ── Changing connection ──────────────────────────────────────────────────

    [Fact]
    public void Changing_connection_with_a_transaction_open_asks_and_anyway_connects()
    {
        var m = Open(1);
        var asked = Send(m, new ConnectBufferMsg(Other()));
        var overlay = Assert.IsType<ConfirmTransactionOverlay>(asked.Overlay);
        Assert.IsType<SwitchConnectionAction>(overlay.Then);
        Assert.Contains("[a] switch anyway", string.Join('\n', Draw(asked with { Width = 100, Height = 30 })));
        Assert.Null(asked.Switching);

        var (anyway, cmd) = Step(asked, Key(ConsoleKey.A, 'a'));
        Assert.NotNull(cmd);
        Assert.Equal("other", anyway.Switching!.Name);
        Assert.Null(anyway.Overlay);
    }

    [Fact]
    public void Escape_leaves_the_connection_alone_and_commit_switches_after_it_committed()
    {
        var asked = Send(Open(1), new ConnectBufferMsg(Other()));
        var cancelled = Send(asked, Key(ConsoleKey.Escape));
        Assert.Null(cancelled.Overlay);
        Assert.Null(cancelled.Switching);

        var (committing, _) = Step(asked, Key(ConsoleKey.C, 'c'));
        Assert.Null(committing.Switching);
        var (after, cmd) = Step(committing, new TransactionsEndedMsg(true, [new TransactionEnd(committing.ActiveId, 0, null)], new SwitchConnectionAction(Other())));
        Assert.NotNull(cmd);
        Assert.Equal("other", after.Switching!.Name);
        Assert.Equal(0, after.OpenTransactions);
    }

    [Fact]
    public void With_nothing_open_changing_connection_asks_nothing()
    {
        var (m, cmd) = Step(Open(0), new ConnectBufferMsg(Other()));
        Assert.Null(m.Overlay);
        Assert.NotNull(cmd);
    }

    // ── Ending one on purpose ────────────────────────────────────────────────

    [Fact]
    public async Task The_commit_and_rollback_commands_act_on_the_buffers_session()
    {
        foreach (var (msg, commit) in new (IMsg, bool)[] { (new CommitMsg(), true), (new RollbackMsg(), false) })
        {
            var (m, cmd) = Step(Open(1), msg);
            var ended = Assert.IsType<TransactionsEndedMsg>(await cmd!());
            Assert.Equal(commit, ended.Commit);
            Assert.Null(ended.Then);
            Assert.Equal(commit ? "Committing…" : "Rolling back…", m.Notice);
        }
    }

    [Fact]
    public void They_say_so_when_there_is_nothing_to_end_or_a_query_is_running()
    {
        var none = Step(Open(0), new CommitMsg());
        Assert.Equal("No open transaction.", none.Model.Notice);
        Assert.Null(none.Cmd);

        var running = Step(WithRun(Open(1)), new RollbackMsg());
        Assert.True(running.Model.NoticeIsError);
        Assert.Null(running.Cmd);
    }

    [Fact]
    public async Task The_ex_commands_and_the_palette_reach_them()
    {
        var (committing, commit) = Step(Open(1) with { Editor = Open().Editor.WithVim(true) }, Key(ConsoleKey.Oem1, ':'));
        committing = Type(committing, "commit");
        var (_, cmd) = Step(committing, Key(ConsoleKey.Enter, '\r'));
        Assert.True(Assert.IsType<TransactionsEndedMsg>(await cmd!()).Commit);
        Assert.Null(commit);

        var rollback = Ex(Open(1), ":rollback");
        Assert.Equal("Rolling back…", rollback.Notice);

        var entries = CommandPaletteState.From(Keys.KilnKeys.For(Open().KeyContext)).Entries.Select(e => e.Description).ToList();
        Assert.Contains("commit open transaction", entries);
        Assert.Contains("roll back open transaction", entries);
    }
}
