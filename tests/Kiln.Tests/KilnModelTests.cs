using ConsoleForge.Core;

using Kiln.Connection;
using Kiln.Data.Connections;
using Kiln.Data.Execution;
using Kiln.Editor;
using Kiln.Tests.Views;
using Kiln.Keys;
using Kiln.Results;
using Kiln.Running;

namespace Kiln.Tests;

public class KilnModelTests
{
    private static readonly ColumnInfo[] OneColumn = [new(0, "n", "int", 4, 10, 0, false)];
    private static readonly DateTimeOffset T0 = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);

    private static KilnModel InMain(string text = "", string? path = null) =>
        (KilnModel.Start(new ConnectState(), EditorState.Open(path, text)) with
        {
            Screen = Screen.Main,
            Info = new SessionInfo("srv", "master", 55),
        }).Relayout();

    private static KilnModel WithRun(KilnModel m) => m with
    {
        Run = new RunState { Id = 1, Handle = new RunHandle(), Script = "select 1", Started = T0, Now = T0 },
        NextRunId = 2,
    };

    private static KilnModel Send(KilnModel m, IMsg msg) => (KilnModel)m.Update(msg).Model;

    private static (KilnModel Model, ICmd? Cmd) Step(KilnModel m, IMsg msg)
    {
        var (model, cmd) = m.Update(msg);
        return ((KilnModel)model, cmd);
    }

    private static KeyMsg Key(ConsoleKey key, char? c = null, bool ctrl = false, bool shift = false) => new(key, c, shift, false, ctrl);

    private static KilnModel Type(KilnModel m, string text) =>
        text.Aggregate(m, (acc, ch) => Send(acc, ch == '\n' ? Key(ConsoleKey.Enter, '\r') : Key(ConsoleKey.A, ch)));

    private static KilnModel Event(KilnModel m, QueryEvent e) => Send(m, new QueryEventMsg(m.Run!.Id, e));

    // ── Dirty tracking ───────────────────────────────────────────────────────

    [Fact]
    public void A_fresh_or_just_opened_buffer_is_clean_and_typing_makes_it_dirty()
    {
        var m = InMain("select 1", "a.sql");
        Assert.False(m.Editor.IsDirty);
        m = Type(m, "x");
        Assert.True(m.Editor.IsDirty);
    }

    [Fact]
    public void Moving_the_cursor_is_not_an_edit()
    {
        var m = Send(InMain("select 1"), Key(ConsoleKey.RightArrow));
        Assert.False(m.Editor.IsDirty);
        Assert.Equal(1, m.Editor.Text.CursorCol);
    }

    [Fact]
    public void Saving_clears_the_marker_but_not_for_edits_made_while_saving()
    {
        var m = Type(InMain("", "a.sql"), "ab");
        var saved = m.Editor.Version;
        m = Type(m, "c"); // typed while the write was in flight
        m = Send(m, new SavedMsg("/tmp/a.sql", saved));
        Assert.True(m.Editor.IsDirty);
        m = Send(m, new SavedMsg("/tmp/a.sql", m.Editor.Version));
        Assert.False(m.Editor.IsDirty);
        Assert.Equal("/tmp/a.sql", m.Editor.Path);
    }

    [Fact]
    public void Save_without_a_path_asks_for_one_and_with_a_path_writes()
    {
        var (asks, cmd) = Step(Type(InMain(), "x"), Key(ConsoleKey.S, 's', ctrl: true));
        Assert.IsType<SaveAsOverlay>(asks.Overlay);
        Assert.NotNull(cmd); // the directory's listing, for the completion

        var (writes, write) = Step(Type(InMain("", "a.sql"), "x"), Key(ConsoleKey.S, 's', ctrl: true));
        Assert.Null(writes.Overlay);
        Assert.NotNull(write);
    }

    [Fact]
    public void Save_as_prompt_takes_a_path_and_escape_closes_it()
    {
        var m = Send(Type(InMain(), "x"), Key(ConsoleKey.S, 's', ctrl: true));
        m = Type(m, "q.sql");
        Assert.Equal("q.sql", ((SaveAsOverlay)m.Overlay!).Path.Value);
        var (done, cmd) = Step(m, Key(ConsoleKey.Enter, '\r'));
        Assert.Null(done.Overlay);
        Assert.NotNull(cmd);
        Assert.Null(Send(m, Key(ConsoleKey.Escape)).Overlay);
    }

    [Fact]
    public void Crlf_files_are_saved_with_crlf()
    {
        var e = EditorState.Open("a.sql", "a\r\nb\r\n");
        Assert.Equal("a\r\nb\r\n", e.FileText);
        Assert.Equal("a\nb\n", e.FullText);
    }

    [Fact]
    public void Quit_asks_when_dirty_and_goes_when_clean()
    {
        var (clean, quit) = Step(InMain("x", "a.sql"), Key(ConsoleKey.Q, 'q', ctrl: true));
        Assert.Null(clean.Overlay);
        Assert.NotNull(quit);

        var (dirty, none) = Step(Type(InMain("", "a.sql"), "x"), Key(ConsoleKey.Q, 'q', ctrl: true));
        Assert.IsType<ConfirmUnsavedOverlay>(dirty.Overlay);
        Assert.Null(none);

        Assert.Null(Send(dirty, Key(ConsoleKey.C, 'c')).Overlay);
        var (_, discard) = Step(dirty, Key(ConsoleKey.D, 'd'));
        Assert.NotNull(discard);
        var (saving, save) = Step(dirty, Key(ConsoleKey.S, 's'));
        Assert.IsType<QuitAction>(saving.AfterSave);
        Assert.NotNull(save);
    }

    // ── Highlighting ─────────────────────────────────────────────────────────

    [Fact]
    public void Edits_schedule_a_highlight_and_cursor_moves_do_not()
    {
        var (_, edit) = Step(InMain(), Key(ConsoleKey.A, 'a'));
        Assert.NotNull(edit);
        var (_, move) = Step(InMain("abc"), Key(ConsoleKey.RightArrow));
        Assert.Null(move);
    }

    [Fact]
    public void Highlight_replies_are_kept_and_an_older_one_does_not_replace_a_newer()
    {
        var m = InMain("select 1");
        var newer = Highlighting.Compute("select 1");
        m = Send(m, new HighlightedMsg(5, newer));
        m = Send(m, new HighlightedMsg(3, []));
        Assert.Same(newer, m.Editor.Highlight);
    }

    [Fact]
    public void Diagnostics_for_an_older_version_are_dropped()
    {
        var m = Type(InMain(), "x");
        m = Send(m, new DiagnosticsMsg(m.Editor.Version - 1, [new Kiln.Data.Scripting.ScriptError(1, 1, 0, "bad")]));
        Assert.Empty(m.Editor.Errors);
        m = Send(m, new DiagnosticsMsg(m.Editor.Version, [new Kiln.Data.Scripting.ScriptError(1, 1, 0, "bad")]));
        Assert.Single(m.Editor.Errors);
        Assert.Contains(1, m.Editor.ErrorLines);
    }

    // ── What a run would execute ─────────────────────────────────────────────

    [Fact]
    public void Running_the_script_without_a_selection_takes_the_whole_buffer()
    {
        var p = InMain("select 1;\nselect 2;").PlanScript();
        Assert.Equal("select 1;\nselect 2;", p.Script);
        Assert.Equal((1, 2), (p.StartLine, p.LastLine));
    }

    [Fact]
    public void Running_with_a_selection_takes_only_the_selection_and_its_line()
    {
        var m = InMain("select 1;\nselect 2;\nselect 3;");
        m = m with { Editor = m.Editor.With(new ConsoleForge.Core.TextAreaState(m.Editor.Text.Lines, 2, 8, 0, (1, 0)), out _) };
        var p = m.PlanScript();
        Assert.Equal("select 2;\nselect 3", p.Script);
        Assert.Equal((2, 3), (p.StartLine, p.LastLine));
    }

    [Theory]
    [InlineData(0, 0, "select 1")]
    [InlineData(1, 3, "select 2")]
    [InlineData(2, 9, "select 3")]
    public void Running_the_statement_picks_the_one_under_the_cursor(int row, int col, string expected)
    {
        var m = InMain("select 1;\nselect 2;\nselect 3;");
        m = m with { Editor = m.Editor.With(new ConsoleForge.Core.TextAreaState(m.Editor.Text.Lines, row, col), out _) };
        var p = m.PlanStatement()!.Value;
        Assert.Equal(expected, p.Script.TrimEnd(';'));
        Assert.Equal(row + 1, p.StartLine);
    }

    [Fact]
    public void A_multi_line_statement_covers_all_its_lines()
    {
        var m = InMain("select 1\nfrom t\nwhere x = 1;\n\nselect 2;");
        var p = m.PlanStatement()!.Value;
        Assert.Equal((1, 3), (p.StartLine, p.LastLine));
    }

    [Fact]
    public void Running_when_not_connected_says_so_and_starts_nothing()
    {
        var m = Send(InMain("select 1"), Key(ConsoleKey.F5));
        Assert.Null(m.Run);
        Assert.Equal("Not connected.", m.Notice);
    }

    // ── Run state ────────────────────────────────────────────────────────────

    [Fact]
    public void Elapsed_time_follows_the_clock_after_the_run_starts()
    {
        var m = WithRun(InMain()) with { Run = WithRun(InMain()).Run! with { Started = null, Now = default } };
        m = Send(m, new RunStartedMsg(1, T0));
        m = Send(m, new ClockMsg(T0.AddSeconds(3)));
        Assert.Equal(TimeSpan.FromSeconds(3), m.Run!.Elapsed);
    }

    [Fact]
    public void Events_of_another_run_are_ignored()
    {
        var m = WithRun(InMain());
        var after = Send(m, new QueryEventMsg(99, new InfoMessage { BatchIndex = 0, Message = "stale" }));
        Assert.Empty(after.Results.Log);
        Assert.Same(m.Run, after.Run);
    }

    [Fact]
    public void A_run_streams_in_then_finishes_and_leaves_a_summary()
    {
        var m = WithRun(InMain());
        m = Event(m, new ResultSetStarted(0, 0, OneColumn));
        m = Event(m, new RowsReceived(0, 0, [new object?[] { 1 }, new object?[] { 2 }]));
        Assert.NotNull(m.Run);
        Assert.Equal(2, m.Results.CurrentSet!.Rows.Count);

        m = Event(m, new ResultSetCompleted(0, 0, 2));
        m = Event(m, new RecordsAffected(0, 2));
        m = Event(m, new QueryCompleted(TimeSpan.FromMilliseconds(120), 0));
        Assert.Equal(new RunSummary(TimeSpan.FromMilliseconds(120), 2, 0, false), m.Last);
        Assert.NotNull(m.Run); // still subscribed until the stream itself ends

        m = Send(m, new RunFinishedMsg(1, "tempdb"));
        Assert.Null(m.Run);
        Assert.Equal("tempdb", m.Info!.Database);
        Assert.Equal(ResultsTab.Results, m.Results.Tab);
    }

    [Fact]
    public void Messages_only_run_switches_to_the_messages_tab()
    {
        var m = WithRun(InMain());
        m = Event(m, new InfoMessage { BatchIndex = 0, Message = "hi" });
        m = Event(m, new QueryCompleted(TimeSpan.Zero, 0));
        Assert.Equal(ResultsTab.Messages, m.Results.Tab);
    }

    [Fact]
    public async Task Cancel_marks_the_run_cancelling_and_its_command_cancels_the_handle()
    {
        var m = WithRun(InMain());
        var (cancelling, cmd) = Step(m, Key(ConsoleKey.Escape));
        Assert.True(cancelling.Run!.Cancelling);
        Assert.NotNull(cmd);
        Assert.False(m.Run!.Handle.IsCancelled);
        await cmd!();
        Assert.True(m.Run.Handle.IsCancelled);

        // A second press while cancelling does nothing more.
        Assert.Null(Step(cancelling, Key(ConsoleKey.Escape)).Cmd);

        var done = Event(cancelling, new QueryCancelled(TimeSpan.FromSeconds(2)));
        Assert.True(done.Last!.Cancelled);
        Assert.Equal(ResultsTab.Messages, done.Results.Tab);
        Assert.Null(Send(done, new RunFinishedMsg(1, "master")).Run);
    }

    [Fact]
    public void Ctrl_c_cancels_while_running_and_copies_when_idle()
    {
        var running = WithRun(InMain());
        Assert.True(Send(running, Key(ConsoleKey.C, 'c', ctrl: true)).Run!.Cancelling);

        var idle = InMain("select 1");
        idle = Send(idle, new SelectAllMsg());
        var (_, copy) = Step(idle, Key(ConsoleKey.C, 'c', ctrl: true));
        Assert.NotNull(copy);
    }

    [Fact]
    public void A_run_that_cannot_start_is_reported_as_an_error_message()
    {
        var m = WithRun(InMain());
        m = Send(m, new RunFailedMsg(1, "A query is already running on this session."));
        Assert.Equal(ResultsTab.Messages, m.Results.Tab);
        Assert.Equal("A query is already running on this session.", m.Last!.Failure);
        Assert.Equal(1, m.Results.ErrorCount);
    }

    [Fact]
    public void Gutter_marks_the_running_lines_until_the_text_changes()
    {
        var m = WithRun(InMain("a\nb\nc"));
        m = m with { Editor = m.Editor with { RunLines = (2, 3) } };
        Assert.Equal((2, 3), m.Editor.RunLines);
        Assert.Null(Send(m, new RunFinishedMsg(1, "master")).Editor.RunLines);
        Assert.Null(Type(m, "x").Editor.RunLines);
    }

    // ── Panes, focus and the results grid ────────────────────────────────────

    [Fact]
    public void Focus_toggles_and_maximizing_applies_to_the_focused_pane()
    {
        var m = InMain();
        Assert.Equal(Pane.Editor, m.Focus);
        var maximized = Send(m, Key(ConsoleKey.F9, ctrl: true));
        Assert.Equal(Pane.Editor, maximized.Maximized);
        Assert.Equal(0, maximized.Layout.ResultsRows);
        Assert.Equal(m.Height - PaneLayout.BottomRows, maximized.Layout.EditorRows);

        // Moving to the hidden pane restores the split.
        var switched = Send(maximized, Key(ConsoleKey.F6));
        Assert.Equal(Pane.Results, switched.Focus);
        Assert.Null(switched.Maximized);

        var results = Send(switched, Key(ConsoleKey.F9, ctrl: true));
        Assert.Equal(0, results.Layout.EditorRows);
        Assert.Null(Send(results, Key(ConsoleKey.F9, ctrl: true)).Maximized);
    }

    [Fact]
    public void Tab_leaves_the_results_pane_but_indents_in_the_editor()
    {
        var typed = Send(InMain(), Key(ConsoleKey.Tab, '\t'));
        Assert.Equal(Pane.Editor, typed.Focus);
        Assert.Equal(EditorState.TabWidth, typed.Editor.Text.CursorCol);

        var back = Send(InMain() with { Focus = Pane.Results }, Key(ConsoleKey.Tab, '\t'));
        Assert.Equal(Pane.Editor, back.Focus);
    }

    [Fact]
    public void Resizing_recomputes_every_viewport()
    {
        var m = Send(InMain(), new WindowResizeMsg(120, 50));
        Assert.Equal(m.Layout.EditorInnerRows, Frame.Settle(m).Editor.Viewport);
        Assert.Equal(m.Layout.LogRows, m.Results.LogScroll.ViewportHeight);
    }

    // ── Grid viewport from the table's region ────────────────────────────────

    private static RegionChangedMsg GridRegion(int height, int width = 80) =>
        new(Kiln.Views.ResultGrid.Key, new ConsoleForge.Layout.Region(0, 2, width, height));

    private static KilnModel WithRows(KilnModel m, int sets, int rows)
    {
        m = WithRun(m) with { Focus = Pane.Results };
        for (var s = 0; s < sets; s++)
        {
            m = Event(m, new ResultSetStarted(s, 0, OneColumn));
            m = Event(m, new RowsReceived(s, 0, [.. Enumerable.Range(0, rows).Select(i => new object?[] { i })]));
        }
        return m;
    }

    [Fact]
    public void A_frame_gives_the_grid_in_the_tabs_body_its_visible_rows_and_PageDown_pages_by_them()
    {
        var m = Frame.Settle(WithRows(InMain(), 1, 200));
        // Results pane less its border, the tab bar and the table's header row (the set strip is in the border).
        var visible = m.Layout.ResultsRows - PaneLayout.BorderRows - PaneLayout.TabBarRows - 1;
        var grid = m.Results.CurrentSet!.Grid;
        Assert.True(visible > 1);
        Assert.Equal(visible, grid.ViewportHeight);

        var paged = Send(m, Key(ConsoleKey.PageDown)).Results.CurrentSet!.Grid;
        Assert.Equal(visible, paged.SelectedIndex - grid.SelectedIndex);
        Assert.InRange(paged.SelectedIndex - paged.ScrollOffset, 0, visible - 1);

        // Splitting differently is a new region, and the grid follows it.
        var taller = Frame.Settle(Send(m, new ResizeSplitMsg(-4)));
        Assert.Equal(visible + 4, taller.Results.CurrentSet!.Grid.ViewportHeight);
    }

    [Fact]
    public void Window_size_alone_does_not_set_the_grid_viewport()
    {
        var m = WithRows(InMain(), 1, 50);
        var before = m.Results.CurrentSet!.Grid.ViewportHeight;
        var resized = Send(m, new WindowResizeMsg(120, 60));
        Assert.Equal(before, resized.Results.CurrentSet!.Grid.ViewportHeight);
    }

    [Fact]
    public void The_grid_region_less_its_header_row_is_the_viewport()
    {
        var m = Send(WithRows(InMain(), 1, 50), GridRegion(12, 70));
        var grid = m.Results.CurrentSet!.Grid;
        Assert.Equal(11, grid.ViewportHeight);
        Assert.Equal(70, grid.ViewportWidth);
        Assert.Equal(11, m.Results.Viewport);
    }

    [Fact]
    public void A_grid_with_no_region_yet_starts_from_a_default_so_paging_still_moves()
    {
        var m = WithRows(InMain(), 1, 50);
        Assert.Equal(ResultsState.DefaultGridRows, m.Results.CurrentSet!.Grid.ViewportHeight);
        var paged = Send(m, Key(ConsoleKey.PageDown));
        Assert.True(paged.Results.CurrentSet!.Grid.SelectedIndex > 0);
    }

    [Fact]
    public void The_viewport_survives_switching_result_sets_and_reaches_sets_that_start_later()
    {
        var m = Send(WithRows(InMain(), 2, 50), GridRegion(15));
        m = Send(m, Key(ConsoleKey.Oem6, ']'));
        Assert.Equal(1, m.Results.Current);
        Assert.Equal(14, m.Results.CurrentSet!.Grid.ViewportHeight);

        m = Event(m, new ResultSetStarted(2, 0, OneColumn));
        Assert.Equal(14, m.Results.Sets[2].Grid.ViewportHeight);

        // A new run keeps the size too: the region only comes again if the table moves.
        m = Send(m, GridRegion(9));
        Assert.Equal(8, m.Results.ForNewRun().Viewport);
    }

    [Fact]
    public void PageDown_and_PageUp_page_by_the_height_the_table_reported()
    {
        var m = Send(WithRows(InMain(), 1, 200), GridRegion(12)); // 11 data rows
        m = Send(m, Key(ConsoleKey.PageDown));
        var grid = m.Results.CurrentSet!.Grid;
        Assert.Equal(11, grid.SelectedIndex); // a page is the data rows the table shows
        Assert.InRange(grid.SelectedIndex - grid.ScrollOffset, 0, 10);

        m = Send(m, Key(ConsoleKey.PageDown));
        Assert.Equal(22, m.Results.CurrentSet!.Grid.SelectedIndex);
        m = Send(m, Key(ConsoleKey.PageUp));
        Assert.Equal(11, m.Results.CurrentSet!.Grid.SelectedIndex);
    }

    [Fact]
    public void A_new_region_after_a_resize_or_maximize_changes_the_page_and_keeps_the_row_in_view()
    {
        var m = Send(WithRows(InMain(), 1, 200), GridRegion(12));
        m = Send(m, Key(ConsoleKey.PageDown));

        var taller = Send(m, GridRegion(25)); // maximized
        Assert.Equal(24, taller.Results.CurrentSet!.Grid.ViewportHeight);
        taller = Send(taller, Key(ConsoleKey.PageDown));
        Assert.Equal(11 + 24, taller.Results.CurrentSet!.Grid.SelectedIndex);

        var shorter = Send(taller, GridRegion(5)); // split dragged up
        var grid = shorter.Results.CurrentSet!.Grid;
        Assert.Equal(4, grid.ViewportHeight);
        Assert.InRange(grid.SelectedIndex - grid.ScrollOffset, 0, 3);
    }

    [Fact]
    public void An_empty_set_a_missing_set_and_a_zero_height_region_are_harmless()
    {
        var empty = Send(WithRows(InMain(), 1, 0), GridRegion(12));
        Assert.Equal(11, empty.Results.CurrentSet!.Grid.ViewportHeight);
        Assert.Equal(0, Send(empty, Key(ConsoleKey.PageDown)).Results.CurrentSet!.Grid.SelectedIndex);

        var none = Send(InMain() with { Focus = Pane.Results }, GridRegion(12));
        Assert.Null(none.Results.CurrentSet);
        Assert.Equal(11, none.Results.Viewport);

        var flat = Send(WithRows(InMain(), 1, 50), GridRegion(0));
        Assert.Equal(0, flat.Results.CurrentSet!.Grid.ViewportHeight);
        Assert.Equal(0, Send(flat, GridRegion(1)).Results.CurrentSet!.Grid.ViewportHeight);
    }

    [Fact]
    public void Another_widgets_region_is_not_the_grid()
    {
        var m = WithRows(InMain(), 1, 50);
        var other = Send(m, new RegionChangedMsg("something-else", new ConsoleForge.Layout.Region(0, 0, 10, 4)));
        Assert.Equal(m.Results.Viewport, other.Results.Viewport);
    }

    [Fact]
    public void Clicking_the_grid_focuses_the_results_pane_but_not_behind_an_overlay()
    {
        var m = InMain();
        Assert.Equal(Pane.Results, Send(m, new FocusRequestedMsg(Kiln.Views.ResultGrid.Key)).Focus);
        Assert.Equal(Pane.Editor, Send(m, new FocusRequestedMsg("other")).Focus);
    }

    [Fact]
    public void Arrow_keys_move_the_grid_cursor_and_scroll_it_into_view()
    {
        var m = WithRun(InMain()) with { Focus = Pane.Results };
        m = Event(m, new ResultSetStarted(0, 0, OneColumn));
        m = Event(m, new RowsReceived(0, 0, [.. Enumerable.Range(0, 200).Select(i => new object?[] { i })]));
        for (var i = 0; i < 100; i++) m = Send(m, Key(ConsoleKey.DownArrow));

        var grid = m.Results.CurrentSet!.Grid;
        Assert.Equal(100, grid.SelectedIndex);
        Assert.InRange(grid.SelectedIndex - grid.ScrollOffset, 0, grid.ViewportHeight - 1);
    }

    [Fact]
    public void Result_set_keys_switch_sets_and_the_tab_key_swaps_tabs()
    {
        var m = WithRun(InMain()) with { Focus = Pane.Results };
        m = Event(m, new ResultSetStarted(0, 0, OneColumn));
        m = Event(m, new ResultSetStarted(0, 1, OneColumn));
        m = Send(m, Key(ConsoleKey.Oem6, ']'));
        Assert.Equal(1, m.Results.Current);
        m = Send(m, Key(ConsoleKey.Oem4, '['));
        Assert.Equal(0, m.Results.Current);
        m = Send(m, Key(ConsoleKey.F7));
        Assert.Equal(ResultsTab.Messages, m.Results.Tab);
    }

    [Fact]
    public void Brackets_type_in_the_editor()
    {
        var m = Send(InMain(), Key(ConsoleKey.Oem4, '['));
        Assert.Equal("[", m.Editor.Text.CurrentLine);
    }

    // ── Keys ─────────────────────────────────────────────────────────────────

    [Fact]
    public void Palette_lists_what_the_keymap_does_and_runs_the_choice()
    {
        var m = Send(InMain(), Key(ConsoleKey.P, 'p', ctrl: true));
        var palette = Assert.IsType<PaletteOverlay>(m.Overlay).State;
        Assert.Contains(palette.Entries, e => e.Description == "run script or selection" && e.Key == "F5");

        var (closed, cmd) = Step(m with { Overlay = new PaletteOverlay(palette.WithQuery("quit")) }, Key(ConsoleKey.Enter, '\r'));
        Assert.Null(closed.Overlay);
        Assert.NotNull(cmd);
    }

    [Fact]
    public void Help_shows_cancel_only_while_running()
    {
        Assert.DoesNotContain(KilnKeys.Help(new KeyContext(Pane.Editor, false, false, false)), b => b.HelpDescription == "cancel");
        Assert.Contains(KilnKeys.Help(new KeyContext(Pane.Editor, true, false, false)), b => b.HelpDescription == "cancel");
    }

    // ── Connecting ───────────────────────────────────────────────────────────

    private static readonly ConnectionProfile Sql = new("dev", "localhost", UserName: "sa");

    [Fact]
    public void Choosing_a_sql_profile_asks_for_the_password_then_connects()
    {
        var m = KilnModel.Start(ConnectState.Choose([Sql]), new EditorState());
        m = Send(m, Key(ConsoleKey.Enter, '\r'));
        Assert.Equal(ConnectPhase.Password, m.Connect.Phase);

        m = Type(m, "hunter2");
        Assert.Equal("hunter2", m.Connect.Password.Value);
        var (connecting, cmd) = Step(m, Key(ConsoleKey.Enter, '\r'));
        Assert.Equal(ConnectPhase.Connecting, connecting.Connect.Phase);
        Assert.NotNull(cmd);
        Assert.DoesNotContain("hunter2", connecting.Connect.Target!.ToString());
    }

    [Fact]
    public void A_target_that_needs_no_password_connects_at_startup()
    {
        var target = ConnectionTarget.FromConnectionString("Server=x;Integrated Security=true");
        var m = KilnModel.Start(ConnectState.For(target, []), new EditorState());
        Assert.Equal(ConnectPhase.Connecting, m.Connect.Phase);
        Assert.NotNull(m.Init());
    }

    [Fact]
    public void A_failed_attempt_shows_the_error_and_retry_asks_for_the_password_again()
    {
        var target = ConnectionTarget.FromProfile(Sql);
        var m = KilnModel.Start(ConnectState.For(target, []), new EditorState());
        m = Type(m, "wrong");
        m = Send(m, Key(ConsoleKey.Enter, '\r'));
        m = Send(m, new ConnectFailedMsg(m.Connect.Attempt, "Login failed for user 'sa'."));
        Assert.Equal(ConnectPhase.Failed, m.Connect.Phase);
        Assert.Equal("Login failed for user 'sa'.", m.Connect.Error);
        Assert.Equal("", m.Connect.Password.Value);

        m = Send(m, Key(ConsoleKey.Enter, '\r'));
        Assert.Equal(ConnectPhase.Password, m.Connect.Phase);
    }

    [Fact]
    public void Escape_abandons_an_attempt_and_its_late_failure_is_ignored()
    {
        var target = ConnectionTarget.FromConnectionString("Server=x;Integrated Security=true");
        var m = KilnModel.Start(ConnectState.For(target, []), new EditorState());
        var attempt = m.Connect.Attempt;
        m = Send(m, Key(ConsoleKey.Escape));
        Assert.Equal("Cancelled.", m.Connect.Error);
        m = Send(m, new ConnectFailedMsg(attempt, "late"));
        Assert.Equal("Cancelled.", m.Connect.Error);
    }

    [Fact]
    public void The_file_is_highlighted_from_launch_even_while_the_connect_screen_is_up()
    {
        var m = KilnModel.Start(ConnectState.Choose([]), EditorState.Open("a.sql", "select 1"));
        Assert.Equal(Screen.Connect, m.Screen);
        Assert.NotNull(m.Update(new HighlightDueMsg(0)).Cmd);
        var lines = Highlighting.Compute("select 1");
        Assert.Same(lines, Send(m, new HighlightedMsg(0, lines)).Editor.Highlight);
    }

    [Fact]
    public void Connecting_without_any_profile_shows_how_to_name_a_server()
    {
        var m = KilnModel.Start(ConnectState.Choose([]), new EditorState());
        Assert.Equal(Screen.Connect, m.Screen);
        Assert.Null(m.Init());
    }

    // ── Undo and redo ────────────────────────────────────────────────────────

    private static KeyMsg CtrlZ => Key(ConsoleKey.Z, 'z', ctrl: true);
    private static KeyMsg CtrlY => Key(ConsoleKey.Y, 'y', ctrl: true);

    [Fact]
    public void A_buffer_loaded_from_a_file_starts_with_no_history()
    {
        var m = InMain("select 1", "a.sql");
        Assert.False(m.Editor.CanUndo);
        Assert.False(m.Editor.Text.CanUndo);
        Assert.Equal("select 1", Send(m, CtrlZ).Editor.FullText);
    }

    [Fact]
    public void Ctrl_z_takes_back_typing_and_ctrl_y_brings_it_back()
    {
        var m = Type(InMain("select 1", "a.sql"), "xyz");
        Assert.Equal("xyzselect 1", m.Editor.FullText);

        m = Send(m, CtrlZ);
        Assert.Equal("select 1", m.Editor.FullText);
        Assert.Equal((0, 0), (m.Editor.Text.CursorRow, m.Editor.Text.CursorCol));

        m = Send(m, CtrlY);
        Assert.Equal("xyzselect 1", m.Editor.FullText);
        m = Send(Send(m, CtrlZ), Key(ConsoleKey.Z, 'Z', ctrl: true, shift: true));
        Assert.Equal("xyzselect 1", m.Editor.FullText);
    }

    [Fact]
    public void Undo_asks_for_a_new_highlight_because_the_text_changed()
    {
        var m = Type(InMain("select 1"), "x");
        var (undone, cmd) = Step(m, CtrlZ);
        Assert.NotNull(cmd);
        Assert.True(undone.Editor.Version > m.Editor.Version);
    }

    [Fact]
    public void Undo_back_to_the_loaded_text_is_clean_and_redo_is_dirty_again()
    {
        var m = Type(InMain("select 1", "a.sql"), "x");
        Assert.True(m.Editor.IsDirty);
        m = Send(m, CtrlZ);
        Assert.False(m.Editor.IsDirty);
        m = Send(m, CtrlY);
        Assert.True(m.Editor.IsDirty);
    }

    [Fact]
    public void Undo_back_to_the_saved_text_is_clean_but_further_back_is_dirty()
    {
        var m = Type(InMain("", "a.sql"), "ab");
        m = Send(m, new SavedMsg("/tmp/a.sql", m.Editor.Version));
        Assert.False(m.Editor.IsDirty);

        // Enter ends the typing run, so it is a step of its own.
        m = Type(m, "\n");
        Assert.True(m.Editor.IsDirty);
        m = Send(m, CtrlZ);
        Assert.Equal("ab", m.Editor.FullText);
        Assert.False(m.Editor.IsDirty);

        m = Send(m, CtrlZ);
        Assert.Equal("", m.Editor.FullText);
        Assert.True(m.Editor.IsDirty);
        Assert.False(Send(m, CtrlY).Editor.IsDirty);
    }

    [Fact]
    public void Typing_a_character_and_deleting_it_again_stays_dirty_without_undo()
    {
        var m = Type(InMain("ab", "a.sql"), "c");
        m = Send(m, Key(ConsoleKey.Backspace));
        Assert.Equal("ab", m.Editor.FullText);
        Assert.True(m.Editor.IsDirty);
    }

    [Fact]
    public void A_new_buffer_undone_to_empty_is_clean()
    {
        var m = Send(Type(InMain(""), "abc"), CtrlZ);
        Assert.Equal("", m.Editor.FullText);
        Assert.False(m.Editor.IsDirty);
    }

    [Fact]
    public void Undo_after_an_edit_made_during_a_save_stays_dirty()
    {
        var m = Type(InMain("", "a.sql"), "ab");
        var saving = m.Editor.Version;
        m = Type(m, "\n");
        m = Send(m, new SavedMsg("/tmp/a.sql", saving)); // what was written is no longer in hand
        m = Send(m, CtrlZ);
        Assert.Equal("ab", m.Editor.FullText);
        Assert.True(m.Editor.IsDirty);
    }

    [Fact]
    public void Moving_the_cursor_by_pages_or_to_a_line_keeps_the_history()
    {
        var m = Type(InMain(string.Join('\n', Enumerable.Range(0, 50)), "a.sql"), "x");
        m = Send(m, Key(ConsoleKey.PageDown));
        m = Send(m, Key(ConsoleKey.End, ctrl: true));
        m = Send(m, new GoToLineMsg(3));
        Assert.True(m.Editor.CanUndo);
        m = Send(m, CtrlZ);
        Assert.StartsWith("0\n1", m.Editor.FullText);
        Assert.False(m.Editor.IsDirty);
    }

    [Fact]
    public void Enter_with_indentation_is_one_undo_step()
    {
        var m = InMain("    select 1", "a.sql");
        m = Send(m, Key(ConsoleKey.End, ctrl: true));
        m = Send(m, Key(ConsoleKey.Enter, '\r'));
        Assert.Equal("    select 1\n    ", m.Editor.FullText);
        Assert.Equal("    select 1", Send(m, CtrlZ).Editor.FullText);
    }

    [Fact]
    public void Undo_is_a_key_binding_that_shows_only_when_there_is_something_to_undo()
    {
        var idle = new KeyContext(Pane.Editor, false, false, false);
        Assert.DoesNotContain(KilnKeys.Help(idle), b => b.HelpDescription == "undo");
        Assert.Contains(KilnKeys.Help(idle with { CanUndo = true }), b => b.HelpDescription == "undo");

        var map = KilnKeys.For(idle with { CanUndo = true, CanRedo = true });
        Assert.IsType<UndoMsg>(map.Handle(CtrlZ));
        Assert.IsType<RedoMsg>(map.Handle(CtrlY));
        Assert.IsType<RedoMsg>(map.Handle(Key(ConsoleKey.Z, 'Z', ctrl: true, shift: true)));
        Assert.Null(KilnKeys.For(idle with { Focus = Pane.Results, CanUndo = true }).Handle(CtrlZ));
    }

    [Fact]
    public void The_palette_lists_undo_and_redo_once_there_is_history()
    {
        var m = Send(Send(Type(InMain("x"), "y"), CtrlZ), new OpenPaletteMsg());
        var entries = Assert.IsType<PaletteOverlay>(m.Overlay).State.Entries;
        Assert.Contains(entries, e => e.Key == "ctrl+y" && e.Description == "redo");
        Assert.DoesNotContain(entries, e => e.Description == "undo"); // nothing left to undo
        m = Send(Send(Type(InMain("x"), "y"), new OpenPaletteMsg()), Key(ConsoleKey.Escape));
        m = Send(m, new OpenPaletteMsg());
        Assert.Contains(((PaletteOverlay)m.Overlay!).State.Entries, e => e.Key == "ctrl+z" && e.Description == "undo");
    }
}
