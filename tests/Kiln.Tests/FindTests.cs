using ConsoleForge.Core;

using Kiln.Data.Execution;
using Kiln.Editor;
using Kiln.Tests.Views;
using Kiln.Keys;

namespace Kiln.Tests;

public class FindTests
{
    private static KilnModel InMain(string text = "", string? path = null) =>
        (KilnModel.Start(new Connection.ConnectState(), EditorState.Open(path, text)) with
        {
            Screen = Screen.Main,
            Info = new SessionInfo("srv", "master", 55),
            Width = 80,
            Height = 24,
        }).Relayout();

    private static KilnModel Send(KilnModel m, IMsg msg) => (KilnModel)m.Update(msg).Model;

    private static (KilnModel Model, ICmd? Cmd) Step(KilnModel m, IMsg msg)
    {
        var (model, cmd) = m.Update(msg);
        return ((KilnModel)model, cmd);
    }

    private static KeyMsg Key(ConsoleKey key, char? c = null, bool ctrl = false, bool shift = false, bool alt = false) => new(key, c, shift, alt, ctrl);

    private static KilnModel Type(KilnModel m, string text) =>
        text.Aggregate(m, (acc, ch) => Send(acc, ch == '\n' ? Key(ConsoleKey.Enter, '\r') : Key(ConsoleKey.A, ch)));

    private static KilnModel CtrlF(KilnModel m) => Send(m, Key(ConsoleKey.F, 'f', ctrl: true));
    private static KilnModel Enter(KilnModel m, bool shift = false) => Send(m, Key(ConsoleKey.Enter, '\r', shift: shift));
    private static KilnModel Searching(KilnModel m, string query) => Type(CtrlF(m), query);
    private static string Selected(KilnModel m) => m.Editor.Text.SelectedText;
    private static string Count(KilnModel m) => m.Find!.Summary(m.Editor.Text);

    private const string Script = "select a from t\nwhere a = 1\n  and A > 0\nselect a, b from u";

    // ── Opening and searching ────────────────────────────────────────────────

    [Fact]
    public void Ctrl_F_opens_the_bar_below_the_editor_and_takes_a_row_from_it()
    {
        // The editor's room is what layout reports for it, so each step is a frame.
        var m = Frame.Settle(InMain(Script));
        var before = m.Editor.Viewport;
        Assert.Equal(m.Layout.EditorInnerRows, before);
        var open = Frame.Settle(CtrlF(m));
        Assert.NotNull(open.Find);
        Assert.Equal(before - 1, open.Editor.Viewport);
        Assert.Equal(before, Frame.Settle(CloseFind(open)).Editor.Viewport);
        Assert.Equal(before - 2, Frame.Settle(Send(open, Key(ConsoleKey.H, 'h', ctrl: true))).Editor.Viewport); // replace row
    }

    private static KilnModel CloseFind(KilnModel m) => Send(m, Key(ConsoleKey.Escape));

    [Fact]
    public void Typing_a_query_selects_the_first_match_from_the_cursor_and_counts_them()
    {
        var m = Searching(InMain(Script), "a");
        // the buffer must not have been typed into
        Assert.Equal(Script, m.Editor.FullText);
        Assert.Equal("a", Selected(m));
        Assert.Equal((0, 7), m.Editor.Text.SelectionStart);
        Assert.Equal(8, m.Editor.Text.CursorCol);
        Assert.Equal("1 of 5", Count(m)); // case-insensitive, so the A of "and A" counts
    }

    [Fact]
    public void Refining_the_query_keeps_the_current_match_in_place()
    {
        var m = Searching(InMain(Script), "wh");
        Assert.Equal((1, 0), (m.Editor.Text.SelectionStart.Row, m.Editor.Text.SelectionStart.Col));
        m = Type(m, "ere");
        Assert.Equal("where", Selected(m));
        Assert.Equal("1 of 1", Count(m));
        m = Type(m, "x");
        Assert.Equal("no matches", Count(m));
    }

    [Fact]
    public void Enter_and_Shift_Enter_step_forward_and_back_and_wrap()
    {
        var m = Searching(InMain("a\nb\na\nb a"), "a"); // matches at 0:0 2:0 3:2
        Assert.Equal("1 of 3", Count(m));
        m = Enter(m);
        Assert.Equal((2, 0), (m.Editor.Text.SelectionStart.Row, m.Editor.Text.SelectionStart.Col));
        m = Enter(m);
        Assert.Equal("3 of 3", Count(m));
        Assert.False(m.Find!.Wrapped);
        m = Enter(m);
        Assert.Equal("1 of 3", Count(m));
        Assert.True(m.Find!.Wrapped);

        m = Enter(m, shift: true);
        Assert.Equal("3 of 3", Count(m));
        Assert.True(m.Find!.Wrapped);
        m = Enter(m, shift: true);
        Assert.Equal("2 of 3", Count(m));
        Assert.False(m.Find!.Wrapped);
    }

