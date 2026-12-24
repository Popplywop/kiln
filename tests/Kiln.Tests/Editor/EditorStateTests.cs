using ConsoleForge.Core;

using Kiln.Editor;

namespace Kiln.Tests.Editor;

public class EditorStateTests
{
    private static KeyMsg Char(char c) => new(ConsoleKey.A, c);

    private static EditorState Press(EditorState e, KeyMsg key) => e.HandleKey(key, out _);

    [Fact]
    public void Enter_keeps_the_indentation_of_the_line()
    {
        var e = EditorState.Open(null, "    select 1");
        e = e.With(new TextAreaState(e.Text.Lines, 0, 12), out _);
        e = Press(e, new KeyMsg(ConsoleKey.Enter, '\r'));
        Assert.Equal(["    select 1", "    "], e.Text.Lines);
        Assert.Equal((1, 4), (e.Text.CursorRow, e.Text.CursorCol));
    }

    [Fact]
    public void Tab_inserts_spaces()
    {
        var e = Press(new EditorState(), new KeyMsg(ConsoleKey.Tab, '\t'));
        Assert.Equal(new string(' ', EditorState.TabWidth), e.Text.CurrentLine);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Backspace_takes_back_what_tab_typed(bool vim)
    {
        var e = EditorState.Open(null, "a").WithVim(vim);
        KeyMsg[] keys = [new(ConsoleKey.Tab, '\t'), new(ConsoleKey.Tab, '\t'), new(ConsoleKey.Backspace, null)];
        if (vim)
        {
            var v = e.SyncedVim!.HandleKey(Char('i')).State;
            foreach (var key in keys) v = v.HandleKey(key).State;
            Assert.Equal("    a", v.Text.CurrentLine);
            Assert.Equal("a", v.HandleKey(keys[^1]).State.Text.CurrentLine);
            return;
        }
        foreach (var key in keys) e = Press(e, key);
        Assert.Equal("    a", e.Text.CurrentLine);
        Assert.Equal("a", Press(e, keys[^1]).Text.CurrentLine);
    }

    [Fact]
    public void Tab_and_backspace_move_by_tab_stops()
    {
        var e = EditorState.Open(null, "ab");
        e = e.With(new TextAreaState(e.Text.Lines, 0, 2), out _);
        e = Press(e, new KeyMsg(ConsoleKey.Tab, '\t'));
        Assert.Equal("ab  ", e.Text.CurrentLine);
        Assert.Equal("ab", Press(e, new KeyMsg(ConsoleKey.Backspace, null)).Text.CurrentLine);
    }

    [Fact]
    public void Page_keys_move_by_a_page_and_keep_the_cursor_visible()
    {
        var e = EditorState.Open(null, string.Join('\n', Enumerable.Range(0, 100))).WithViewport(10);
        e = Press(e, new KeyMsg(ConsoleKey.PageDown, null));
        Assert.Equal(9, e.Text.CursorRow);
        e = Press(Press(e, new KeyMsg(ConsoleKey.PageDown, null)), new KeyMsg(ConsoleKey.PageDown, null));
        Assert.Equal(27, e.Text.CursorRow);
        Assert.InRange(e.Text.CursorRow - e.ScrollRow, 0, 9);
        e = Press(e, new KeyMsg(ConsoleKey.PageUp, null));
        Assert.Equal(18, e.Text.CursorRow);
    }

    [Fact]
    public void Ctrl_home_and_end_jump_to_the_ends_and_shift_selects()
    {
        var e = EditorState.Open(null, "one\ntwo\nthree");
        e = Press(e, new KeyMsg(ConsoleKey.End, null, Ctrl: true, Shift: true));
        Assert.Equal((2, 5), (e.Text.CursorRow, e.Text.CursorCol));
        Assert.Equal("one\ntwo\nthree", e.Text.SelectedText);
        e = Press(e, new KeyMsg(ConsoleKey.Home, null, Ctrl: true));
        Assert.Equal((0, 0), (e.Text.CursorRow, e.Text.CursorCol));
        Assert.False(e.Text.HasSelection);
    }

    [Fact]
    public void Offsets_match_the_joined_text()
    {
        var e = EditorState.Open(null, "ab\ncde\nf");
        Assert.Equal(4, e.OffsetOf(1, 1));
        Assert.Equal('d', e.FullText[e.OffsetOf(1, 1)]);
    }

    [Fact]
    public void Typing_changes_version_and_typing_scrolls_the_cursor_into_view()
    {
        var e = EditorState.Open(null, string.Join('\n', Enumerable.Range(0, 50))).WithViewport(5);
        var typed = Press(e, Char('x'));
        Assert.Equal(e.Version + 1, typed.Version);
        var down = e;
        for (var i = 0; i < 20; i++) down = Press(down, new KeyMsg(ConsoleKey.DownArrow, null));
        Assert.Equal(down.Version, e.Version);
        Assert.InRange(20 - down.ScrollRow, 0, 4);
    }
}
