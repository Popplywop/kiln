using System.Collections.Immutable;

using ConsoleForge.Core;

using Kiln.Connection;
using Kiln.Data.Connections;
using Kiln.Data.Debugging;
using Kiln.Debugging;
using Kiln.Editor;
using Kiln.Keys;
using Kiln.Results;
using Kiln.Settings;
using Kiln.Tests.Views;

using static Kiln.Tests.Buffers.BufferTests;
using static Kiln.Tests.Connections.BufferConnectionTests;
using static Kiln.Tests.Connections.ChangeConnectionTests;

namespace Kiln.Tests.Debugging;

/// <summary>The debugger in the model: its keys, tabs, gutter, the read-only editor, and the commit or rollback question.</summary>
public class DebuggerModelTests
{
    private const string Script = "DECLARE @i int = 1;\nSET @i = @i + 1;\nSELECT @i AS i;";

    private static KilnModel On(string text = Script, ConnectionEnvironment env = ConnectionEnvironment.None)
    {
        var m = WithSession(out _);
        return m with
        {
            Editor = EditorState.Open(null, text),
            Opener = new SessionOpener(Local, "local", env),
            StoredSettings = new KilnSettings { Autocomplete = false },
            Width = 120,
            Height = 30,
        };
    }

    // Debugging in a transaction that can be rolled back at the end.
    private static KilnModel WithRollback(KilnModel m) => Send(m, new StartDebugMsg(Rollback: true));

    private static KeyMsg AltF5 => Key(ConsoleKey.F5, null, alt: true);
    private static KeyMsg ShiftF5 => Key(ConsoleKey.F5, null, shift: true);

    private static string Screen(KilnModel m) => string.Join('\n', TextScreen.Draw(m.View(), m.Width, m.Height));

    private static KilnModel Ex(KilnModel m, string command) =>
        Send(Type(Send(m with { Editor = m.Editor.WithVim(true) }, Key(ConsoleKey.Oem1, ':')), command[1..]), Key(ConsoleKey.Enter, '\r'));

    private static DebugStepWork StepWork(KilnModel m) => Assert.IsType<DebugStepWork>(Assert.IsType<Running.RunState>(m.Run).Debug);

    // The server's answer to the step in flight: it ran, and these are the variables' values afterwards.
    private static KilnModel Answer(KilnModel m, params (string Name, object? Value)[] values) =>
        Send(m, new DebugStepDoneMsg(m.Run!.Id, new DebugOutcome(true,
            values.ToImmutableDictionary(v => v.Name.ToLowerInvariant(), v => v.Value),
            new SystemValues(RowCount: 1, TranCount: m.Debugger.Session!.State.System.TranCount))));

    private static int? PausedLine(KilnModel m) => m.Debugger.Session?.State.CurrentSpan?.StartLine;

    // ── Starting ─────────────────────────────────────────────────────────────

    [Fact]
    public void Alt_F5_starts_paused_on_the_first_statement_with_the_locals_tab_in_front()
    {
        var m = Send(On(), AltF5);
        Assert.True(m.Debugging);
        Assert.Null(m.Run);
        Assert.Equal(1, PausedLine(m));
        Assert.True(m.Results.Debugging);
        Assert.Equal(ResultsTab.Locals, m.Results.Tab);
        Assert.Contains("DEBUG line 1", Screen(m));
        Assert.Contains("Locals", Screen(m));
        Assert.Contains("Watch", Screen(m));
    }

    [Fact]
    public void Alt_D_and_the_debug_ex_command_start_it_too()
    {
        Assert.True(Send(On(), Key(ConsoleKey.D, 'd', alt: true)).Debugging);
        Assert.True(Ex(On(), ":debug").Debugging);
    }

    [Fact]
    public void A_script_that_cannot_be_debugged_says_why_in_the_messages()
    {
        var m = Send(On("WHILE 1 = 1 BEGIN BREAK; END\nBREAK;"), AltF5);
        Assert.False(m.Debugging);
        Assert.Equal(ResultsTab.Messages, m.Results.Tab);
        Assert.Contains(m.Results.Log, l => l.Text.Contains("Cannot debug: Line 2", StringComparison.Ordinal));
    }

