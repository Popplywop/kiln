using ConsoleForge.Styling;

using Kiln.Views;

using static Kiln.Tests.Buffers.BufferTests;

namespace Kiln.Tests.Views;

public class BufferViewTests
{
    private static BufferTab[] Tabs(int count, int active, Func<int, string>? name = null, Func<int, bool>? dirty = null, Func<int, bool>? running = null) =>
        [.. Enumerable.Range(0, count).Select(i => new BufferTab(i + 1, name?.Invoke(i) ?? $"q{i + 1}.sql", dirty?.Invoke(i) ?? false, running?.Invoke(i) ?? false, i == active))];

    private static KilnModel Window(int buffers, int width = 100, int height = 30)
    {
        var m = InMain("select 1", "/work/a.sql") with { Width = width, Height = height };
        for (var i = 1; i < buffers; i++) m = NewBuffer(m);
        return Send(m, new Kiln.SwitchBufferMsg(0)).Relayout();
    }

    private static string[] Draw(KilnModel m) => TextScreen.Draw(m.View(), m.Width, m.Height);

    // ── The strip ────────────────────────────────────────────────────────────

    [Fact]
    public void Tabs_show_their_name_and_a_line_between_plain_neighbours()
    {
        Assert.Equal(" q1.sql  q2.sql │ q3.sql ", BufferStrip.Plain(Tabs(3, active: 0), 80));
    }

    [Fact]
    public void A_dirty_tab_has_a_dot_and_a_running_one_a_triangle()
    {
        var plain = BufferStrip.Plain(Tabs(3, active: 0, dirty: i => i == 1, running: i => i is 1 or 2), 80);
        Assert.Contains(" q2.sql ● ▶ ", plain);
        Assert.Contains(" q3.sql ▶ ", plain);
        Assert.DoesNotContain("q1.sql ●", plain);
    }

    [Fact]
    public void The_tab_in_front_is_a_chip_on_the_accent_background_and_the_markers_keep_their_colours_on_the_others()
    {
        var strip = BufferStrip.Build(Tabs(2, active: 0, dirty: i => i == 1), 80);
        var active = strip.Spans.First(s => s.Text.Contains("q1.sql"));
        var idle = strip.Spans.First(s => s.Text.Contains("q2.sql"));
        Assert.Equal(Theming.Chip(Theming.Accent), active.Style);
        Assert.Equal(Theming.Accent.Fg, active.Style.Bg);
        Assert.NotNull(active.Style.Fg);
        Assert.NotEqual(Theming.Accent.Fg, active.Style.Fg);
        Assert.False(active.Style.IsReverse);
        Assert.Null(idle.Style.Bg);
        Assert.Equal(Theming.Warning, strip.Spans.First(s => s.Text == " ●").Style);
    }

    [Fact]
    public void Long_names_end_in_an_ellipsis()
    {
        var plain = BufferStrip.Plain(Tabs(1, 0, name: _ => "a_very_long_script_name_indeed.sql"), 80);
        Assert.Equal(" a_very_long_scrip… ", plain);
        Assert.Contains("…", plain);
        Assert.True(plain.Length <= 1 + BufferStrip.MaxName + 1);
    }

    [Fact]
    public void Too_many_tabs_scroll_around_the_active_one_and_count_the_hidden()
    {
        var tabs = Tabs(12, active: 6);
        var plain = BufferStrip.Plain(tabs, 44);
        Assert.True(plain.Length <= 44, plain);
        Assert.Contains(" q7.sql ", plain);
        Assert.StartsWith("‹", plain);
        Assert.EndsWith("›", plain);
        // The counts add up to what is not shown.
        var left = int.Parse(plain[1..plain.IndexOf(' ')]);
        var right = int.Parse(plain[(plain.LastIndexOf(' ') + 1)..^1]);
        var shown = Enumerable.Range(1, 12).Count(n => plain.Contains($" q{n}.sql "));
        Assert.Equal(12, left + right + shown);
    }

    [Fact]
    public void The_first_and_last_tabs_have_a_mark_on_one_side_only()
    {
        var first = BufferStrip.Plain(Tabs(12, active: 0), 44);
        Assert.DoesNotContain("‹", first);
        Assert.EndsWith("›", first);
        var last = BufferStrip.Plain(Tabs(12, active: 11), 44);
        Assert.StartsWith("‹", last);
        Assert.DoesNotContain("›", last);
        Assert.Contains(" q12.sql ", last);
    }

    [Fact]
    public void When_even_the_active_tab_does_not_fit_its_name_is_cut()
    {
        var plain = BufferStrip.Plain(Tabs(3, active: 1, name: _ => "customers_report.sql"), 14);
        Assert.True(plain.Length <= 14, plain);
        Assert.Contains("cust", plain);
    }

