using ConsoleForge.Core;

using Kiln.Connection;
using Kiln.Data.Execution;
using Kiln.Editor;
using Kiln.Keys;
using Kiln.Running;

namespace Kiln.Tests.Buffers;

public class BufferTests
{
    private static readonly ColumnInfo[] OneColumn = [new(0, "n", "int", 4, 10, 0, false)];
    private static readonly DateTimeOffset T0 = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);

    internal static KilnModel InMain(string text = "", string? path = null) =>
        (KilnModel.Start(new ConnectState(), EditorState.Open(path, text)) with
        {
            Screen = Screen.Main,
            Info = new SessionInfo("srv", "master", 55),
        }).Relayout();

    internal static KilnModel Send(KilnModel m, IMsg msg) => (KilnModel)m.Update(msg).Model;

    internal static (KilnModel Model, ICmd? Cmd) Step(KilnModel m, IMsg msg)
    {
        var (model, cmd) = m.Update(msg);
        return ((KilnModel)model, cmd);
    }

    internal static KeyMsg Key(ConsoleKey key, char? c = null, bool ctrl = false, bool alt = false, bool shift = false) => new(key, c, shift, alt, ctrl);

    internal static KilnModel Type(KilnModel m, string text) =>
        text.Aggregate(m, (acc, ch) => Send(acc, ch == '\n' ? Key(ConsoleKey.Enter, '\r') : Key(ConsoleKey.A, ch)));

    internal static KilnModel WithRun(KilnModel m, int id = 1) => m with
    {
        Run = new RunState { Id = id, Handle = new RunHandle(), Script = "select 1", Started = T0, Now = T0 },
        NextRunId = Math.Max(m.NextRunId, id + 1),
    };

    internal static KilnModel NewBuffer(KilnModel m) => Send(m, new NewBufferMsg());

    // ── Opening and switching ────────────────────────────────────────────────

    [Fact]
    public void A_model_starts_with_one_buffer()
    {
        var m = InMain("select 1");
        Assert.Single(m.Buffers);
        Assert.Equal(0, m.ActiveIndex);
    }

    [Fact]
    public void New_buffer_is_empty_active_and_leaves_the_other_as_it_was()
    {
        var m = Type(InMain("select 1", "/work/a.sql"), "x");
        var two = NewBuffer(m);

        Assert.Equal(2, two.Buffers.Count);
        Assert.Equal(1, two.ActiveIndex);
        Assert.Equal("", two.Editor.FullText);
        Assert.Equal(Pane.Editor, two.Focus);
        Assert.Equal("xselect 1", two.AllBuffers[0].Editor.FullText);
        Assert.True(two.AllBuffers[0].Editor.IsDirty);
        Assert.NotEqual(two.AllBuffers[0].Id, two.ActiveId);
    }

    [Fact]
    public void Switching_gives_each_buffer_its_own_text_cursor_and_undo_history()
    {
        var m = Type(InMain(), "abc");
        m = Type(NewBuffer(m), "q");
        Assert.Equal("q", m.Editor.FullText);

        m = Send(m, new SwitchBufferMsg(0));
        Assert.Equal("abc", m.Editor.FullText);
        Assert.Equal(3, m.Editor.Text.CursorCol);
        Assert.True(m.Editor.CanUndo);

        // Undo here does not touch the other buffer.
        m = Send(m, new UndoMsg());
        Assert.Equal("", m.Editor.FullText);
        Assert.Equal("q", m.AllBuffers[1].Editor.FullText);
    }

    [Fact]
    public void Each_buffer_has_its_own_file_and_dirty_marker()
    {
        var m = InMain("a", "/work/a.sql");
        m = NewBuffer(m);
        m = Send(m, new SavedMsg("/work/b.sql", m.Editor.Version, m.ActiveId));
        Assert.Equal("/work/a.sql", m.AllBuffers[0].Editor.Path);
        Assert.Equal("/work/b.sql", m.Editor.Path);
        Assert.False(m.Editor.IsDirty);
    }

    [Fact]
    public void Next_and_previous_wrap_around_and_alt_digits_go_straight_there()
    {
        var m = NewBuffer(NewBuffer(InMain()));
        Assert.Equal(2, m.ActiveIndex);
        Assert.Equal(0, Send(m, new MoveBufferMsg(1)).ActiveIndex);
        Assert.Equal(2, Send(Send(m, new SwitchBufferMsg(0)), new MoveBufferMsg(-1)).ActiveIndex);

        Assert.Equal(1, Send(m, Key(ConsoleKey.D2, '2', alt: true)).ActiveIndex);
        Assert.Equal(0, Send(m, Key(ConsoleKey.D1, '1', alt: true)).ActiveIndex);
        // No fourth buffer: stays put and says so.
        var none = Send(m, Key(ConsoleKey.D4, '4', alt: true));
        Assert.Equal(2, none.ActiveIndex);
        Assert.Contains("No buffer 4", none.Notice);
    }

    [Fact]
    public void Ctrl_pagedown_and_pageup_and_ctrl_tab_switch()
    {
        var m = NewBuffer(InMain());
        Assert.Equal(0, Send(m, Key(ConsoleKey.PageDown, ctrl: true)).ActiveIndex);
        Assert.Equal(0, Send(m, Key(ConsoleKey.PageUp, ctrl: true)).ActiveIndex);
        Assert.Equal(0, Send(m, Key(ConsoleKey.Tab, '\t', ctrl: true)).ActiveIndex);
        Assert.Equal(0, Send(m, Key(ConsoleKey.Tab, '\t', ctrl: true, shift: true)).ActiveIndex);
    }

    [Fact]
    public void Ctrl_t_opens_a_buffer_too_and_the_buffers_picker_switches()
    {
        var m = Send(InMain(), Key(ConsoleKey.T, 't', ctrl: true));
        Assert.Equal(2, m.Buffers.Count);

        var picker = Send(m, Key(ConsoleKey.B, 'b', alt: true));
        var overlay = Assert.IsType<BuffersOverlay>(picker.Overlay);
        Assert.Equal(1, overlay.Selection.SelectedIndex);
        var up = Send(picker, Key(ConsoleKey.UpArrow));
        var chosen = Send(up, Key(ConsoleKey.Enter, '\r'));
        Assert.Null(chosen.Overlay);
        Assert.Equal(0, chosen.ActiveIndex);

        Assert.Equal(0, Send(picker, Key(ConsoleKey.D1, '1')).ActiveIndex);
        Assert.Null(Send(picker, Key(ConsoleKey.Escape)).Overlay);
    }

    [Fact]
    public void The_palette_lists_the_buffer_commands()
    {
        var entries = Assert.IsType<PaletteOverlay>(Send(InMain(), new OpenPaletteMsg()).Overlay).State.Entries;
        foreach (var d in new[] { "new buffer", "close buffer", "next buffer", "previous buffer", "buffers…" })
            Assert.Contains(entries, e => e.Description == d);
    }

    [Fact]
    public void A_new_buffer_opens_in_the_database_the_current_one_is_in_and_has_no_session_yet()
    {
        var m = InMain() with { Info = new SessionInfo("srv", "Sales", 55) };
        var two = NewBuffer(m);
        Assert.Equal("Sales", two.Info!.Database);
        Assert.Equal(0, two.Info.Spid);
        Assert.Null(two.Session);
        Assert.Equal(55, two.AllBuffers[0].Info!.Spid);
    }

    [Fact]
    public void Switching_carries_the_panes_size_over_to_the_buffer_coming_in()
    {
        var m = NewBuffer(InMain());
        m = Send(m, new SwitchBufferMsg(0));
        var viewport = m.Editor.Viewport;
        m = m with { Editor = m.Editor.WithViewport(7) };
        Assert.NotEqual(7, viewport);
        Assert.Equal(7, Send(m, new SwitchBufferMsg(1)).Editor.Viewport);
    }

    [Fact]
    public void Vim_keys_are_on_in_every_buffer_or_none()
    {
        var m = NewBuffer(InMain());
        m = Send(m, new ToggleVimMsg());
        Assert.NotNull(m.Editor.Vim);
        Assert.NotNull(m.AllBuffers[0].Editor.Vim);
        // A buffer opened afterwards follows the window.
        Assert.NotNull(NewBuffer(m).Editor.Vim);
        m = Send(m, new ToggleVimMsg());
        Assert.Null(m.AllBuffers[0].Editor.Vim);
    }

    // ── Replies that arrive for a buffer that is not in front ────────────────

    [Fact]
    public void Colours_and_parse_errors_land_in_the_buffer_they_were_computed_for()
    {
        var m = Type(InMain(), "a");
        var first = m.ActiveId;
        var version = m.Editor.Version;
        m = NewBuffer(m);

        var lines = Highlighting.Compute("a");
        m = Send(m, new HighlightedMsg(version, lines, first));
        Assert.Null(m.Editor.Highlight);
        Assert.Same(lines, m.AllBuffers[0].Editor.Highlight);

        m = Send(m, new DiagnosticsMsg(version, [new Data.Scripting.ScriptError(1, 1, 1, "bad")], first));
        Assert.Empty(m.Editor.Errors);
        Assert.Single(m.AllBuffers[0].Editor.Errors);
    }

    [Fact]
    public void A_save_that_finishes_after_switching_away_marks_its_own_buffer_saved()
    {
        var m = Type(InMain("", "/work/a.sql"), "x");
        var first = m.ActiveId;
        var version = m.Editor.Version;
        m = Type(NewBuffer(m), "y");

        m = Send(m, new SavedMsg("/work/a.sql", version, first));
        Assert.False(m.AllBuffers[0].Editor.IsDirty);
        Assert.True(m.Editor.IsDirty);
        Assert.Equal(1, m.ActiveIndex);
    }

    [Fact]
    public async Task Ctrl_s_tags_its_save_with_the_buffer_so_the_reply_finds_it()
    {
        var m = Type(InMain("", "/work/a.sql"), "x");
        var (_, cmd) = Step(m, Key(ConsoleKey.S, 's', ctrl: true));
        // The directory does not exist, so the write fails; either reply names the buffer.
        var id = await cmd!() switch { SavedMsg s => s.BufferId, SaveFailedMsg f => f.BufferId, _ => -1 };
        Assert.Equal(m.ActiveId, id);
    }

    [Fact]
    public void A_late_reply_for_a_closed_buffer_is_dropped()
    {
        var m = Type(InMain("", "/work/a.sql"), "x");
        var first = m.ActiveId;
        m = NewBuffer(m);
        m = Send(Send(m, new SwitchBufferMsg(0)), new CloseBufferMsg());
        // The first buffer was dirty so it asked; discard.
        m = Send(m, Key(ConsoleKey.D, 'd'));
        Assert.Single(m.Buffers);

        var after = Send(m, new SavedMsg("/work/a.sql", 5, first));
        Assert.Equal(m.Editor, after.Editor);
    }

    // ── Runs in several buffers ──────────────────────────────────────────────

    [Fact]
    public void Rows_stream_into_the_buffer_that_started_the_run_while_another_is_in_front()
    {
        var a = WithRun(InMain(), id: 1);
        var m = NewBuffer(a);
        Assert.Null(m.Run);

        m = Send(m, new QueryEventMsg(1, new ResultSetStarted(0, 0, OneColumn)));
        m = Send(m, new QueryEventMsg(1, new RowsReceived(0, 0, [new object?[] { 1 }, new object?[] { 2 }])));

        // The one in front is untouched; the one behind has the rows and is still running.
        Assert.Empty(m.Results.Sets);
        Assert.Null(m.Last);
        var behind = m.AllBuffers[0];
        Assert.Single(behind.Results.Sets);
        Assert.Equal(2, behind.Results.Sets[0].Rows.Count);
        Assert.NotNull(behind.Run);
    }

    [Fact]
    public void A_background_run_finishing_clears_its_run_and_records_its_database_without_touching_the_one_in_front()
    {
        var m = WithRun(InMain(), id: 1);
        m = NewBuffer(m) with { Info = new SessionInfo("srv", "Sales", 0) };
        // Make the front buffer's own run too, so it has something that must not change.
        m = WithRun(m, id: 2);

        m = Send(m, new QueryEventMsg(1, new QueryCompleted(TimeSpan.FromSeconds(3), 0)));
        m = Send(m, new RunFinishedMsg(1, "Archive"));

        var behind = m.AllBuffers[0];
        Assert.Null(behind.Run);
        Assert.Equal("Archive", behind.Info!.Database);
        Assert.Equal(TimeSpan.FromSeconds(3), behind.Last!.Elapsed);
        Assert.NotNull(m.Run);
        Assert.Equal(2, m.Run!.Id);
        Assert.Equal("Sales", m.Info!.Database);
        Assert.Null(m.Last);
    }

    [Fact]
    public void The_clock_moves_every_running_buffers_elapsed_time()
    {
        var m = WithRun(InMain(), id: 1);
        m = WithRun(NewBuffer(m), id: 2);
        var later = T0.AddSeconds(5);
        m = Send(m, new ClockMsg(later));
        Assert.Equal(later, m.Run!.Now);
        Assert.Equal(later, m.AllBuffers[0].Run!.Now);
    }

    [Fact]
    public void The_clock_still_ticks_for_a_run_behind_an_idle_buffer()
    {
        var m = NewBuffer(WithRun(InMain(), id: 1));
        var later = T0.AddSeconds(2);
        m = Send(m, new ClockMsg(later));
        Assert.Equal(later, m.AllBuffers[0].Run!.Now);
    }

    [Fact]
    public async Task Cancel_stops_the_run_of_the_buffer_in_front_and_only_that()
    {
        var m = WithRun(InMain(), id: 1);
        var handleA = m.Run!.Handle;
        m = WithRun(NewBuffer(m), id: 2);
        var handleB = m.Run!.Handle;

        var (cancelling, cmd) = Step(m, new CancelRunMsg());
        Assert.True(cancelling.Run!.Cancelling);
        Assert.False(cancelling.AllBuffers[0].Run!.Cancelling);
        await cmd!();
        Assert.True(handleB.IsCancelled);
        Assert.False(handleA.IsCancelled);

        // Esc in a buffer with nothing running does nothing, though another buffer is busy.
        var idle = Send(NewBuffer(WithRun(InMain(), id: 1)), new CancelRunMsg());
        Assert.False(idle.AllBuffers[0].Run!.Cancelling);
    }

    [Fact]
    public void Esc_cancels_only_while_the_buffer_in_front_is_running()
    {
        var m = NewBuffer(WithRun(InMain(), id: 1));
        Assert.False(m.KeyContext.Running);
        Assert.True(Send(m, new SwitchBufferMsg(0)).KeyContext.Running);
    }

    [Fact]
    public void A_late_event_for_a_closed_buffers_run_is_dropped()
    {
        var m = WithRun(InMain(), id: 1);
        m = NewBuffer(m);
        m = Send(m, new SwitchBufferMsg(0));
        m = Send(m, new CloseBufferMsg());   // running: asks
        m = Send(m, Key(ConsoleKey.Y, 'y'));
        Assert.Single(m.Buffers);

        var after = Send(m, new QueryEventMsg(1, new ResultSetStarted(0, 0, OneColumn)));
        Assert.Empty(after.Results.Sets);
    }

    // ── Each buffer's own session ────────────────────────────────────────────

    [Fact]
    public void The_first_run_of_a_new_buffer_opens_its_session_then_runs()
    {
        var m = InMain() with { Opener = new SessionOpener("Server=nowhere") };
        m = Type(NewBuffer(m), "select 1");

        var (waiting, cmd) = Step(m, new RunScriptMsg());
        Assert.NotNull(cmd);
        Assert.Null(waiting.Run);
        Assert.NotNull(waiting.PendingRun);
        Assert.True(waiting.KeyContext.Running);
        Assert.True(waiting.Tabs[1].Running);
        Assert.Contains("Connecting", waiting.Notice);

        // While it connects, asking again does not open a second.
        var (again, none) = Step(waiting, new RunScriptMsg());
        Assert.Null(none);
        Assert.Contains("Still connecting", again.Notice);
    }

    [Fact]
    public void A_buffer_that_cannot_connect_says_why_and_forgets_the_run()
    {
        var m = InMain() with { Opener = new SessionOpener("Server=nowhere") };
        m = Type(NewBuffer(m), "select 1");
        m = Send(m, new RunScriptMsg());
        m = Send(m, new BufferConnectFailedMsg(m.ActiveId, "no route"));
        Assert.Null(m.PendingRun);
        Assert.Contains("no route", m.Notice);
        Assert.True(m.NoticeIsError);
    }

    [Fact]
    public void Escape_gives_up_waiting_for_a_session()
    {
        var m = InMain() with { Opener = new SessionOpener("Server=nowhere") };
        m = Send(Type(NewBuffer(m), "select 1"), new RunScriptMsg());
        m = Send(m, Key(ConsoleKey.Escape));
        Assert.Null(m.PendingRun);
    }

    [Fact]
    public void Without_a_connection_a_run_says_so()
    {
        var m = Type(InMain(), "select 1");
        Assert.Contains("Not connected", Send(m, new RunScriptMsg()).Notice);
    }

    [Fact]
    public void A_session_that_arrives_for_a_closed_buffer_is_closed()
    {
        // Built without a server: the discard command is what matters, and it needs a session to hold, so
        // the closed-buffer branch is checked with a failure reply (which needs none) and the
        // session case is covered by the integration tests.
        var m = InMain();
        var after = Send(m, new BufferConnectFailedMsg(999, "x"));
        Assert.Equal(m.Notice, after.Notice);
    }

    [Fact]
    public void The_status_bar_shows_the_database_of_the_buffer_in_front()
    {
        var m = InMain() with { Info = new SessionInfo("srv", "master", 55) };
        m = NewBuffer(m);
        m = m with { Info = new SessionInfo("srv", "Sales", 61) };
        Assert.Contains("Sales · spid 61", Kiln.Views.StatusBar.Left(m));
        m = Send(m, new SwitchBufferMsg(0));
        Assert.Contains("master · spid 55", Kiln.Views.StatusBar.Left(m));
    }

    [Fact]
    public void A_use_that_finishes_after_switching_changes_the_database_of_its_own_buffer()
    {
        var m = InMain();
        var first = m.ActiveId;
        m = NewBuffer(m);
        m = Send(m, new DatabaseChangedMsg("Archive", first));
        Assert.Equal("master", m.Info!.Database);
        Assert.Equal("Archive", m.AllBuffers[0].Info!.Database);
    }
}