    [Fact]
    public void With_rollback_an_open_transaction_refuses_to_start_because_the_debugger_needs_the_outermost_one()
    {
        var m = WithRollback(On() with { OpenTransactions = 1 });
        Assert.False(m.Debugging);
        Assert.True(m.NoticeIsError);
    }

    [Fact]
    public void An_open_transaction_is_the_scripts_to_use_and_is_left_open_at_the_end()
    {
        var m = Send(On() with { OpenTransactions = 1 }, AltF5);
        Assert.True(m.Debugging);
        Assert.Equal(1, m.Debugger.Session!.State.System.ScriptTranCount);
        var (ending, cmd) = Step(m, ShiftF5);
        Assert.Null(ending.Overlay);
        Assert.NotNull(cmd);
        var done = Send(ending, new DebugEndedMsg(ending.ActiveId, Commit: null, Remaining: 1, Error: null));
        Assert.False(done.Debugging);
        Assert.Equal(1, done.OpenTransactions);
    }

    [Theory]
    [InlineData('d', false)]
    [InlineData('r', true)]
    public void On_prod_starting_asks_whether_to_debug_with_rollback(char answer, bool rollback)
    {
        var m = Send(On(env: ConnectionEnvironment.Prod), AltF5);
        Assert.IsType<DebugProdOverlay>(m.Overlay);
        Assert.False(m.Debugging);
        Assert.Contains("[r] debug with rollback", Screen(m));
        Assert.IsType<DebugProdOverlay>(Send(m, Key(ConsoleKey.Enter, '\r')).Overlay);
        var cancelled = Send(m, Key(ConsoleKey.Escape));
        Assert.Null(cancelled.Overlay);
        Assert.False(cancelled.Debugging);

        var go = Send(m, Key(Enum.Parse<ConsoleKey>(char.ToUpperInvariant(answer).ToString()), answer));
        Assert.True(go.Debugging);
        Assert.Equal(rollback, go.Debugger.Session!.State.System.RollbackMode);
    }

    [Fact]
    public void Debug_rollback_is_an_ex_command_and_a_palette_command()
    {
        Assert.True(Ex(On(), ":debug rollback").Debugger.Session!.State.System.RollbackMode);
        Assert.False(Ex(On(), ":debug").Debugger.Session!.State.System.RollbackMode);
        Assert.False(Ex(On(), ":debug nonsense").Debugging);
    }

    [Fact]
    public void On_prod_a_dangerous_statement_asks_first_and_r_starts_debugging()
    {
        var m = Send(On("DELETE FROM dbo.Orders;", ConnectionEnvironment.Prod), AltF5);
        Assert.IsType<ConfirmDangerousOverlay>(m.Overlay);
        Assert.False(m.Debugging);
        var go = Send(m, Key(ConsoleKey.R, 'r'));
        Assert.IsType<DebugProdOverlay>(go.Overlay);
        var debugging = Send(go, Key(ConsoleKey.D, 'd'));
        Assert.Null(debugging.Overlay);
        Assert.True(debugging.Debugging);
    }

    // ── Scrolling the tabs ───────────────────────────────────────────────────

    // Forty variables, more than the results pane shows at 30 rows.
    private static readonly string ManyLocals =
        "DECLARE " + string.Join(", ", Enumerable.Range(1, 40).Select(i => $"@v{i} int = {i}")) + ";\nSELECT 1;";

    private static KilnModel PausedWithManyLocals()
    {
        var m = Send(On(ManyLocals), AltF5);
        m = Answer(Send(m, Key(ConsoleKey.F10, null)), [.. Enumerable.Range(1, 40).Select(i => ($"@v{i}", (object?)i))]);
        return m with { Focus = Pane.Results };
    }

    [Fact]
    public void Moving_down_the_locals_past_the_pane_scrolls_them()
    {
        var m = PausedWithManyLocals();
        Assert.Equal(ResultsTab.Locals, m.Results.Tab);
        Assert.DoesNotContain("@v40", Screen(m));

        for (var i = 0; i < 39; i++) m = Send(m, Key(ConsoleKey.DownArrow, null));

        Assert.Equal(39, m.Debugger.Locals.SelectedIndex);
        Assert.True(m.Debugger.Locals.ScrollOffset > 0);
        Assert.Contains("@v40", Screen(m));
    }

