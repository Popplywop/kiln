using ConsoleForge.Core;

using Kiln.Data.Execution;
using Kiln.Editor;
using Kiln.Keys;
using Kiln.Results;

using static Kiln.Tests.Extras.Models;

namespace Kiln.Tests.Workflow;

/// <summary>From an error in the Messages tab to its line in the editor, and between the errors of a run.</summary>
public class ErrorJumpTests
{
    private static string Script(int lines) => string.Join('\n', Enumerable.Range(1, lines).Select(i => i % 10 == 0 ? $"    select {i} -- ten" : $"select {i}"));

    private static QueryError Error(int number, int? scriptLine, string message = "Invalid object name 'x'.", string? procedure = null) => new()
    {
        BatchIndex = 0, Number = number, Severity = 16, State = 1, LineNumber = scriptLine ?? 0, ScriptLine = scriptLine, Procedure = procedure, Message = message,
    };

    // A model with a run in flight that has reported the given errors, finished, and the editor in front.
    private static KilnModel AfterRun(string text, params QueryError[] errors)
    {
        var m = (KilnModel.Start(new Connection.ConnectState(), EditorState.Open(null, text)) with
        {
            Screen = Screen.Main,
            Info = new SessionInfo("srv", "Sales", 55),
            Width = 120,
            Height = 40,
        }).Relayout();
        m = m with { Run = new Running.RunState { Id = 1, Handle = new Running.RunHandle(), Script = text, Started = DateTimeOffset.UnixEpoch, Now = DateTimeOffset.UnixEpoch }, NextRunId = 2 };
        foreach (var e in errors) m = Send(m, new QueryEventMsg(1, e));
        m = Send(m, new QueryEventMsg(1, new QueryCompleted(TimeSpan.FromMilliseconds(5), errors.Length)));
        m = Send(m, new RunFinishedMsg(1, "Sales"));
        return Views.Frame.Settle(m);
    }

    private static KilnModel InMessages(KilnModel m) =>
        Send(m, new FocusPaneMsg(Pane.Results)) with { Results = m.Results.WithTab(ResultsTab.Messages) };

    // The Messages cursor on the header of error number n (1-based).
    private static KilnModel OnError(KilnModel m, int n)
    {
        var at = m.Results.ErrorTargets[n - 1];
        return m with { Results = m.Results with { LogScroll = m.Results.LogScroll.MoveTo(at) } };
    }

    // ── What the Messages tab knows ──────────────────────────────────────────

    [Fact]
    public void Every_line_of_an_error_names_the_script_line_and_only_the_first_is_a_header()
    {
        var m = AfterRun(Script(20), Error(208, 7, "Invalid object name 'x'.\nSecond line."));
        var errorLines = m.Results.Log.Where(l => l.Kind == LogKind.Error).ToList();
        Assert.Equal(3, errorLines.Count);
        Assert.All(errorLines, l => Assert.Equal(7, l.ScriptLine));
        Assert.Equal([true, false, false], errorLines.Select(l => l.IsHeader));
    }

    [Fact]
    public void An_error_in_a_procedure_has_no_line_to_go_to()
    {
        var m = AfterRun(Script(20), Error(547, null, "constraint", procedure: "dbo.p"), Error(208, 4));
        Assert.Equal(1, m.Results.JumpableErrors);
        Assert.Single(m.Results.ErrorTargets);
    }

    // ── The gutter ───────────────────────────────────────────────────────────

    [Fact]
    public void Lines_the_run_failed_on_are_marked_until_the_next_edit()
    {
        var m = AfterRun(Script(20), Error(208, 7), Error(207, 12));
        Assert.Equal([7, 12], m.Editor.RunErrorLines.Order());

        var edited = Send(m, Char('x'));
        Assert.Empty(edited.Editor.RunErrorLines);
        // Moving the cursor is not an edit.
        Assert.Equal([7, 12], Send(m, Key(ConsoleKey.DownArrow)).Editor.RunErrorLines.Order());
    }

