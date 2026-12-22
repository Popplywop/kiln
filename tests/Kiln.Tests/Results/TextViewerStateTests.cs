using ConsoleForge.Core;

using Kiln.Results;

namespace Kiln.Tests.Results;

public class TextViewerStateTests
{
    private static string Lines(int n) => string.Join('\n', Enumerable.Range(1, n).Select(i => "line " + i));

    private static KeyMsg Key(ConsoleKey k) => new(k, null, false, false, false);

    [Fact]
    public void Text_is_split_at_any_line_break_and_tabs_and_control_characters_are_made_safe()
    {
        var v = TextViewerState.Of("a\r\nb\rc\nd\te\u001bf", 10, 40, wrap: false);
        Assert.Equal(["a", "b", "c", "d    e·f"], v.Lines);
    }

    [Fact]
    public void Down_scrolls_a_line_and_stops_when_the_last_line_is_at_the_bottom()
    {
        var v = TextViewerState.Of(Lines(20), 5, 40, wrap: false);
        Assert.Equal(["line 1", "line 2", "line 3", "line 4", "line 5"], v.Window());
        v = v.HandleKey(Key(ConsoleKey.DownArrow));
        Assert.Equal(1, v.Top);
        for (var i = 0; i < 100; i++) v = v.HandleKey(Key(ConsoleKey.DownArrow));
        Assert.Equal(15, v.Top);
        Assert.Equal("line 20", v.Window()[^1]);
    }

    [Fact]
    public void Up_stops_at_the_top()
    {
        var v = TextViewerState.Of(Lines(20), 5, 40, wrap: false).HandleKey(Key(ConsoleKey.UpArrow));
        Assert.Equal(0, v.Top);
    }

    [Fact]
    public void Page_keys_move_a_screen_less_a_line_of_context()
    {
        var v = TextViewerState.Of(Lines(100), 10, 40, wrap: false).HandleKey(Key(ConsoleKey.PageDown));
        Assert.Equal(9, v.Top);
        Assert.Equal(0, v.HandleKey(Key(ConsoleKey.PageUp)).Top);
    }

    [Fact]
    public void Home_and_End_go_to_either_end_and_End_leaves_no_blank_rows()
    {
        var v = TextViewerState.Of(Lines(100), 10, 40, wrap: false);
        var end = v.HandleKey(Key(ConsoleKey.End));
        Assert.Equal(90, end.Top);
        Assert.Equal("line 100", end.Window()[^1]);
        Assert.Equal(10, end.Window().Count);
        Assert.Equal(0, end.HandleKey(Key(ConsoleKey.Home)).Top);
    }

    [Fact]
    public void Short_text_does_not_scroll()
    {
        var v = TextViewerState.Of(Lines(3), 10, 40, wrap: false);
        Assert.Equal(v, v.HandleKey(Key(ConsoleKey.DownArrow)));
        Assert.Equal(v, v.HandleKey(Key(ConsoleKey.End)));
        Assert.Equal(3, v.Window().Count);
    }

    [Fact]
    public void Sideways_scrolling_stops_at_the_longest_line_and_only_when_not_wrapping()
    {
        var v = TextViewerState.Of(new string('x', 30) + "\nshort", 5, 10, wrap: false);
        v = v.HandleKey(Key(ConsoleKey.RightArrow));
        Assert.Equal(8, v.Left);
        for (var i = 0; i < 10; i++) v = v.HandleKey(Key(ConsoleKey.RightArrow));
        Assert.Equal(20, v.Left);
        Assert.Equal(new string('x', 10), v.Window()[0]);
        Assert.Equal("", v.Window()[1]);
        Assert.Equal(0, v.HandleKey(Key(ConsoleKey.Home)).Left);

        var wrapped = TextViewerState.Of(new string('x', 30), 5, 10, wrap: true);
        Assert.Equal(0, wrapped.HandleKey(Key(ConsoleKey.RightArrow)).Left);
    }