    [Fact]
    public void F3_and_Shift_F3_step_too_and_F3_with_the_bar_closed_reopens_the_last_search()
    {
        var m = Searching(InMain("x y x y x"), "x");
        m = Send(m, Key(ConsoleKey.F3));
        Assert.Equal("2 of 3", Count(m));
        m = Send(m, Key(ConsoleKey.F3, shift: true));
        Assert.Equal("1 of 3", Count(m));

        var closed = CloseFind(m);
        Assert.Null(closed.Find);
        var again = Send(closed, Key(ConsoleKey.F3));
        Assert.NotNull(again.Find);
        Assert.Equal("x", again.Find!.Query.Value);
        Assert.Equal("2 of 3", Count(again)); // from the selected match on to the next
    }

    [Fact]
    public void Match_case_and_whole_word_toggle_with_alt_c_and_alt_w()
    {
        var m = Searching(InMain("select Select selection"), "select");
        Assert.Equal("1 of 3", Count(m));
        m = Send(m, Key(ConsoleKey.C, 'c', alt: true));
        Assert.True(m.Find!.Options.MatchCase);
        Assert.Equal("1 of 2", Count(m));
        m = Send(m, Key(ConsoleKey.W, 'w', alt: true));
        Assert.Equal("1 of 1", Count(m));
        m = Send(m, Key(ConsoleKey.C, 'c', alt: true));
        Assert.Equal("1 of 2", Count(m));
        // the buffer was not typed into by the Alt chords
        Assert.Equal("select Select selection", m.Editor.FullText);
    }

    [Fact]
    public void Esc_closes_the_bar_and_leaves_the_selection_on_the_current_match()
    {
        var m = Enter(Searching(InMain("a b a"), "a"));
        var closed = CloseFind(m);
        Assert.Null(closed.Find);
        Assert.Equal("a", Selected(closed));
        Assert.Equal((0, 5), (closed.Editor.Text.CursorRow, closed.Editor.Text.CursorCol));
        Assert.Equal(("a", true), (closed.LastSearch.Query, closed.LastSearch.Options.MatchCase == false));
    }

    [Fact]
    public void Reopening_seeds_the_query_from_a_one_line_selection_else_the_last_search()
    {
        var m = InMain("hello world");
        m = m with { Editor = m.Editor.With(m.Editor.Text with { CursorCol = 5, SelectionAnchor = (0, 0) }, out _) };
        Assert.Equal("hello", CtrlF(m).Find!.Query.Value);

        var again = CtrlF(CloseFind(Searching(InMain("hello world"), "wor")));
        Assert.Equal("wor", again.Find!.Query.Value);
        Assert.Equal("1 of 1", Count(again));
    }

    [Fact]
    public void Scrolls_the_match_into_view()
    {
        var text = string.Join('\n', Enumerable.Range(0, 100).Select(i => i == 90 ? "needle" : "hay"));
        var m = Searching(InMain(text), "needle");
        Assert.InRange(90, m.Editor.ScrollRow, m.Editor.ScrollRow + m.Editor.Viewport - 1);
    }

    [Fact]
    public void Editor_keys_go_to_the_bar_while_it_is_open_but_commands_still_work()
    {
        var m = Searching(InMain(Script), "wh");
        // Left/Right move in the query, not in the editor.
        var left = Send(m, Key(ConsoleKey.LeftArrow));
        Assert.Equal(m.Editor.Text, left.Editor.Text);
        Assert.Equal(1, left.Find!.Query.Cursor);
        // Ctrl+S reaches the global keymap.
        var (_, save) = Step(Searching(InMain("x", "/tmp/a.sql"), "x"), Key(ConsoleKey.S, 's', ctrl: true));
        Assert.NotNull(save);
        // Tab does not indent.
        Assert.Equal(Script, Send(m, Key(ConsoleKey.Tab)).Editor.FullText);
        // Backspace deletes from the query.
        Assert.Equal("w", Send(m, Key(ConsoleKey.Backspace, '\b')).Find!.Query.Value);
    }

    [Fact]
    public void Ctrl_C_and_Ctrl_X_work_on_the_query_not_the_selected_match()
    {
        var m = Send(Searching(InMain("abc abc"), "abc"), Key(ConsoleKey.Home, shift: true)); // selects the query text
        var (copied, copy) = Step(m, Key(ConsoleKey.C, 'c', ctrl: true));
        Assert.NotNull(copy);
        var (cut, cutCmd) = Step(m, Key(ConsoleKey.X, 'x', ctrl: true));
        Assert.Equal("abc abc", cut.Editor.FullText);
        Assert.NotNull(cutCmd);
        Assert.Equal("", cut.Find!.Query.Value);
        Assert.Equal("abc abc", copied.Editor.FullText);
    }