    [Fact]
    public void A_run_that_is_still_waiting_to_connect_leaves_the_marks_as_they_were()
    {
        // The run that clears them starts when the session is open (the integration test plays that one); until then they are still true.
        var m = AfterRun(Script(20), Error(208, 7));
        m = m with { Session = null, Opener = new Connection.SessionOpener("Server=srv;Integrated Security=true") };
        var waiting = Send(m, new RunScriptMsg());
        Assert.NotNull(waiting.PendingRun);
        Assert.Equal([7], waiting.Editor.RunErrorLines);
    }

    [Fact]
    public void The_gutter_draws_a_mark_on_the_failed_line()
    {
        var m = AfterRun(Script(20), Error(208, 3));
        var screen = Views.TextScreen.Draw(m.View(), m.Width, m.Height);
        Assert.Contains(screen, l => l.Contains("✗") && l.Contains("select 3"));
    }

    // ── Jumping ──────────────────────────────────────────────────────────────

    [Fact]
    public void Enter_on_an_error_puts_the_editor_cursor_on_the_first_non_blank_of_its_line_and_focuses_it()
    {
        var m = InMessages(AfterRun(Script(40), Error(208, 10)));
        m = OnError(m, 1);
        Assert.Equal(Pane.Results, m.Focus);

        m = Send(m, Key(ConsoleKey.Enter, '\r'));
        Assert.Equal(Pane.Editor, m.Focus);
        Assert.Equal(9, m.Editor.Text.CursorRow);
        Assert.Equal(4, m.Editor.Text.CursorCol); // line 10 is indented four spaces
        Assert.False(m.Editor.Text.HasSelection);
        Assert.Equal("Error 1 of 1: line 10", m.Notice);
    }

    [Fact]
    public void The_target_line_is_scrolled_into_view()
    {
        var m = InMessages(AfterRun(Script(200), Error(208, 150)));
        Assert.Equal(0, m.Editor.ScrollRow);
        m = Send(OnError(m, 1), Key(ConsoleKey.Enter, '\r'));
        Assert.InRange(149, m.Editor.ScrollRow, m.Editor.ScrollRow + m.Editor.Viewport - 1);
    }

    [Fact]
    public void Enter_works_on_the_message_text_too_not_only_the_header()
    {
        var m = InMessages(AfterRun(Script(40), Error(208, 5, "Invalid object name 'x'.")));
        var textLine = m.Results.ErrorTargets[0] + 1;
        m = m with { Results = m.Results with { LogScroll = m.Results.LogScroll.MoveTo(textLine) } };
        m = Send(m, Key(ConsoleKey.Enter, '\r'));
        Assert.Equal(4, m.Editor.Text.CursorRow);
        // And the current error is the header's, so next continues from there.
        Assert.Equal(m.Results.ErrorTargets[0], m.Results.ErrorCursor);
    }

    [Fact]
    public void Enter_on_a_line_that_is_no_error_does_nothing()
    {
        var m = InMessages(AfterRun(Script(40), Error(208, 5)));
        m = m with { Results = m.Results with { LogScroll = m.Results.LogScroll.MoveTo(m.Results.Log.Count - 1) } }; // the completion time
        var after = Send(m, Key(ConsoleKey.Enter, '\r'));
        Assert.Equal(Pane.Results, after.Focus);
        Assert.Equal(0, after.Editor.Text.CursorRow);
    }

    [Fact]
    public void Jumping_from_a_maximized_results_pane_shows_the_editor_and_closes_the_find_bar()
    {
        var m = InMessages(AfterRun(Script(40), Error(208, 5)));
        m = Send(m, new FocusPaneMsg(Pane.Editor));
        m = Send(m, new FindMsg());
        m = Send(m, new FocusPaneMsg(Pane.Results)) with { Maximized = Pane.Results };
        m = Send(OnError(m, 1), Key(ConsoleKey.Enter, '\r'));
        Assert.Null(m.Maximized);
        Assert.Null(m.Find);
        Assert.Equal(Pane.Editor, m.Focus);
    }