    [Fact]
    public void End_and_page_down_scroll_the_locals_too()
    {
        var end = Send(PausedWithManyLocals(), Key(ConsoleKey.End, null));
        Assert.Contains("@v40", Screen(end));

        var paged = Send(PausedWithManyLocals(), Key(ConsoleKey.PageDown, null));
        Assert.True(paged.Debugger.Locals.SelectedIndex > 1);
        Assert.True(paged.Debugger.Locals.ScrollOffset > 0);
    }

    [Fact]
    public void A_watch_added_below_the_pane_scrolls_into_view()
    {
        var m = Send(On(), AltF5);
        for (var i = 1; i <= 40; i++) m = Ex(m, $":watch {i} * 10");

        Assert.Equal(39, m.Debugger.WatchList.SelectedIndex);
        Assert.True(m.Debugger.WatchList.ScrollOffset > 0);
        Assert.Contains("40 * 10", Screen(m with { Results = m.Results.WithTab(ResultsTab.Watch) }));
    }

    // ── Stepping ─────────────────────────────────────────────────────────────

    [Fact]
    public void F10_sends_the_statement_and_the_answer_moves_to_the_next_one_with_the_value_in_locals()
    {
        var m = Send(On(), Key(ConsoleKey.F10));
        Assert.True(m.Debugging);
        m = Send(m, Key(ConsoleKey.F10));
        var work = StepWork(m);
        Assert.Contains("@i", work.Request.Sql, StringComparison.Ordinal);
        Assert.Equal((1, 1), m.Editor.RunLines);

        m = Answer(m, ("@i", 1));
        Assert.Null(m.Run);
        Assert.Equal(2, PausedLine(m));
        Assert.Equal(1, m.Debugger.Session!.State.Frame.Find("@i")!.Value);
        Assert.Contains("@i", Screen(m));
        Assert.Contains("▶", Screen(m));
    }

    [Fact]
    public void F5_continues_to_a_breakpoint_rather_than_running_the_script()
    {
        var m = Send(Send(On(), AltF5), Key(ConsoleKey.F9));
        // The cursor is on line 1: move it to line 3 and set the breakpoint there.
        m = m with { Debugger = m.Debugger.Toggled(1).Toggled(3) };
        m = Send(m, Key(ConsoleKey.F5));
        StepWork(m);
        m = Answer(m, ("@i", 1));
        StepWork(m);
        m = Answer(m, ("@i", 2));
        Assert.Equal(3, PausedLine(m));
        Assert.Null(m.Run);
    }

    [Fact]
    public void Shift_F11_runs_to_the_end_and_the_question_opens()
    {
        var m = Send(WithRollback(On()), Key(ConsoleKey.F11, null, shift: true));
        m = Answer(m, ("@i", 1));
        m = Answer(m, ("@i", 2));
        m = Answer(m);
        Assert.Equal(DebugStatus.Finished, m.Debugger.Session!.State.Status);
        var end = Assert.IsType<DebugEndOverlay>(m.Overlay);
        Assert.True(end.Finished);
        Assert.Contains("The script has finished.", Screen(m));
    }

    [Fact]
    public void Outside_a_session_F5_runs_and_shift_F11_does_nothing()
    {
        var run = Send(On(), Key(ConsoleKey.F5));
        Assert.NotNull(run.Run);
        Assert.Null(run.Run!.Debug);
        Assert.False(run.Debugging);
        var nothing = Send(On(), Key(ConsoleKey.F11, null, shift: true));
        Assert.False(nothing.Debugging);
        Assert.Null(nothing.Run);
    }

