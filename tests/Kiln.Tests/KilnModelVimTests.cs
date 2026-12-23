using ConsoleForge.Core;

using Kiln.Connection;
using Kiln.Data.Execution;
using Kiln.Editor;
using Kiln.Keys;
using Kiln.Running;
using Kiln.Settings;
using Kiln.Tests.Views;

namespace Kiln.Tests;

public sealed class KilnModelVimTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "kiln-vim-tests-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    private KilnModel Vim(string text = "", string? path = null, bool on = true) =>
        (KilnModel.Start(new ConnectState(), EditorState.Open(path, text).WithVim(on)) with
        {
            Screen = Screen.Main,
            Info = new SessionInfo("srv", "master", 55),
            WorkingDirectory = _dir,
            HomeDirectory = _dir,
            SettingsPath = Path.Combine(_dir, "settings.json"),
        }).Relayout();

    private static KilnModel WithRun(KilnModel m) => m with
    {
        Run = new RunState { Id = 1, Handle = new RunHandle(), Script = "select 1", Started = default, Now = default },
        NextRunId = 2,
    };

    private static KilnModel Send(KilnModel m, IMsg msg) => (KilnModel)m.Update(msg).Model;

    private static (KilnModel Model, ICmd? Cmd) Step(KilnModel m, IMsg msg)
    {
        var (model, cmd) = m.Update(msg);
        return ((KilnModel)model, cmd);
    }

    private static KeyMsg Key(ConsoleKey key, char? c = null, bool ctrl = false) => new(key, c, false, false, ctrl);

    private static KeyMsg Esc => Key(ConsoleKey.Escape);

    private static KilnModel Keys(KilnModel m, string keys) =>
        keys.Aggregate(m, (acc, ch) => Send(acc, ch == '\n' ? Key(ConsoleKey.Enter, '\r') : Key(ConsoleKey.A, ch)));

    private static string Text(KilnModel m) => m.Editor.FullText;

    private static VimMode Mode(KilnModel m) => m.Editor.Vim!.Mode;

    // ── Text ownership ───────────────────────────────────────────────────────

    [Fact]
    public void Letters_are_commands_in_Normal_mode_and_text_in_Insert_mode()
    {
        var m = Keys(Vim("abc"), "zq");
        Assert.Equal("abc", Text(m));
        Assert.False(m.Editor.IsDirty);

        m = Keys(m, "ihi");
        Assert.Equal(VimMode.Insert, Mode(m));
        Assert.Equal("hiabc", Text(m));
        Assert.True(m.Editor.IsDirty);
    }

    [Fact]
    public void An_edit_bumps_the_version_and_schedules_a_highlight_but_a_motion_does_not()
    {
        var m = Vim("abc");
        var (moved, motion) = Step(m, Key(ConsoleKey.L, 'l'));
        Assert.Null(motion);
        Assert.Equal(m.Editor.Version, moved.Editor.Version);

        var (edited, cmd) = Step(moved, Key(ConsoleKey.X, 'x'));
        Assert.NotNull(cmd);
        Assert.Equal(m.Editor.Version + 1, edited.Editor.Version);
        Assert.Equal("ac", Text(edited));
        Assert.True(edited.Editor.IsDirty);
    }

    [Fact]
    public void Esc_leaves_Insert_mode_and_dd_then_u_restores_the_line()
    {
        var m = Keys(Vim("one\ntwo", "a.sql"), "ixy");
        m = Send(m, Esc);
        Assert.Equal(VimMode.Normal, Mode(m));
        Assert.Equal("xyone\ntwo", Text(m));

        m = Keys(m, "dd");
        Assert.Equal("two", Text(m));
        m = Keys(m, "u");
        Assert.Equal("xyone\ntwo", Text(m));
    }

    [Fact]
    public void Undoing_back_to_the_saved_text_clears_the_dirty_marker_and_redo_sets_it_again()
    {
        var m = Vim("one\ntwo", "a.sql");
        m = Keys(m, "dd");
        Assert.True(m.Editor.IsDirty);
        m = Keys(m, "u");
        Assert.Equal("one\ntwo", Text(m));
        Assert.False(m.Editor.IsDirty);

        m = Send(m, Key(ConsoleKey.R, 'r', ctrl: true));
        Assert.Equal("two", Text(m));
        Assert.True(m.Editor.IsDirty);
    }

    [Fact]
    public void A_save_in_flight_while_typing_keeps_the_buffer_dirty()
    {
        var m = Keys(Vim("a", "a.sql"), "x");
        var saved = m.Editor.Version;
        m = Keys(m, "ib");
        m = Send(m, new SavedMsg(Path.Combine(_dir, "a.sql"), saved));
        Assert.True(m.Editor.IsDirty);
    }

    [Fact]
    public void Edits_made_outside_Vim_reach_it_because_the_buffer_owns_the_text()
    {
        // Replace-all through the find bar changes Editor.Text; the next Vim key must see it.
        var m = Vim("foo foo");
        m = Send(m, Key(ConsoleKey.H, 'h', ctrl: true));
        m = Keys(m, "foo");
        m = Send(m, Key(ConsoleKey.Tab));
        m = Keys(m, "bar");
        m = Send(m, new ReplaceAllMsg());
        Assert.Equal("bar bar", Text(m));
        m = Send(m, Esc);
        m = Keys(m, "x");
        // The cursor was left past the end by the replacement; Normal mode settles it onto the last character.
        Assert.Equal("bar ba", Text(m));
    }

    [Fact]
    public void Opening_a_file_keeps_Vim_on_in_Normal_mode_and_keeps_the_registers()
    {
        var m = Keys(Vim("yank me\nx"), "yyj");
        m = Keys(m, "i");
        Assert.Equal(VimMode.Insert, Mode(m));
        var path = Path.Combine(_dir, "b.sql");
        m = m with { Overlay = new OpenFileOverlay(new TextInputState(path), _dir, Reading: path, InPlace: true) };
        m = Send(m, new FileReadMsg(path, "new text"));

        Assert.Equal("new text", Text(m));
        Assert.Equal(VimMode.Normal, Mode(m));
        Assert.Equal("yank me", m.Editor.Vim!.Register.Text.TrimEnd('\n'));
    }

    [Fact]
    public void Tab_in_Insert_mode_indents_with_spaces_and_Enter_keeps_the_indentation_in_one_undo_step()
    {
        var m = Keys(Vim(), "i");
        m = Send(m, Key(ConsoleKey.Tab));
        m = Keys(m, "a\nb");
        Assert.Equal("    a\n    b", Text(m));
        m = Send(m, Esc);
        m = Keys(m, "u");
        Assert.Equal("", Text(m));
    }

    [Fact]
    public void A_paste_is_typed_in_Insert_mode_and_ignored_in_Normal_mode()
    {
        var m = Send(Vim("x"), new PasteMsg("hello"));
        Assert.Equal("x", Text(m));

        m = Keys(m, "i");
        m = Send(m, new PasteMsg("hello"));
        Assert.Equal("hellox", Text(m));
        Assert.True(m.Editor.IsDirty);
    }

    [Fact]
    public void A_paste_into_the_colon_line_lands_in_the_line_not_the_text()
    {
        var m = Keys(Vim("x"), ":");
        m = Send(m, new PasteMsg("set"));
        Assert.Equal("set", m.Editor.Vim!.CommandLine);
        Assert.Equal("x", Text(m));
    }

    [Fact]
    public void A_yank_reaches_the_clipboard()
    {
        var (_, cmd) = Step(Keys(Vim("abc"), "y"), Key(ConsoleKey.Y, 'y'));
        Assert.NotNull(cmd);
    }

    [Fact]
    public void The_find_bar_still_works_and_its_matches_follow_Vim_edits()
    {
        var m = Vim("foo\nbar foo");
        // Ctrl+F pages in Normal mode; the bar opens from F3 or the palette.
        m = Send(m, new FindMsg());
        m = Keys(m, "foo");
        Assert.Equal(2, m.Find!.Matches.Count);
        m = Send(m, Esc);
        Assert.Null(m.Find);

        // The bar leaves a selection on the match; Normal mode drops it and works from the match start.
        m = Keys(m, "x");
        Assert.Equal("oo\nbar foo", Text(m));
        Assert.False(m.Editor.Text.HasSelection);
    }

    [Fact]
    public void Matches_are_found_again_after_a_Vim_edit_while_the_bar_stays_open()
    {
        var m = Vim("foo\nfoo");
        m = Send(m, Key(ConsoleKey.F, 'f', ctrl: true));
        m = Keys(m, "foo");
        // Vim keys do not reach the editor while the bar is open; an edit comes from the replace row.
        m = Send(m, new ReplaceMsg());
        m = Keys(m, "z");
        m = Send(m, new ReplaceOneMsg());
        Assert.Equal(m.Editor.Version, m.Find!.MatchedVersion);
    }

    // ── Keys that are Kiln's or Vim's ────────────────────────────────────────

    [Fact]
    public void Kilns_global_keys_work_in_every_Vim_mode()
    {
        var normal = Vim("select 1", "a.sql");
        // Not connected: F5 reaching the run code is what shows.
        Assert.Equal("Not connected.", Send(normal, Key(ConsoleKey.F5)).Notice);

        var insert = Keys(normal, "i");
        Assert.Equal("Not connected.", Send(insert, Key(ConsoleKey.F5)).Notice);
        Assert.Equal("Not connected.", Send(insert, Key(ConsoleKey.F8)).Notice);
        Assert.IsType<PaletteOverlay>(Send(insert, Key(ConsoleKey.P, 'p', ctrl: true)).Overlay);

        var (saving, cmd) = Step(Keys(normal, "x"), Key(ConsoleKey.S, 's', ctrl: true));
        Assert.NotNull(cmd);
        Assert.Null(saving.Overlay);

        Assert.Equal(Pane.Results, Send(normal, Key(ConsoleKey.F6)).Focus);
    }

    [Fact]
    public void Esc_cancels_a_running_query_only_when_Vim_is_idle_in_Normal_mode()
    {
        var running = WithRun(Vim("abc"));

        // Normal, nothing pending: Esc cancels.
        Assert.True(Send(running, Esc).Run!.Cancelling);

        // Insert: Esc is Vim's, back to Normal, and the query keeps running.
        var insert = Send(Keys(running, "i"), Esc);
        Assert.Equal(VimMode.Normal, Mode(insert));
        Assert.False(insert.Run!.Cancelling);
        // The next Esc then cancels.
        Assert.True(Send(insert, Esc).Run!.Cancelling);

        // Half a command: Esc drops it first.
        var pending = Send(Keys(running, "d"), Esc);
        Assert.Equal("", pending.Editor.Vim!.PendingKeys);
        Assert.False(pending.Run!.Cancelling);

        // The colon line and Visual mode too.
        Assert.False(Send(Keys(running, ":"), Esc).Run!.Cancelling);
        Assert.False(Send(Keys(running, "v"), Esc).Run!.Cancelling);
    }

    [Fact]
    public void Ctrl_C_cancels_a_running_query_in_any_Vim_mode()
    {
        var insert = Keys(WithRun(Vim("abc")), "i");
        Assert.True(Send(insert, Key(ConsoleKey.C, 'c', ctrl: true)).Run!.Cancelling);
    }

    [Fact]
    public void Esc_with_Vim_off_still_cancels_at_once()
    {
        Assert.True(Send(WithRun(Vim("abc", on: false)), Esc).Run!.Cancelling);
    }

    [Fact]
    public void Ctrl_Z_and_Ctrl_Y_are_unbound_with_Vim_on_and_Ctrl_R_is_redo_outside_Insert_mode()
    {
        var m = Keys(Vim("one\ntwo"), "dd");
        Assert.Equal("two", Text(m));
        Assert.Equal("two", Text(Send(m, Key(ConsoleKey.Z, 'z', ctrl: true))));

        m = Keys(m, "u");
        Assert.Equal("one\ntwo", Text(m));
        Assert.Equal("one\ntwo", Text(Send(m, Key(ConsoleKey.Y, 'y', ctrl: true))));

        // Ctrl+R redoes and does not open the replace bar.
        var redone = Send(m, Key(ConsoleKey.R, 'r', ctrl: true));
        Assert.Equal("two", Text(redone));
        Assert.Null(redone.Find);

        // Replace stays reachable with Ctrl+H, and in Insert mode with Ctrl+R too.
        Assert.True(Send(m, Key(ConsoleKey.H, 'h', ctrl: true)).Find!.Replacing);
        Assert.True(Send(Keys(m, "i"), Key(ConsoleKey.R, 'r', ctrl: true)).Find!.Replacing);
    }

    [Fact]
    public void Ctrl_Z_still_undoes_with_Vim_off()
    {
        var m = Send(Vim("one", on: false), Key(ConsoleKey.X, 'x'));
        m = Send(m, Key(ConsoleKey.Z, 'z', ctrl: true));
        Assert.Equal("one", Text(m));
    }

    // ── Indenting, paging and the editor's viewport ──────────────────────────

    private static string Lines(int n) => string.Join('\n', Enumerable.Range(1, n).Select(i => "row" + i));

    private static KilnModel Laid(KilnModel m) => Frame.Settle(m);

    [Fact]
    public void Vim_keeps_the_indent_on_Enter_o_and_O_and_Tab_types_four_spaces_without_Kilns_help()
    {
        var m = Keys(Vim("    foo"), "A\nbar");
        Assert.Equal("    foo\n    bar", Text(m));

        m = Keys(Send(m, Esc), "obaz");
        Assert.Equal("    foo\n    bar\n    baz", Text(m));

        // An indent left unused is taken away again, as Vim does.
        m = Send(Keys(Send(m, Esc), "o"), Esc);
        Assert.Equal("    foo\n    bar\n    baz\n", Text(m));
    }

    [Fact]
    public void The_editor_region_is_the_viewport_and_changes_with_the_find_bar()
    {
        var m = Laid(Vim(Lines(100)));
        Assert.Equal(m.Layout.EditorInnerRows, m.Editor.Viewport);
        Assert.Equal(m.Editor.Viewport, m.Editor.SyncedVim!.ViewportHeight);

        var withBar = Laid(Send(m, new FindMsg()));
        Assert.Equal(m.Editor.Viewport - 1, withBar.Editor.Viewport);
    }

    [Fact]
    public void Ctrl_D_and_Ctrl_U_page_by_half_the_editor_and_the_scroll_follows()
    {
        var m = Laid(Vim(Lines(100)));
        var half = m.Editor.Viewport / 2;
        var down = Send(m, Key(ConsoleKey.D, 'd', ctrl: true));
        Assert.Equal(half, down.Editor.Text.CursorRow);
        Assert.Equal(half, down.Editor.ScrollRow);
        Assert.Equal(half, down.Editor.Vim!.ScrollRow);

        var up = Send(down, Key(ConsoleKey.U, 'u', ctrl: true));
        Assert.Equal(0, up.Editor.Text.CursorRow);
        Assert.Equal(0, up.Editor.ScrollRow);
    }

    [Fact]
    public void PageDown_and_Ctrl_F_page_by_a_window_less_two_lines_in_Normal_mode()
    {
        var m = Laid(Vim(Lines(100)));
        var page = m.Editor.Viewport - 2;
        Assert.Equal(page, Send(m, Key(ConsoleKey.PageDown)).Editor.ScrollRow);
        Assert.Equal(page, Send(m, Key(ConsoleKey.F, 'f', ctrl: true)).Editor.ScrollRow);

        var forward = Send(m, Key(ConsoleKey.PageDown));
        Assert.Equal(0, Send(forward, Key(ConsoleKey.PageUp)).Editor.ScrollRow);
        Assert.Equal(0, Send(forward, Key(ConsoleKey.B, 'b', ctrl: true)).Editor.ScrollRow);
    }

    [Fact]
    public void Paging_works_in_Visual_mode_and_Ctrl_E_scrolls_a_line()
    {
        var m = Laid(Keys(Vim(Lines(100)), "v"));
        var paged = Send(m, Key(ConsoleKey.D, 'd', ctrl: true));
        Assert.Equal(VimMode.Visual, Mode(paged));
        Assert.True(paged.Editor.Text.CursorRow > 0);

        var scrolled = Send(Laid(Vim(Lines(100))), Key(ConsoleKey.E, 'e', ctrl: true));
        Assert.Equal(1, scrolled.Editor.ScrollRow);
    }

    [Fact]
    public void In_Normal_mode_Ctrl_F_and_Ctrl_E_are_Vims_and_find_and_run_stay_on_F3_F5_and_the_palette()
    {
        var m = Laid(Vim(Lines(100)));
        Assert.Null(Send(m, Key(ConsoleKey.F, 'f', ctrl: true)).Find);
        Assert.Null(Send(m, Key(ConsoleKey.E, 'e', ctrl: true)).Notice); // not "Not connected.": nothing ran

        Assert.NotNull(Send(m, Key(ConsoleKey.F3)).Find);
        Assert.Equal("Not connected.", Send(m, Key(ConsoleKey.F5)).Notice);
        Assert.Equal("Not connected.", Send(Keys(m, ":run"), Key(ConsoleKey.Enter, '\r')).Notice);

        var palette = Assert.IsType<PaletteOverlay>(Send(m, Key(ConsoleKey.P, 'p', ctrl: true)).Overlay).State;
        Assert.Contains(palette.Entries, e => e.Description == "find");
        Assert.Contains(palette.Entries, e => e.Description == "run script or selection");
    }

    [Fact]
    public void In_Insert_mode_and_with_Vim_off_Ctrl_F_and_Ctrl_E_are_Kilns_as_before()
    {
        var insert = Keys(Vim("select 1"), "i");
        Assert.NotNull(Send(insert, Key(ConsoleKey.F, 'f', ctrl: true)).Find);
        Assert.Equal("Not connected.", Send(insert, Key(ConsoleKey.E, 'e', ctrl: true)).Notice);

        var off = Vim("select 1", on: false);
        Assert.NotNull(Send(off, Key(ConsoleKey.F, 'f', ctrl: true)).Find);
        Assert.Equal("Not connected.", Send(off, Key(ConsoleKey.E, 'e', ctrl: true)).Notice);
    }

    [Fact]
    public void The_scroll_survives_turning_Vim_on_and_off()
    {
        var m = Laid(Vim(Lines(100), on: false));
        m = Laid(Send(Send(m, Key(ConsoleKey.PageDown)), Key(ConsoleKey.PageDown)));
        var scrolled = m.Editor.ScrollRow;
        Assert.True(scrolled > 0);

        var on = Send(m, new ToggleVimMsg());
        Assert.Equal(scrolled, on.Editor.ScrollRow);
        Assert.Equal(scrolled, on.Editor.SyncedVim!.ScrollRow);
        var paged = Send(on, Key(ConsoleKey.D, 'd', ctrl: true));
        Assert.True(paged.Editor.ScrollRow > scrolled);

        var off = Send(paged, new ToggleVimMsg());
        Assert.Equal(paged.Editor.ScrollRow, off.Editor.ScrollRow);
        // And the plain editor carries on from there.
        Assert.Equal(paged.Editor.ScrollRow, Send(off, Key(ConsoleKey.RightArrow)).Editor.ScrollRow);
    }

    [Fact]
    public void Only_the_vim_state_moves_the_window_in_Vim_mode()
    {
        // Ctrl+E scrolls without the cursor following until it must; a second owner running
        // ComputeScrollRow on top would pull the window straight back to the cursor.
        var m = Laid(Vim(Lines(100)));
        for (var i = 0; i < 3; i++) m = Send(m, Key(ConsoleKey.E, 'e', ctrl: true));
        Assert.Equal(3, m.Editor.ScrollRow);
        Assert.True(m.Editor.Text.CursorRow >= 3);
    }

    [Fact]
    public void The_view_scrolls_with_Ctrl_D_and_a_click_on_the_editor_focuses_it()
    {
        var m = Laid(Vim(Lines(100)));
        m = Laid(Send(m, Key(ConsoleKey.D, 'd', ctrl: true)));
        var screen = TextScreen.Draw(m.View(), m.Width, m.Height);
        Assert.Contains(screen, l => l.Contains($"row{m.Editor.ScrollRow + 1}") && l.TrimStart('│', ' ').StartsWith($"{m.Editor.ScrollRow + 1} "));

        var results = m with { Focus = Pane.Results };
        Assert.Equal(Pane.Editor, Send(results, new FocusRequestedMsg(Kiln.Views.KilnView.EditorKey)).Focus);
    }

    // ── Ex commands ──────────────────────────────────────────────────────────

    [Fact]
    public async Task W_writes_the_buffer_to_its_file()
    {
        var path = Path.Combine(_dir, "a.sql");
        Directory.CreateDirectory(_dir);
        var m = Keys(Vim("abc", path), "x");
        var (after, cmd) = Step(Keys(m, ":w"), Key(ConsoleKey.Enter, '\r'));
        Assert.NotNull(cmd);
        var saved = Assert.IsType<SavedMsg>(await cmd!());
        Assert.Equal("bc", File.ReadAllText(path));
        Assert.Equal(VimMode.Normal, Mode(after));

        Assert.False(Send(after, saved).Editor.IsDirty);
    }

    [Fact]
    public async Task W_bang_is_the_same_and_w_with_a_name_writes_there()
    {
        Directory.CreateDirectory(_dir);
        var m = Vim("abc", Path.Combine(_dir, "a.sql"));
        Assert.IsType<SavedMsg>(await Step(Keys(m, ":w!"), Key(ConsoleKey.Enter, '\r')).Cmd!());

        var (_, cmd) = Step(Keys(m, ":w other.sql"), Key(ConsoleKey.Enter, '\r'));
        var saved = Assert.IsType<SavedMsg>(await cmd!());
        Assert.Equal(Path.Combine(_dir, "other.sql"), saved.Path);
        Assert.Equal("abc", File.ReadAllText(saved.Path));
    }

    [Fact]
    public async Task W_with_a_name_refuses_a_file_that_is_there_and_w_bang_replaces_it()
    {
        Directory.CreateDirectory(_dir);
        var other = Path.Combine(_dir, "there.sql");
        File.WriteAllText(other, "precious");
        var m = Vim("abc", Path.Combine(_dir, "a.sql"));

        var (asked, cmd) = Step(Keys(m, ":w there.sql"), Key(ConsoleKey.Enter, '\r'));
        var refused = Send(asked, (await cmd!())!);
        Assert.Equal("precious", File.ReadAllText(other));
        Assert.Null(refused.Overlay);
        Assert.True(refused.NoticeIsError);
        Assert.Equal("there.sql exists (add ! to replace it)", refused.Notice);
        Assert.Equal(Path.Combine(_dir, "a.sql"), refused.Editor.Path);

        Assert.IsType<SavedMsg>(await Step(Keys(m, ":w! there.sql"), Key(ConsoleKey.Enter, '\r')).Cmd!());
        Assert.Equal("abc", File.ReadAllText(other));
    }

    [Fact]
    public async Task W_with_the_buffers_own_name_just_saves()
    {
        Directory.CreateDirectory(_dir);
        var path = Path.Combine(_dir, "a.sql");
        File.WriteAllText(path, "old");
        Assert.IsType<SavedMsg>(await Step(Keys(Vim("abc", path), ":w a.sql"), Key(ConsoleKey.Enter, '\r')).Cmd!());
        Assert.Equal("abc", File.ReadAllText(path));
    }

    [Fact]
    public void W_without_a_file_asks_where()
    {
        var (m, cmd) = Step(Keys(Vim("abc"), ":w"), Key(ConsoleKey.Enter, '\r'));
        Assert.IsType<SaveAsOverlay>(m.Overlay);
        Assert.NotNull(cmd); // the directory's listing, for the completion
    }

    [Fact]
    public async Task Q_quits_a_clean_buffer_asks_about_a_dirty_one_and_q_bang_discards()
    {
        var clean = Step(Keys(Vim("abc", "a.sql"), ":q"), Key(ConsoleKey.Enter, '\r'));
        Assert.IsType<QuitMsg>(await clean.Cmd!());

        var dirty = Keys(Vim("abc", "a.sql"), "x");
        var (asks, none) = Step(Keys(dirty, ":q"), Key(ConsoleKey.Enter, '\r'));
        var confirm = Assert.IsType<ConfirmUnsavedOverlay>(asks.Overlay);
        Assert.IsType<QuitAction>(confirm.Then);
        Assert.Null(none);

        var (forced, quit) = Step(Keys(dirty, ":q!"), Key(ConsoleKey.Enter, '\r'));
        Assert.Null(forced.Overlay);
        Assert.IsType<QuitMsg>(await quit!());
    }

    [Fact]
    public async Task Wq_saves_then_quits_and_x_is_the_same()
    {
        Directory.CreateDirectory(_dir);
        var path = Path.Combine(_dir, "a.sql");
        foreach (var command in new[] { ":wq", ":x" })
        {
            var dirty = Keys(Vim("abc", path), "x");
            var (saving, cmd) = Step(Keys(dirty, command), Key(ConsoleKey.Enter, '\r'));
            Assert.IsType<QuitAction>(saving.AfterSave);
            var saved = Assert.IsType<SavedMsg>(await cmd!());
            Assert.Equal("bc", File.ReadAllText(path));

            // Once the write lands, the quit follows.
            var (_, quit) = Step(saving, saved);
            Assert.IsType<QuitMsg>(await quit!());
        }
    }

    [Fact]
    public async Task X_on_a_clean_buffer_just_quits_and_on_one_without_a_file_asks_for_a_name()
    {
        var clean = Step(Keys(Vim("abc", "a.sql"), ":x"), Key(ConsoleKey.Enter, '\r'));
        Assert.IsType<QuitMsg>(await clean.Cmd!());

        var (asks, _) = Step(Keys(Send(Keys(Vim(), "ix"), Esc), ":wq"), Key(ConsoleKey.Enter, '\r'));
        var overlay = Assert.IsType<SaveAsOverlay>(asks.Overlay);
        Assert.IsType<QuitAction>(overlay.Then);
    }

    [Fact]
    public void E_opens_a_file_through_the_open_prompts_flow()
    {
        var m = Vim("abc");
        var (reading, cmd) = Step(Keys(m, ":e b.sql"), Key(ConsoleKey.Enter, '\r'));
        Assert.NotNull(cmd);
        var prompt = Assert.IsType<OpenFileOverlay>(reading.Overlay);
        Assert.Equal(Path.Combine(_dir, "b.sql"), prompt.Reading);

        var opened = Send(reading, new FileReadMsg(prompt.Reading!, "select 2"));
        Assert.Null(opened.Overlay);
        Assert.Equal("select 2", Text(opened));
        Assert.Equal(prompt.Reading, opened.Editor.Path);
        Assert.Equal(VimMode.Normal, Mode(opened));
    }

    [Fact]
    public void E_on_a_dirty_buffer_asks_and_e_bang_does_not()
    {
        var dirty = Keys(Vim("abc", "a.sql"), "x");
        var path = Path.Combine(_dir, "b.sql");

        var asked = Send(Send(Keys(dirty, ":e b.sql"), Key(ConsoleKey.Enter, '\r')), new FileReadMsg(path, "new"));
        var confirm = Assert.IsType<ConfirmUnsavedOverlay>(asked.Overlay);
        Assert.IsType<OpenFileAction>(confirm.Then);
        Assert.Equal("bc", Text(asked));

        var forced = Send(Send(Keys(dirty, ":e! b.sql"), Key(ConsoleKey.Enter, '\r')), new FileReadMsg(path, "new"));
        Assert.Null(forced.Overlay);
        Assert.Equal("new", Text(forced));
    }

    [Fact]
    public void E_bang_with_no_name_reloads_the_file_and_without_a_file_complains()
    {
        var m = Vim("abc", Path.Combine(_dir, "a.sql"));
        var (reloading, cmd) = Step(Keys(m, ":e!"), Key(ConsoleKey.Enter, '\r'));
        Assert.NotNull(cmd);
        Assert.Equal(Path.Combine(_dir, "a.sql"), Assert.IsType<OpenFileOverlay>(reloading.Overlay).Reading);

        var none = Send(Keys(Vim("abc"), ":e"), Key(ConsoleKey.Enter, '\r'));
        Assert.True(none.NoticeIsError);
        Assert.Null(none.Overlay);
    }

    [Fact]
    public void E_with_a_file_that_cannot_be_read_says_so_in_the_status_bar()
    {
        var (reading, _) = Step(Keys(Vim("abc"), ":e nope.sql"), Key(ConsoleKey.Enter, '\r'));
        var failed = Send(reading, new FileReadFailedMsg(Path.Combine(_dir, "nope.sql"), "Cannot read nope.sql"));
        Assert.True(failed.NoticeIsError);
        Assert.Equal("Cannot read nope.sql", failed.Notice);
    }

    [Fact]
    public void Run_runs_the_script_like_F5()
    {
        // Not connected, so the run code answers with its refusal: proof the command got there.
        var m = Send(Keys(Vim("select 1"), ":run"), Key(ConsoleKey.Enter, '\r'));
        Assert.Equal("Not connected.", m.Notice);
    }

    [Fact]
    public void An_unknown_ex_command_is_reported_and_leaves_the_text_alone()
    {
        var m = Send(Keys(Vim("abc"), ":foo bar"), Key(ConsoleKey.Enter, '\r'));
        Assert.Equal("Not an editor command: foo", m.Notice);
        Assert.True(m.NoticeIsError);
        Assert.Equal("abc", Text(m));
        Assert.Equal(VimMode.Normal, Mode(m));
    }

    [Fact]
    public void A_line_number_moves_the_cursor_and_is_not_reported_as_unknown()
    {
        var m = Send(Keys(Vim("a\nb\nc"), ":3"), Key(ConsoleKey.Enter, '\r'));
        Assert.Equal(2, m.Editor.Text.CursorRow);
        Assert.Null(m.Notice);
    }

    [Fact]
    public async Task Set_novim_turns_Vim_off_and_remembers_it()
    {
        var m = Vim("abc");
        var (off, cmd) = Step(Keys(m, ":set novim"), Key(ConsoleKey.Enter, '\r'));
        Assert.Null(off.Editor.Vim);
        Assert.IsType<SettingsSavedMsg>(await cmd!());
        Assert.False(new SettingsStore(m.SettingsPath).Load(out _).Vim);

        var bad = Send(Keys(m, ":set wrap"), Key(ConsoleKey.Enter, '\r'));
        Assert.Equal("Unknown option: wrap", bad.Notice);
    }

    // ── The clipboard setting ────────────────────────────────────────────────

    [Fact]
    public void Yanks_and_deletes_reach_the_clipboard_by_default_and_not_once_it_is_off()
    {
        var on = Vim("abc\ndef");
        Assert.NotNull(Step(Keys(on, "y"), Key(ConsoleKey.Y, 'y')).Cmd);
        Assert.NotNull(Step(Keys(on, "v"), Key(ConsoleKey.Y, 'y')).Cmd);

        var off = Send(Keys(on, ":set noclipboard"), Key(ConsoleKey.Enter, '\r'));
        Assert.False(off.Editor.VimClipboard);
        // The yank lands in the register and nowhere else: no clipboard command.
        var (yanked, yankCmd) = Step(Keys(off, "y"), Key(ConsoleKey.Y, 'y'));
        Assert.Null(yankCmd);
        Assert.Equal("abc", yanked.Editor.Vim!.Register.Text.TrimEnd('\n'));
        Assert.Null(Step(Keys(off, "v"), Key(ConsoleKey.Y, 'y')).Cmd);
        // Editing still reschedules the highlight, which is a different command.
        Assert.NotNull(Step(off, Key(ConsoleKey.X, 'x')).Cmd);
    }

    [Theory]
    [InlineData(":set noclipboard", false)]
    [InlineData(":set clipboard=", false)]
    [InlineData(":set clipboard=unnamedplus", true)]
    [InlineData(":set clipboard=unnamed", true)]
    public async Task Set_clipboard_turns_the_mirror_on_or_off_and_remembers_it(string line, bool expected)
    {
        var start = Vim("abc");
        // Start from the other state so the command has something to do.
        start = start with { Editor = start.Editor.WithVimClipboard(!expected) };
        var (after, cmd) = Step(Keys(start, line), Key(ConsoleKey.Enter, '\r'));
        Assert.Equal(expected, after.Editor.VimClipboard);
        Assert.Equal(expected, after.Editor.Vim!.SyncClipboard);
        Assert.Equal(expected ? "Vim clipboard on" : "Vim clipboard off", after.Notice);
        Assert.IsType<SettingsSavedMsg>(await cmd!());
        Assert.Equal(expected, new SettingsStore(start.SettingsPath).Load(out _).VimClipboard);
    }

    [Fact]
    public void Set_clipboard_with_another_value_is_refused()
    {
        var m = Send(Keys(Vim("abc"), ":set clipboard=primary"), Key(ConsoleKey.Enter, '\r'));
        Assert.True(m.NoticeIsError);
        Assert.Contains("primary", m.Notice);
        Assert.True(m.Editor.VimClipboard);
    }

    [Fact]
    public async Task The_palette_toggles_the_clipboard_and_it_keeps_the_other_settings()
    {
        var m = Vim("abc");
        var entries = Assert.IsType<PaletteOverlay>(Send(m, Key(ConsoleKey.P, 'p', ctrl: true)).Overlay).State;
        Assert.Contains(entries.Entries, e => e.Description == "toggle Vim clipboard");

        var (closed, pick) = Step(m with { Overlay = new PaletteOverlay(entries.WithQuery("clipboard")) }, Key(ConsoleKey.Enter, '\r'));
        var (off, save) = Step(closed, await pick!());
        Assert.False(off.Editor.VimClipboard);
        await save!();
        var stored = new SettingsStore(m.SettingsPath).Load(out _);
        Assert.False(stored.VimClipboard);

        var (on, saveOn) = Step(off, new ToggleVimClipboardMsg());
        Assert.True(on.Editor.VimClipboard);
        await saveOn!();
        Assert.True(new SettingsStore(m.SettingsPath).Load(out _).VimClipboard);
    }

    [Fact]
    public async Task Toggling_the_clipboard_does_not_write_a_vim_flag_that_was_for_this_run_only()
    {
        // Launched with --vim over a file that says vim is off: the file keeps saying so.
        var m = Vim("abc") with { StoredSettings = new KilnSettings { Vim = false } };
        var (_, cmd) = Step(m, new ToggleVimClipboardMsg());
        await cmd!();
        var stored = new SettingsStore(m.SettingsPath).Load(out _);
        Assert.False(stored.Vim);
        Assert.False(stored.VimClipboard);

        // And turning Vim off keeps the clipboard choice.
        var (_, off) = Step(Vim("abc") with { StoredSettings = new KilnSettings { VimClipboard = false } }, new ToggleVimMsg());
        await off!();
        Assert.False(new SettingsStore(m.SettingsPath).Load(out _).VimClipboard);
    }

    [Fact]
    public void The_choice_outlives_turning_Vim_off_and_on_and_opening_another_file()
    {
        var m = Send(Keys(Vim("abc"), ":set noclipboard"), Key(ConsoleKey.Enter, '\r'));
        m = Send(Send(m, new ToggleVimMsg()), new ToggleVimMsg());
        Assert.False(m.Editor.Vim!.SyncClipboard);

        var path = Path.Combine(_dir, "b.sql");
        m = m with { Overlay = new OpenFileOverlay(new TextInputState(path), _dir, Reading: path) };
        m = Send(m, new FileReadMsg(path, "other"));
        Assert.False(m.Editor.VimClipboard);
        Assert.False(m.Editor.Vim!.SyncClipboard);
        Assert.Null(Step(Keys(m, "y"), Key(ConsoleKey.Y, 'y')).Cmd);
    }

    // ── The toggle ───────────────────────────────────────────────────────────

    [Fact]
    public async Task The_palette_command_flips_Vim_and_writes_the_setting()
    {
        var m = Vim("abc", on: false);
        var palette = Send(m, Key(ConsoleKey.P, 'p', ctrl: true));
        var entries = Assert.IsType<PaletteOverlay>(palette.Overlay).State;
        Assert.Contains(entries.Entries, e => e.Description == "toggle Vim mode");

        var (closed, pick) = Step(palette with { Overlay = new PaletteOverlay(entries.WithQuery("vim")) }, Key(ConsoleKey.Enter, '\r'));
        var (on, save) = Step(closed, await pick!());
        Assert.NotNull(on.Editor.Vim);
        Assert.Equal("Vim mode on", on.Notice);
        Assert.IsType<SettingsSavedMsg>(await save!());
        Assert.True(new SettingsStore(m.SettingsPath).Load(out _).Vim);

        var (off, saveOff) = Step(on, new ToggleVimMsg());
        Assert.Null(off.Editor.Vim);
        await saveOff!();
        Assert.False(new SettingsStore(m.SettingsPath).Load(out _).Vim);
    }

    [Fact]
    public async Task A_settings_file_that_cannot_be_written_is_reported()
    {
        Directory.CreateDirectory(_dir);
        var blocker = Path.Combine(_dir, "file");
        File.WriteAllText(blocker, "x");
        var m = Vim("abc", on: false) with { SettingsPath = Path.Combine(blocker, "settings.json") };

        var (_, cmd) = Step(m, new ToggleVimMsg());
        var failed = Assert.IsType<SettingsSaveFailedMsg>(await cmd!());
        Assert.True(Send(m, failed).NoticeIsError);
    }

    [Fact]
    public void Turning_Vim_on_mid_line_starts_in_Normal_mode_over_the_same_text()
    {
        var m = Vim("select 1", on: false);
        m = Keys(m, "x");
        m = Send(m, new ToggleVimMsg());
        Assert.Equal(VimMode.Normal, Mode(m));
        Assert.Equal("xselect 1", Text(m));
        Assert.Equal(m.Editor.Version, Send(m, Key(ConsoleKey.L, 'l')).Editor.Version);
    }

    [Fact]
    public void The_help_bar_tells_each_mode_what_it_can_do()
    {
        static string[] Help(KilnModel m) => [.. KilnKeys.Help(m.KeyContext).Select(b => b.HelpDescription)];

        var m = Vim("abc");
        Assert.Contains("insert", Help(m));
        Assert.Contains("command", Help(m));
        Assert.Contains("normal", Help(Keys(m, "i")));
        Assert.Contains("yank", Help(Keys(m, "v")));
        Assert.DoesNotContain("insert", Help(Vim("abc", on: false)));
    }
}