    [Fact]
    public void A_click_on_an_error_in_the_messages_goes_to_it_and_a_click_elsewhere_only_moves_the_cursor()
    {
        var m = Views.Frame.Settle(InMessages(AfterRun(Script(40), Error(208, 6))));
        var screen = Views.TextScreen.Draw(m.View(), m.Width, m.Height);
        var row = Array.FindIndex(screen, l => l.Contains("Msg 208"));
        Assert.True(row >= 0, string.Join('\n', screen));
        var col = screen[row].IndexOf("Msg 208", StringComparison.Ordinal);

        var clicked = Send(m, new MouseMsg(MouseButton.Left, MouseAction.Press, col, row, false));
        Assert.Equal(Pane.Editor, clicked.Focus);
        Assert.Equal(5, clicked.Editor.Text.CursorRow);

        var meta = Array.FindIndex(screen, l => l.Contains("Completion time"));
        var onMeta = Send(m, new MouseMsg(MouseButton.Left, MouseAction.Press, col, meta, false));
        Assert.Equal(Pane.Results, onMeta.Focus);
        Assert.Equal(m.Results.Log.Count - 1, onMeta.Results.LogScroll.SelectedIndex);
    }

    [Fact]
    public void A_line_past_the_end_of_a_shortened_script_goes_to_the_last_line()
    {
        var m = AfterRun(Script(40), Error(208, 30));
        m = m with { Editor = EditorState.Open(null, "select 1\nselect 2") };
        m = Send(Send(m, new FocusPaneMsg(Pane.Results)), new JumpToErrorMsg());
        Assert.Equal(1, m.Editor.Text.CursorRow);
    }

    // ── Next and previous ────────────────────────────────────────────────────

    [Fact]
    public void Next_and_previous_error_step_through_the_run_and_wrap()
    {
        var m = AfterRun(Script(40), Error(208, 5), Error(207, 12), Error(8134, 30));

        m = Send(m, new StepErrorMsg(1));
        Assert.Equal(4, m.Editor.Text.CursorRow);
        Assert.Equal("Error 1 of 3: line 5", m.Notice);
        m = Send(m, new StepErrorMsg(1));
        Assert.Equal(11, m.Editor.Text.CursorRow);
        m = Send(m, new StepErrorMsg(1));
        Assert.Equal(29, m.Editor.Text.CursorRow);
        m = Send(m, new StepErrorMsg(1));
        Assert.Equal(4, m.Editor.Text.CursorRow); // wrapped
        m = Send(m, new StepErrorMsg(-1));
        Assert.Equal(29, m.Editor.Text.CursorRow);
    }

    [Fact]
    public void Previous_from_nowhere_goes_to_the_last_error()
    {
        var m = Send(AfterRun(Script(40), Error(208, 5), Error(207, 12)), new StepErrorMsg(-1));
        Assert.Equal(11, m.Editor.Text.CursorRow);
    }

    [Fact]
    public void The_messages_cursor_follows_the_current_error()
    {
        var m = AfterRun(Script(40), Error(208, 5), Error(207, 12));
        m = Send(Send(m, new StepErrorMsg(1)), new StepErrorMsg(1));
        Assert.Equal(m.Results.ErrorTargets[1], m.Results.LogScroll.SelectedIndex);
    }

    [Fact]
    public void Without_an_error_to_go_to_there_is_a_notice_and_nothing_moves()
    {
        var m = AfterRun(Script(40));
        var after = Send(m, new StepErrorMsg(1));
        Assert.Equal("No errors with a line to go to.", after.Notice);
        Assert.Equal(m.Editor.Text.CursorRow, after.Editor.Text.CursorRow);
    }

    [Fact]
    public void A_new_run_starts_the_errors_over()
    {
        var m = AfterRun(Script(40), Error(208, 5));
        m = Send(m, new StepErrorMsg(1));
        Assert.NotNull(m.Results.ErrorCursor);
        Assert.Empty(m.Results.ForNewRun().ErrorTargets);
        Assert.Null(m.Results.ForNewRun().ErrorCursor);
    }

    // ── The keys ─────────────────────────────────────────────────────────────

    [Fact]
    public void Alt_period_and_alt_comma_step_through_the_errors_from_the_editor()
    {
        var m = AfterRun(Script(40), Error(208, 5), Error(207, 12));
        m = Send(m, Key(ConsoleKey.OemPeriod, '.', alt: true));
        Assert.Equal(4, m.Editor.Text.CursorRow);
        m = Send(m, Key(ConsoleKey.OemPeriod, '.', alt: true));
        Assert.Equal(11, m.Editor.Text.CursorRow);
        m = Send(m, Key(ConsoleKey.OemComma, ',', alt: true));
        Assert.Equal(4, m.Editor.Text.CursorRow);
    }