    [Fact]
    public void Esc_cancels_the_step_in_flight_and_the_session_stays_paused()
    {
        var m = Send(Send(On(), AltF5), Key(ConsoleKey.F10));
        var (cancelling, cmd) = Step(m, Key(ConsoleKey.Escape));
        Assert.NotNull(cmd);
        Assert.True(cancelling.Run!.Cancelling);
        var after = Send(cancelling, new DebugStepDoneMsg(m.Run!.Id, new DebugOutcome(false, ImmutableDictionary<string, object?>.Empty, Cancelled: true)));
        Assert.True(after.Debugging);
        Assert.Equal(1, PausedLine(after));
        Assert.Contains(after.Results.Log, l => l.Text.Contains("Cancelled", StringComparison.Ordinal));
    }

    // ── Breakpoints ──────────────────────────────────────────────────────────

    [Fact]
    public void F9_in_the_editor_toggles_a_breakpoint_and_the_gutter_shows_it()
    {
        var m = Send(On(), Key(ConsoleKey.F9));
        Assert.Equal([1], m.Debugger.Breakpoints);
        Assert.Null(m.Maximized);
        Assert.Contains("●", Screen(m));
        Assert.Empty(Send(m, Key(ConsoleKey.F9)).Debugger.Breakpoints);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void F9_outside_the_editor_does_nothing(bool results)
    {
        var m = Send(On() with { Focus = results ? Pane.Results : Pane.Explorer }, Key(ConsoleKey.F9));
        Assert.Empty(m.Debugger.Breakpoints);
        Assert.Null(m.Maximized);
    }

    [Fact]
    public void Ctrl_F9_and_alt_Z_maximize_the_focused_pane_and_leave_breakpoints_alone()
    {
        foreach (var pane in new[] { Pane.Editor, Pane.Results })
            foreach (var key in new[] { Key(ConsoleKey.F9, null, ctrl: true), Key(ConsoleKey.Z, 'z', alt: true) })
            {
                var m = Send(On() with { Focus = pane }, key);
                Assert.Equal(pane, m.Maximized);
                Assert.Empty(m.Debugger.Breakpoints);
                Assert.Null(Send(m, key).Maximized);
            }
    }

    [Fact]
    public void The_break_ex_command_takes_a_line_or_clears_them_all()
    {
        var m = Ex(On(), ":break 3");
        Assert.Equal([3], m.Debugger.Breakpoints);
        m = Ex(m, ":breakpoint 2");
        Assert.Equal([2, 3], m.Debugger.Breakpoints);
        Assert.Empty(Ex(m, ":break clear").Debugger.Breakpoints);
        Assert.True(Ex(m, ":break 99").NoticeIsError);
    }

    [Fact]
    public void Breakpoints_move_with_lines_added_or_removed_above_them()
    {
        var m = On() with { Debugger = new DebuggerState().Toggled(2).Toggled(3) };
        // A new line at the top pushes both down.
        var added = Send(m, Key(ConsoleKey.Enter, '\r'));
        Assert.Equal([3, 4], added.Debugger.Breakpoints);
        // And taking it away brings them back.
        var removed = Send(added, Key(ConsoleKey.Backspace, '\b'));
        Assert.Equal([2, 3], removed.Debugger.Breakpoints);
    }

    // ── Read-only while debugging ────────────────────────────────────────────

    [Fact]
    public void The_editor_is_read_only_while_debugging()
    {
        var m = Send(On(), AltF5);
        var typed = Send(m, Key(ConsoleKey.X, 'x'));
        Assert.Equal(m.Editor.FullText, typed.Editor.FullText);
        Assert.Contains("read-only", typed.Notice, StringComparison.Ordinal);
    }

    [Fact]
    public void Format_is_refused_while_debugging_and_the_text_stays()
    {
        const string messy = "select a,b from t where x=1;\nselect 2;";
        var m = Send(On(messy), AltF5);
        var (refused, cmd) = Step(m, new FormatMsg());
        Assert.Null(cmd);
        Assert.Equal(KilnModel.ReadOnlyWhileDebugging, refused.Notice);
        Assert.Equal(messy, refused.Editor.FullText);
    }

    [Fact]
    public void A_format_asked_for_before_the_session_does_not_land_in_it()
    {
        const string messy = "select a,b from t where x=1;\nselect 2;";
        var before = On(messy);
        var formatted = Formatting.Compute(before.PlanFormat(false));
        var m = Send(Send(before, AltF5), formatted);
        Assert.Equal(KilnModel.ReadOnlyWhileDebugging, m.Notice);
        Assert.DoesNotContain("Formatted", m.Notice, StringComparison.Ordinal);
        Assert.Equal(messy, m.Editor.FullText);
        Assert.True(m.Debugging);
    }

    [Fact]
    public void Commit_and_rollback_commands_are_refused_while_the_debugger_owns_the_transaction()
    {
        var m = Send(On(), AltF5) with { OpenTransactions = 1 };
        var refused = Send(m, new CommitMsg());
        Assert.True(refused.NoticeIsError);
        Assert.True(refused.Debugging);
    }

    // ── Ending ───────────────────────────────────────────────────────────────

    [Fact]
    public void With_nothing_open_the_session_ends_without_a_question()
    {
        var m = Send(Send(On("SET NOCOUNT ON;\nSELECT 1;"), AltF5), Key(ConsoleKey.F5));
        m = Answer(m);
        m = Answer(m);
        Assert.Null(m.Overlay);
        Assert.True(m.Debugger.Session!.Ending);
        var done = Send(m, new DebugEndedMsg(m.ActiveId, Commit: null, Remaining: 0, Error: null));
        Assert.False(done.Debugging);
        Assert.False(done.Results.Debugging);
        Assert.Equal("Debugging ended.", done.Notice);
    }

    [Fact]
    public void Stopping_halfway_says_the_changes_are_kept()
    {
        var m = Send(Send(On(), AltF5), ShiftF5);
        Assert.Null(m.Overlay);
        var done = Send(m, new DebugEndedMsg(m.ActiveId, Commit: null, Remaining: 0, Error: null));
        Assert.False(done.Debugging);
        Assert.Contains(done.Results.Log, l => l.Text.Contains("is kept", StringComparison.Ordinal));
    }

    [Fact]
    public void A_cleanup_that_fails_still_ends_the_session()
    {
        var m = Send(Send(On(), AltF5), ShiftF5);
        var done = Send(m, new DebugEndedMsg(m.ActiveId, Commit: null, Remaining: null, Error: "broken"));
        Assert.False(done.Debugging);
        Assert.Contains(done.Results.Log, l => l.Text.Contains("broken", StringComparison.Ordinal));
    }

    [Fact]
    public void A_transaction_the_script_left_open_is_asked_about()
    {
        var m = Send(Send(On("BEGIN TRAN;"), AltF5), Key(ConsoleKey.F5));
        m = Send(m, new DebugStepDoneMsg(m.Run!.Id, DebugOutcome.Ok(new SystemValues(TranCount: 1))));
        Assert.IsType<DebugEndOverlay>(m.Overlay);
        Assert.Contains("The script left a transaction open.", Screen(m));
    }

    [Fact]
    public void The_connection_cannot_change_while_debugging()
    {
        var refused = Send(Send(On(), AltF5), new ConnectionsMsg());
        Assert.Null(refused.Overlay);
        Assert.True(refused.NoticeIsError);
        Assert.Contains("Stop debugging first", refused.Notice, StringComparison.Ordinal);
    }

    [Fact]
    public void Shift_F5_asks_and_on_a_prod_connection_enter_rolls_back()
    {
        var m = Send(WithRollback(On(env: ConnectionEnvironment.Prod)), ShiftF5);
        var end = Assert.IsType<DebugEndOverlay>(m.Overlay);
        Assert.True(end.RollbackByDefault);
        Assert.Contains("Enter rolls back", Screen(m));
        var (ending, cmd) = Step(m, Key(ConsoleKey.Enter, '\r'));
        Assert.NotNull(cmd);
        Assert.Null(ending.Overlay);
        Assert.True(ending.Debugger.Session!.Ending);
        Assert.Equal("Rolling back…", ending.Notice);

        var done = Send(ending, new DebugEndedMsg(ending.ActiveId, Commit: false, Remaining: 0, Error: null));
        Assert.False(done.Debugging);
        Assert.False(done.Results.Debugging);
        Assert.Equal(ResultsTab.Messages, done.Results.Tab);
        Assert.Equal(0, done.OpenTransactions);
        Assert.Contains(done.Results.Log, l => l.Text.Contains("rolled back", StringComparison.Ordinal));
    }

    [Fact]
    public void Elsewhere_enter_commits_and_r_still_rolls_back()
    {
        var m = Send(WithRollback(On()), ShiftF5);
        Assert.False(Assert.IsType<DebugEndOverlay>(m.Overlay).RollbackByDefault);
        Assert.Equal("Committing…", Send(m, Key(ConsoleKey.Enter, '\r')).Notice);
        Assert.Equal("Rolling back…", Send(m, Key(ConsoleKey.R, 'r')).Notice);
        Assert.Equal("Committing…", Send(m, Key(ConsoleKey.C, 'c')).Notice);
    }

    [Fact]
    public void Esc_in_the_question_goes_on_debugging()
    {
        var m = Send(Send(WithRollback(On()), ShiftF5), Key(ConsoleKey.Escape));
        Assert.Null(m.Overlay);
        Assert.True(m.Debugging);
        Assert.False(m.Debugger.Session!.Ending);
    }

    [Fact]
    public void A_failed_commit_keeps_the_session_so_it_can_be_tried_again()
    {
        var m = Send(Send(WithRollback(On()), ShiftF5), Key(ConsoleKey.C, 'c'));
        var failed = Send(m, new DebugEndedMsg(m.ActiveId, Commit: true, Remaining: null, Error: "broken"));
        Assert.True(failed.Debugging);
        Assert.False(failed.Debugger.Session!.Ending);
        Assert.True(failed.NoticeIsError);
    }

    [Fact]
    public void Stop_while_a_step_runs_cancels_it_and_asks_when_it_has_stopped()
    {
        var m = Send(WithRollback(On()), Key(ConsoleKey.F10));
        var (stopping, cmd) = Step(m, ShiftF5);
        Assert.NotNull(cmd);
        Assert.Null(stopping.Overlay);
        var stopped = Send(stopping, new DebugStepDoneMsg(m.Run!.Id, new DebugOutcome(false, ImmutableDictionary<string, object?>.Empty, Cancelled: true)));
        Assert.IsType<DebugEndOverlay>(stopped.Overlay);
    }

    // ── Watches ──────────────────────────────────────────────────────────────

    [Fact]
    public void Shift_F9_asks_for_an_expression_and_a_paused_session_evaluates_it()
    {
        var m = Send(Send(On(), AltF5), Key(ConsoleKey.F9, null, shift: true));
        Assert.IsType<WatchPromptOverlay>(m.Overlay);
        m = Send(Type(m, "@i * 2"), Key(ConsoleKey.Enter, '\r'));
        Assert.Null(m.Overlay);
        Assert.Equal(["@i * 2"], m.Debugger.Watches);
        Assert.Equal(ResultsTab.Watch, m.Results.Tab);
        var work = Assert.IsType<DebugWatchWork>(m.Run!.Debug);
        Assert.Equal("@i * 2", Assert.Single(work.Watches).Expression);

        m = Send(m, new WatchesEvaluatedMsg(m.Run!.Id, [new WatchValue("@i * 2", 4, "int", null)]));
        Assert.Null(m.Run);
        Assert.Contains("@i * 2", Screen(m));
        Assert.Contains("4", Screen(m));
    }

    [Fact]
    public void After_a_step_the_watches_are_evaluated_again()
    {
        var m = Ex(On(), ":watch @i");
        Assert.Equal(["@i"], m.Debugger.Watches);
        m = Send(Send(m, AltF5), Key(ConsoleKey.F10));
        m = Answer(m, ("@i", 1));
        Assert.IsType<DebugWatchWork>(m.Run!.Debug);
    }

    [Fact]
    public void In_the_watch_tab_d_removes_the_selected_watch_and_unwatch_clears_them()
    {
        var m = Ex(Ex(On(), ":watch @a"), ":watch @b") with { Focus = Pane.Results };
        m = m with { Results = m.Results with { Debugging = true } };
        m = m with { Results = m.Results.WithTab(ResultsTab.Watch) };
        m = Send(m, Key(ConsoleKey.D, 'd'));
        Assert.Single(m.Debugger.Watches);
        Assert.Empty(Ex(m with { Focus = Pane.Editor }, ":unwatch").Debugger.Watches);
    }

    // ── Buffers ──────────────────────────────────────────────────────────────

    [Fact]
    public void Each_buffer_keeps_its_own_breakpoints()
    {
        var m = Send(On(), Key(ConsoleKey.F9));
        var other = NewBuffer(m);
        Assert.Empty(other.Debugger.Breakpoints);
        var back = Send(other, new SwitchBufferMsg(0));
        Assert.Equal([1], back.Debugger.Breakpoints);
    }

    [Fact]
    public void The_palette_lists_the_debugger_commands()
    {
        var bindings = KilnKeys.For(On().KeyContext).Bindings.Select(b => b.HelpDescription).ToList();
        Assert.Contains("debug script or selection", bindings);
        Assert.Contains("toggle breakpoint", bindings);
        Assert.Contains("debug: step over", bindings);
        Assert.Contains("debug: add watch…", bindings);
        Assert.Contains("debug: clear all breakpoints", bindings);
    }

    // ── How the paused statement and the debugger's rows look ────────────────

    [Fact]
    public void The_paused_statement_has_the_debuggers_background_under_its_syntax_colours_and_no_reverse_video()
    {
        var m = Answer(Send(Send(On(), AltF5), Key(ConsoleKey.F10)), ("@i", 1));
        Assert.Equal(2, PausedLine(m));
        var screen = TextScreen.Paint(m.View(), m.Width, m.Height, Kiln.Views.Theming.Theme);
        var row = Array.FindIndex(screen.Lines, l => l.Contains("SET @i = @i + 1;"));
        var col = screen.Lines[row].IndexOf("SET", StringComparison.Ordinal);

        Assert.Equal(Kiln.Views.DebugView.Current.Bg, screen.StyleAt(col, row).Bg);
        Assert.Equal(Kiln.Views.DebugView.Current.Bg, screen.StyleAt(col + "SET @i = @i + 1".Length, row).Bg);
        // Not a search match: its own colour, and the lines around it have none.
        Assert.NotEqual(Kiln.Views.Theming.Theme.SearchMatchStyle.Bg, Kiln.Views.DebugView.Current.Bg);
        Assert.NotEqual(Kiln.Views.Theming.Theme.CurrentSearchMatchStyle.Bg, Kiln.Views.DebugView.Current.Bg);
        Assert.Null(screen.StyleAt(col, row - 1).Bg);
        Assert.False(screen.AnyReverse);
        // It is a mark of the text area's, not passed as search highlights.
        var area = Frame.Focusable<ConsoleForge.Widgets.TextArea>(m.View()).Single();
        Assert.Null(area.Highlights);
        var mark = Assert.Single(area.Marks!);
        Assert.Equal(new ConsoleForge.Widgets.TextMark(1, 0, "SET @i = @i + 1;".Length, Kiln.Views.DebugView.Current), mark);
    }

    [Fact]
    public void A_statement_over_several_lines_is_marked_on_each_from_its_indent_to_its_end()
    {
        const string script = "DECLARE @i int =\n    1 +\n    2;\nSELECT @i AS i;";
        var m = Send(On(script), AltF5);
        Assert.Equal(1, PausedLine(m));
        var marks = Frame.Focusable<ConsoleForge.Widgets.TextArea>(m.View()).Single().Marks!;
        Assert.Equal([0, 1, 2], marks.Select(k => k.Row));
        Assert.Equal([0, 4, 4], marks.Select(k => k.StartCol));
        Assert.Equal(["DECLARE @i int =".Length, "    1 +".Length], marks.Take(2).Select(k => k.EndCol));
        Assert.All(marks, k => Assert.Equal(Kiln.Views.DebugView.Current, k.Style));

        var screen = TextScreen.Paint(m.View(), m.Width, m.Height, Kiln.Views.Theming.Theme);
        var first = Array.FindIndex(screen.Lines, l => l.Contains("DECLARE @i int ="));
        var declare = screen.Lines[first].IndexOf("DECLARE", StringComparison.Ordinal);
        Assert.Equal(Kiln.Views.DebugView.Current.Bg, screen.StyleAt(declare, first).Bg);
        Assert.Equal(Kiln.Views.DebugView.Current.Bg, screen.StyleAt(declare + 4, first + 1).Bg); // "1"
        Assert.Equal(Kiln.Views.DebugView.Current.Bg, screen.StyleAt(declare + 4, first + 2).Bg); // "2"
        Assert.Null(screen.StyleAt(declare, first + 1).Bg); // the indent is not the statement's
        Assert.Null(screen.StyleAt(declare, first + 3).Bg); // nor is the next statement
        Assert.False(screen.AnyReverse);
    }

    [Fact]
    public void A_find_while_paused_shows_its_matches_over_the_paused_statement()
    {
        var m = Answer(Send(Send(On(), AltF5), Key(ConsoleKey.F10)), ("@i", 1));
        m = Send(m, Key(ConsoleKey.F, 'f', ctrl: true));
        m = Type(m, "@i");
        Assert.NotNull(m.Find);
        var area = Frame.Focusable<ConsoleForge.Widgets.TextArea>(m.View()).Single();
        Assert.NotNull(area.Highlights);
        Assert.Single(area.Marks!); // the statement is still marked under the matches
        var screen = TextScreen.Paint(m.View(), m.Width, m.Height, Kiln.Views.Theming.Theme);
        var row = Array.FindIndex(screen.Lines, l => l.Contains("SET @i = @i + 1;"));
        var line = screen.Lines[row];
        var set = line.IndexOf("SET", StringComparison.Ordinal);
        var at = line.IndexOf("@i", set, StringComparison.Ordinal);
        Assert.Equal(Kiln.Views.DebugView.Current.Bg, screen.StyleAt(set, row).Bg);
        Assert.Contains(screen.StyleAt(at, row).Bg, new[] { Kiln.Views.Theming.Theme.SearchMatchStyle.Bg, Kiln.Views.Theming.Theme.CurrentSearchMatchStyle.Bg });
    }

    [Fact]
    public void The_locals_cursor_row_is_the_themes_row_background_and_dims_when_the_editor_has_the_keys()
    {
        var m = Answer(Send(Send(On(), AltF5), Key(ConsoleKey.F10)), ("@i", 1));
        var focused = TextScreen.Paint((m with { Focus = Pane.Results }).View(), m.Width, m.Height, Kiln.Views.Theming.Theme);
        var idle = TextScreen.Paint((m with { Focus = Pane.Editor }).View(), m.Width, m.Height, Kiln.Views.Theming.Theme);
        var row = Array.FindLastIndex(focused.Lines, l => l.Contains(" @i ") && l.Contains("int"));
        var col = focused.Lines[row].IndexOf("@i", StringComparison.Ordinal);

        Assert.Equal(Kiln.Views.Theming.Theme.SelectedRowStyle.Bg, focused.StyleAt(col, row).Bg);
        Assert.Equal(Kiln.Views.Theming.Theme.SelectedRowInactiveStyle.Bg, idle.StyleAt(col, row).Bg);
        Assert.Equal(Kiln.Views.Theming.Accent.Fg, focused.StyleAt(col, row).Fg); // the name keeps its colour
        Assert.False(focused.AnyReverse);
    }

    [Fact]
    public void Under_sixteen_colours_the_locals_cursor_row_is_reverse_video_as_a_lists_is()
    {
        var m = Answer(Send(Send(On(), AltF5), Key(ConsoleKey.F10)), ("@i", 1)) with { Focus = Pane.Results };
        var screen = TextScreen.Paint(m.View(), m.Width, m.Height, Kiln.Views.Theming.Theme, ConsoleForge.Styling.ColorProfile.Ansi);
        var row = Array.FindLastIndex(screen.Lines, l => l.Contains(" @i ") && l.Contains("int"));
        var col = screen.Lines[row].IndexOf("@i", StringComparison.Ordinal);
        Assert.True(screen.StyleAt(col, row).IsReverse);
        Assert.Null(screen.StyleAt(col, row).Bg);
    }
}