    [Fact]
    public void The_window_always_includes_the_active_tab_whatever_the_width()
    {
        for (var width = 8; width < 120; width += 3)
        foreach (var active in new[] { 0, 5, 11 })
        {
            var plain = BufferStrip.Plain(Tabs(12, active), width);
            Assert.True(plain.Length <= width, $"{width}: {plain}");
            Assert.Contains(active, Enumerable.Range(0, plain.Length).Select(x => BufferStrip.TabAt(Tabs(12, active), width, x)));
        }
    }

    // ── In the screen ────────────────────────────────────────────────────────

    [Fact]
    public void One_buffer_keeps_the_plain_title()
    {
        var top = Draw(Window(1))[0];
        Assert.Contains(" a.sql ", top);
    }

    [Fact]
    public void Several_buffers_put_a_strip_of_tabs_in_the_editor_box_with_the_server_and_database_at_the_right()
    {
        var m = Window(3) with { Info = new SessionInfo("srv", "Sales", 55) };
        var top = Draw(m)[0];
        Assert.Contains(" a.sql ", top);
        Assert.Contains(" [Query 1] ", top);
        Assert.Contains(" [Query 2] ", top);
        Assert.EndsWith("─ srv · Sales ─╮", top.TrimEnd());
    }

    [Fact]
    public void A_blank_row_keeps_the_text_off_the_tabs_and_only_when_there_are_tabs()
    {
        var one = Frame.Settle(Window(1));
        Assert.Contains("select 1", Draw(one)[1]);
        Assert.Equal(one.Layout.EditorInnerRows, one.Editor.Viewport);

        var two = Frame.Settle(Window(2));
        Assert.True(two.ExplorerShown);
        Assert.Equal("", Draw(two)[1][two.ExplorerWidth..].Trim('│', ' '));
        Assert.Contains("select 1", Draw(two)[2]);
        Assert.Equal(two.Layout.EditorInnerRows - 1, two.Editor.Viewport);
        Assert.StartsWith("╰", Draw(two)[two.Layout.EditorRows - 1][two.ExplorerWidth..]);

        // A pane at its smallest keeps the row for text.
        var small = Frame.Settle((Window(2) with { SplitEditorRows = 1 }).Relayout());
        Assert.Contains("select 1", Draw(small)[1]);
        Assert.Equal(PaneLayout.MinPaneRows, small.Editor.Viewport);
    }

    [Fact]
    public void The_strip_follows_the_dirty_and_running_state_of_the_buffers()
    {
        var m = Window(2);
        m = Send(m, new Kiln.SwitchBufferMsg(1));
        m = Type(m, "x");
        m = WithRun(Send(m, new Kiln.SwitchBufferMsg(0)));
        var top = Draw(m)[0];
        Assert.Contains(" a.sql ▶", top);
        Assert.Contains(" [Query 1] ●", top);
    }

    [Fact]
    public void With_the_explorer_open_the_strip_fits_the_editor_box_and_not_the_window()
    {
        var m = Window(14, width: 130);
        var top = Draw(m)[0];
        var editorStart = m.ExplorerShown ? m.ExplorerWidth : 0;
        Assert.True(m.ExplorerShown);
        var box = top[editorStart..];
        Assert.StartsWith("╭", box);
        Assert.EndsWith("╮", box.TrimEnd());
        Assert.Contains("›", box);
    }

    [Fact]
    public void The_status_bar_says_which_buffer_it_is_and_what_runs_in_the_others()
    {
        var m = Window(3);
        Assert.Contains("buffer 1/3", StatusBar.Right(m));
        Assert.DoesNotContain("running in", StatusBar.Left(m));

        m = Send(m, new Kiln.SwitchBufferMsg(1));
        m = WithRun(m, id: 4);
        m = Send(m, new Kiln.SwitchBufferMsg(0));
        Assert.Contains("▶ 1 running in another buffer", StatusBar.Left(m));
        Assert.DoesNotContain("buffer 1/1", StatusBar.Right(Window(1)));
        Assert.DoesNotContain("buffer", StatusBar.Right(Window(1)));
    }

    [Fact]
    public void A_buffer_with_no_session_yet_says_so_in_the_status_bar()
    {
        var m = NewBuffer(Window(1));
        Assert.Contains("master · connects on run", StatusBar.Left(m));
        Assert.DoesNotContain("spid 0", StatusBar.Left(m));
    }

    [Fact]
    public void A_window_too_small_for_boxes_still_shows_which_buffer_in_the_status_bar()
    {
        var m = Window(2, width: 30, height: 8);
        Assert.False(m.Boxed);
        Assert.Contains("buffer 1/2", StatusBar.Right(m));
    }
}