    [Fact]
    public void The_keys_are_unbound_and_out_of_the_palette_while_no_error_names_a_line()
    {
        var quiet = AfterRun(Script(40));
        Assert.DoesNotContain(KilnKeys.For(quiet.KeyContext).Bindings, b => b.HelpDescription is "next error" or "previous error" or "go to error");
        var failed = AfterRun(Script(40), Error(208, 5));
        Assert.Contains(KilnKeys.For(failed.KeyContext).Bindings, b => b.HelpDescription == "next error");
        Assert.Contains(KilnKeys.For(failed.KeyContext).Bindings, b => b.HelpDescription == "go to error");
    }

    [Fact]
    public void Enter_is_bound_to_go_to_error_only_while_the_messages_cursor_is_on_one()
    {
        var m = InMessages(AfterRun(Script(40), Error(208, 5)));
        Assert.Contains(KilnKeys.Help(OnError(m, 1).KeyContext), b => b.HelpDescription == "go to line");
        var onMeta = m with { Results = m.Results with { LogScroll = m.Results.LogScroll.MoveTo(m.Results.Log.Count - 1) } };
        Assert.DoesNotContain(KilnKeys.Help(onMeta.KeyContext), b => b.HelpDescription == "go to line");
        // From the editor Enter types, so it is not the palette entry's key there.
        Assert.False(KilnKeys.For(AfterRun(Script(40), Error(208, 5)).KeyContext).Handle(Key(ConsoleKey.Enter, '\r')) is JumpToErrorMsg);
    }

    // ── Vim's quickfix ───────────────────────────────────────────────────────

    private static KilnModel Ex(KilnModel m, string line)
    {
        m = Send(m, new FocusPaneMsg(Pane.Editor));
        m = line.Aggregate(Send(m, Key(ConsoleKey.Oem1, ':')), (acc, ch) => Send(acc, Key(ConsoleKey.A, ch)));
        return Send(m, Key(ConsoleKey.Enter, '\r'));
    }

    private static KilnModel WithVim(KilnModel m) => m with { Editor = m.Editor.WithVim(true) };

    [Fact]
    public void Cn_cp_and_cc_are_the_quickfix_commands_for_the_errors()
    {
        var m = WithVim(AfterRun(Script(40), Error(208, 5), Error(207, 12), Error(8134, 30)));
        m = Ex(m, "cn");
        Assert.Equal(4, m.Editor.Text.CursorRow);
        m = Ex(m, "cnext");
        Assert.Equal(11, m.Editor.Text.CursorRow);
        m = Ex(m, "cp");
        Assert.Equal(4, m.Editor.Text.CursorRow);
        m = Ex(m, "cc 3");
        Assert.Equal(29, m.Editor.Text.CursorRow);
        // :cc alone is the current error again.
        m = Send(m, Key(ConsoleKey.Escape));
        m = Send(m, Key(ConsoleKey.UpArrow));
        m = Ex(m, "cc");
        Assert.Equal(29, m.Editor.Text.CursorRow);
    }

    [Fact]
    public void Cc_with_a_number_past_the_last_error_says_so()
    {
        var m = Ex(WithVim(AfterRun(Script(40), Error(208, 5))), "cc 4");
        Assert.Equal("No error 4; the run had 1.", m.Notice);
    }

    [Fact]
    public void The_vim_cursor_stays_inside_a_blank_line_in_normal_mode()
    {
        var m = WithVim(AfterRun("select 1\n   \nselect 3", Error(208, 2)));
        m = Ex(m, "cn");
        Assert.Equal(1, m.Editor.Text.CursorRow);
        Assert.InRange(m.Editor.Text.CursorCol, 0, 2);
    }

    [Fact]
    public void Copen_shows_the_messages_with_the_keys()
    {
        var m = Ex(WithVim(AfterRun(Script(40), Error(208, 5))), "copen");
        Assert.Equal(Pane.Results, m.Focus);
        Assert.Equal(ResultsTab.Messages, m.Results.Tab);
    }
}