    [Fact]
    public void Wrapping_breaks_a_line_at_the_width_and_scrolls_by_row()
    {
        var v = TextViewerState.Of(new string('a', 25) + "\nb", 2, 10, wrap: true);
        Assert.Equal([new string('a', 10), new string('a', 10)], v.Window());
        v = v.HandleKey(Key(ConsoleKey.DownArrow));
        Assert.Equal(1, v.TopRow);
        Assert.Equal([new string('a', 10), "aaaaa"], v.Window());
        v = v.HandleKey(Key(ConsoleKey.DownArrow));
        Assert.Equal((0, 2), (v.Top, v.TopRow));
        Assert.Equal(["aaaaa", "b"], v.Window());
        // That is the end: the last row is at the bottom, and scrolling further stays there.
        Assert.Equal((0, 2), (v.HandleKey(Key(ConsoleKey.DownArrow)).Top, v.HandleKey(Key(ConsoleKey.DownArrow)).TopRow));
    }

    [Fact]
    public void One_enormous_line_can_be_read_to_its_end_when_wrapping()
    {
        var v = TextViewerState.Of(new string('z', 1_000_000), 10, 100, wrap: true).HandleKey(Key(ConsoleKey.End));
        Assert.Equal(10, v.Window().Count);
        Assert.Equal(new string('z', 100), v.Window()[^1]);
        Assert.Equal(10_000 - 10, v.TopRow);
    }

    [Fact]
    public void Toggling_wrap_keeps_the_line_and_resets_the_sideways_offset()
    {
        var v = TextViewerState.Of(Lines(30) + "\n" + new string('x', 200), 5, 20, wrap: false).HandleKey(Key(ConsoleKey.PageDown));
        var top = v.Top;
        var on = v.ToggleWrap();
        Assert.True(on.Wrap);
        Assert.Equal(top, on.Top);
        Assert.Equal(0, on.Left);
        Assert.False(on.ToggleWrap().Wrap);
    }

    [Fact]
    public void Changing_the_viewport_keeps_the_position_in_range()
    {
        var v = TextViewerState.Of(Lines(50), 5, 40, wrap: false).HandleKey(Key(ConsoleKey.End));
        var taller = v.WithViewport(20, 40);
        Assert.Equal(30, taller.Top);
        Assert.Equal("line 50", taller.Window()[^1]);
        Assert.Same(taller, taller.WithViewport(20, 40));
    }

    [Fact]
    public void A_degenerate_viewport_does_not_throw()
    {
        var v = TextViewerState.Of("abc\ndef", 0, 0, wrap: true);
        Assert.Equal(1, v.Height);
        Assert.Equal(1, v.Width);
        Assert.Single(v.Window());
        _ = v.HandleKey(Key(ConsoleKey.End)).Window();
    }

    [Fact]
    public void Empty_text_is_one_empty_line()
    {
        var v = TextViewerState.Of("", 5, 40, wrap: true);
        Assert.Equal([""], v.Window());
        Assert.Equal((1, 1), v.VisibleLines);
    }

    [Fact]
    public void Only_the_window_is_built_however_large_the_text()
    {
        var big = string.Join('\n', Enumerable.Repeat("0123456789", 500_000));
        var v = TextViewerState.Of(big, 30, 80, wrap: true);
        Assert.Equal(30, v.Window().Count);
        Assert.Equal(500_000, v.Lines.Length);
        Assert.Equal(500_000, v.HandleKey(Key(ConsoleKey.End)).VisibleLines.Last);
    }

    [Fact]
    public void Alt_keys_and_others_do_nothing()
    {
        var v = TextViewerState.Of(Lines(20), 5, 40, wrap: false);
        Assert.Same(v, v.HandleKey(new KeyMsg(ConsoleKey.DownArrow, null, false, true, false)));
        Assert.Same(v, v.HandleKey(Key(ConsoleKey.F5)));
    }
}