    [Fact]
    public void Pasting_goes_into_the_query_without_line_breaks()
    {
        var m = Send(CtrlF(InMain("foobar")), new PasteMsg("foo\nbar"));
        Assert.Equal("foobar", m.Find!.Query.Value);
        Assert.Equal("1 of 1", Count(m));
    }

    [Fact]
    public void A_maximized_results_pane_makes_way_for_the_bar()
    {
        var m = InMain("a") with { Maximized = Pane.Results, Focus = Pane.Results };
        var open = CtrlF(m.Relayout());
        Assert.Null(open.Maximized);
        Assert.Equal(Pane.Editor, open.Focus);
    }

    [Fact]
    public void Opening_another_file_closes_the_bar()
    {
        var m = Searching(InMain("a", "/w/a.sql"), "a");
        var opened = Send(m, new FileReadMsg("/w/b.sql", "b"));
        Assert.Null(opened.Overlay);
        Assert.Equal("a", opened.Editor.FullText); // no prompt was open, so a stray reply changes nothing
        var replaced = Send(Send(Send(Send(m, Key(ConsoleKey.Escape)), Key(ConsoleKey.N, 'n', ctrl: true)), Key(ConsoleKey.F, 'f', ctrl: true)), Key(ConsoleKey.Escape));
        Assert.Null(replaced.Find);

        var withBar = Send(Searching(InMain("a", "/w/a.sql"), "a"), Key(ConsoleKey.N, 'n', ctrl: true));
        Assert.Null(withBar.Find);
        Assert.Equal("", withBar.Editor.FullText);
        Assert.Equal(withBar.Layout.EditorInnerRows - withBar.TabGapRows, Frame.Settle(withBar).Editor.Viewport);
    }

    // ── Replacing ────────────────────────────────────────────────────────────

    private static KilnModel Replacing(string text, string query, string with)
    {
        var m = Type(Send(Searching(InMain(text), query), Key(ConsoleKey.H, 'h', ctrl: true)), with);
        return m;
    }

    [Fact]
    public void Ctrl_H_and_Ctrl_R_open_the_replace_row_and_Tab_switches_fields()
    {
        var m = Send(Searching(InMain("a"), "a"), Key(ConsoleKey.H, 'h', ctrl: true));
        Assert.True(m.Find!.Replacing);
        Assert.Equal(FindField.Replace, m.Find.Field);
        m = Type(m, "zz");
        Assert.Equal("zz", m.Find!.Replacement.Value);
        Assert.Equal("a", m.Find.Query.Value);
        m = Send(m, Key(ConsoleKey.Tab));
        Assert.Equal(FindField.Find, m.Find!.Field);

        var r = Send(CtrlF(InMain("a")), Key(ConsoleKey.R, 'r', ctrl: true));
        Assert.True(r.Find!.Replacing);
    }

    [Fact]
    public void Enter_in_the_replace_field_replaces_the_current_match_and_moves_on()
    {
        var m = Replacing("cat dog cat", "cat", "bird");
        m = Enter(m);
        Assert.Equal("bird dog cat", m.Editor.FullText);
        Assert.Equal("cat", Selected(m)); // on to the next one
        Assert.Equal((0, 12), (m.Editor.Text.CursorRow, m.Editor.Text.CursorCol));
        m = Enter(m);
        Assert.Equal("bird dog bird", m.Editor.FullText);
        Assert.Equal("no matches", Count(m));
        Assert.True(m.Editor.IsDirty);
    }

    [Fact]
    public void Replace_does_not_loop_when_the_replacement_contains_the_query()
    {
        var m = Replacing("a a", "a", "aa");
        m = Enter(m);
        Assert.Equal("aa a", m.Editor.FullText);
        Assert.Equal((0, 3), (m.Editor.Text.SelectionStart.Row, m.Editor.Text.SelectionStart.Col)); // the second a, not the new one
    }

    [Fact]
    public void Replace_wraps_round_to_matches_before_the_cursor()
    {
        var m = Replacing("x y x", "x", "z");
        m = Enter(Enter(m)); // x -> z, then the last x -> z
        Assert.Equal("z y z", m.Editor.FullText);
    }

    [Fact]
    public void Replace_all_changes_every_match_and_is_one_undo_step()
    {
        var m = Replacing("foo bar\nFoo foo\n\nlast foo", "foo", "X");
        m = Send(m, Key(ConsoleKey.A, 'a', alt: true));
        Assert.Equal("X bar\nX X\n\nlast X", m.Editor.FullText);
        Assert.Equal("Replaced 4 occurrences.", m.Notice);
        Assert.True(m.Editor.IsDirty);

        // One Ctrl+Z, with the bar still open, brings everything back.
        var undone = Send(m, Key(ConsoleKey.Z, 'z', ctrl: true));
        Assert.Equal("foo bar\nFoo foo\n\nlast foo", undone.Editor.FullText);
        Assert.False(undone.Editor.IsDirty); // back at the saved text
        Assert.False(undone.Editor.CanUndo);
        Assert.Equal("4 found", Count(undone)); // the bar's matches follow the undo; the selection is the replaced span, not one match

        var redone = Send(undone, Key(ConsoleKey.Y, 'y', ctrl: true));
        Assert.Equal("X bar\nX X\n\nlast X", redone.Editor.FullText);
    }

    [Fact]
    public void Replace_all_with_nothing_removes_the_matches_and_a_single_match_is_singular()
    {
        var m = Send(Replacing("a-b-c", "-", ""), Key(ConsoleKey.A, 'a', alt: true));
        Assert.Equal("abc", m.Editor.FullText);
        var one = Send(Replacing("a-b", "-", "+"), Key(ConsoleKey.A, 'a', alt: true));
        Assert.Equal("Replaced 1 occurrence.", one.Notice);
    }

    [Fact]
    public void Replace_all_schedules_a_highlight_and_with_no_matches_does_nothing()
    {
        var (m, cmd) = Step(Replacing("a a", "a", "b"), Key(ConsoleKey.A, 'a', alt: true));
        Assert.NotNull(cmd);
        Assert.Equal("b b", m.Editor.FullText);

        var none = Replacing("a a", "q", "b");
        var after = Send(none, Key(ConsoleKey.A, 'a', alt: true));
        Assert.Equal("a a", after.Editor.FullText);
        Assert.False(after.Editor.IsDirty);
    }

    [Fact]
    public void Replace_all_refuses_when_the_match_list_was_cut()
    {
        var text = string.Join('\n', Enumerable.Range(0, 60).Select(_ => new string('a', 1000)));
        var m = Replacing(text, "a", "b");
        Assert.True(m.Find!.Truncated);
        Assert.Equal("1 of 50000+", Count(m));
        var after = Send(m, Key(ConsoleKey.A, 'a', alt: true));
        Assert.Equal(text, after.Editor.FullText);
        Assert.True(after.NoticeIsError);
    }

    [Fact]
    public void Palette_lists_the_find_commands()
    {
        var entries = Assert.IsType<PaletteOverlay>(Send(InMain(), new OpenPaletteMsg()).Overlay).State.Entries;
        Assert.Contains(entries, e => e.Key == "ctrl+f" && e.Description == "find");
        Assert.Contains(entries, e => e.Key == "ctrl+h" && e.Description == "replace");
        Assert.Contains(entries, e => e.Key == "F3" && e.Description == "find next");
        Assert.DoesNotContain(entries, e => e.Description == "replace all"); // only while the replace row is open

        var open = Send(Send(InMain("a"), new ReplaceMsg()), new OpenPaletteMsg());
        var inBar = Assert.IsType<PaletteOverlay>(open.Overlay).State.Entries;
        Assert.Contains(inBar, e => e.Key == "alt+a" && e.Description == "replace all");
        Assert.Contains(inBar, e => e.Key == "alt+c" && e.Description == "match case");
    }

    [Fact]
    public void The_help_bar_lists_the_bars_keys_while_it_is_open()
    {
        var help = KilnKeys.Help(InMain().KeyContext with { Finding = true });
        Assert.Contains(help, b => b.HelpDescription == "next");
        Assert.Contains(help, b => b.HelpDescription == "close");
        Assert.DoesNotContain(help, b => b.HelpDescription == "all");
        Assert.Contains(KilnKeys.Help(InMain().KeyContext with { Finding = true, Replacing = true }), b => b.HelpDescription == "all");
    }

    [Fact]
    public void Edits_made_while_the_bar_is_open_refresh_its_matches()
    {
        var m = Enter(Replacing("a a", "a", "b")); // replaces the first
        Assert.Equal("b a", m.Editor.FullText);
        Assert.Equal(m.Editor.Version, m.Find!.MatchedVersion);
        Assert.Single(m.Find.Matches);
        var undone = Send(m, Key(ConsoleKey.Z, 'z', ctrl: true));
        Assert.Equal("a a", undone.Editor.FullText);
        Assert.Equal(2, undone.Find!.Matches.Count);
        Assert.Equal(undone.Editor.Version, undone.Find.MatchedVersion);
    }
}
