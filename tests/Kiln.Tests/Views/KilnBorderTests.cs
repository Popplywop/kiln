using ConsoleForge.Core;
using ConsoleForge.Layout;

using Kiln.Connection;
using Kiln.Data.Execution;
using Kiln.Editor;
using Kiln.Keys;
using Kiln.Results;
using Kiln.Running;
using Kiln.Views;

namespace Kiln.Tests.Views;

/// <summary>The border boxes around the panes: their colours, the room they leave, and the small-window fallback.</summary>
public class KilnBorderTests
{
    private static KilnModel Model(int width = 80, int height = 24, string text = "select 1") =>
        (KilnModel.Start(new ConnectState(), EditorState.Open("demo.sql", text)) with
        {
            Screen = Screen.Main,
            Info = new SessionInfo("srv", "master", 55),
            Width = width,
            Height = height,
        }).Relayout();

    private static KilnModel WithRows(KilnModel m, int rows)
    {
        m = m with { Run = new RunState { Id = 1, Handle = new RunHandle(), Script = "x" } };
        m = (KilnModel)m.Update(new QueryEventMsg(1, new ResultSetStarted(0, 0, [new(0, "id", "int", 4, 10, 0, false)]))).Model;
        return (KilnModel)m.Update(new QueryEventMsg(1, new RowsReceived(0, 0, [.. Enumerable.Range(0, rows).Select(i => new object?[] { i })]))).Model;
    }

    private static string[] Draw(KilnModel m) => TextScreen.Draw(m.View(), m.Width, m.Height);

    [Fact]
    public void Panes_are_drawn_in_rounded_boxes_titled_with_the_file_and_the_set()
    {
        var m = WithRows(Model(), 3);
        var screen = Draw(m);

        Assert.StartsWith("╭─ demo.sql ", screen[0]);
        Assert.EndsWith("╮", screen[0]);
        Assert.StartsWith("╰", screen[m.Layout.EditorRows - 1]);
        Assert.StartsWith("╭─ Set 1 of 1 · 3 rows", screen[m.Layout.EditorRows]);
        Assert.StartsWith("╰", screen[m.Layout.EditorRows + m.Layout.ResultsRows - 1]);
    }

    [Fact]
    public void A_dirty_buffer_says_so_in_the_title()
    {
        var m = (KilnModel)Model().Update(new KeyMsg(ConsoleKey.C, 'c')).Model;
        Assert.Contains("demo.sql ●", Draw(m)[0]);
        Assert.DoesNotContain("●", Draw(Model())[0]);
    }

    [Fact]
    public void The_focused_pane_has_the_accent_border_and_the_other_the_muted_one()
    {
        var m = WithRows(Model(), 3);
        var resultsTop = m.Layout.EditorRows;

        var editor = TextScreen.Paint((m with { Focus = Pane.Editor }).View(), m.Width, m.Height, ConsoleForge.Styling.Theme.Adaptive);
        Assert.Equal(Theming.FocusedBorder, editor.StyleAt(0, 0).Fg);
        Assert.Equal(Theming.IdleBorder, editor.StyleAt(0, resultsTop).Fg);

        var results = TextScreen.Paint((m with { Focus = Pane.Results }).View(), m.Width, m.Height, ConsoleForge.Styling.Theme.Adaptive);
        Assert.Equal(Theming.IdleBorder, results.StyleAt(0, 0).Fg);
        Assert.Equal(Theming.FocusedBorder, results.StyleAt(0, resultsTop).Fg);
        Assert.Equal(Theming.FocusedBorder, results.StyleAt(m.Width - 1, resultsTop + 2).Fg); // the sides too
    }

    [Fact]
    public void An_overlay_takes_the_focus_colour_from_both_panes()
    {
        var m = Model() with { Overlay = new SaveAsOverlay(new ConsoleForge.Core.TextInputState()) };
        var screen = TextScreen.Paint(m.View(), m.Width, m.Height, ConsoleForge.Styling.Theme.Adaptive);
        Assert.Equal(Theming.IdleBorder, screen.StyleAt(0, 0).Fg);
        Assert.Equal(Theming.IdleBorder, screen.StyleAt(0, m.Layout.EditorRows).Fg);
    }

    [Fact]
    public void The_borders_come_out_of_the_editor_and_grid_regions_not_out_of_the_window()
    {
        var m = Frame.Settle(WithRows(Model(text: string.Join('\n', Enumerable.Range(0, 100).Select(i => "row" + i))), 200));
        var view = m.View();
        var layout = LayoutEngine.Resolve(view, m.Width, m.Height);
        Region RegionOf(string key) =>
            layout.TryGetRegion(FocusManager.CollectFocusable(view).Single(f => f.FocusKey == key), out var r) ? r : throw new InvalidOperationException(key);

        var editor = RegionOf(KilnView.EditorKey);
        Assert.Equal((1, 1, m.Width - 2, m.Layout.EditorRows - 2), (editor.Col, editor.Row, editor.Width, editor.Height));
        Assert.Equal(editor.Height, m.Editor.Viewport);

        var grid = RegionOf(ResultGrid.Key);
        // Border, tab bar, then the table: header row and data.
        Assert.Equal((1, m.Layout.EditorRows + 2, m.Width - 2, m.Layout.ResultsRows - 3), (grid.Col, grid.Row, grid.Width, grid.Height));
        Assert.Equal(grid.Height - 1, m.Results.CurrentSet!.Grid.ViewportHeight);
    }

    [Fact]
    public void The_editor_shows_as_many_lines_as_its_viewport_says_with_and_without_the_find_bar()
    {
        var text = string.Join('\n', Enumerable.Range(1, 100).Select(i => "row" + i));
        foreach (var find in new[] { false, true })
        {
            var m = Model(text: text);
            if (find) m = (KilnModel)m.Update(new KeyMsg(ConsoleKey.F, 'f', Ctrl: true)).Model;
            m = Frame.Settle(m);
            var shown = Draw(m).Count(l => l.StartsWith("│") && l.Contains(" row"));
            Assert.Equal(m.Editor.Viewport, shown);
        }
    }

    [Fact]
    public void The_find_bar_is_inside_the_editor_box()
    {
        var m = (KilnModel)Model().Update(new KeyMsg(ConsoleKey.F, 'f', Ctrl: true)).Model;
        var screen = Draw(m);
        var bar = m.Layout.EditorRows - 2;
        Assert.StartsWith("│ Find", screen[bar]);
        Assert.EndsWith("│", screen[bar]);
        Assert.StartsWith("╰", screen[bar + 1]);
    }

    [Theory]
    [InlineData(59, 24)]
    [InlineData(40, 24)]
    [InlineData(80, 15)]
    [InlineData(80, 10)]
    public void Small_windows_drop_the_borders_and_give_the_editor_every_column_and_row(int width, int height)
    {
        var m = Frame.Settle(Model(width, height, "select 1\nfrom t"));
        var screen = Draw(m);

        Assert.False(m.Layout.Boxed);
        Assert.DoesNotContain(screen, l => l.IndexOfAny(['╭', '╮', '╰', '╯']) >= 0);
        Assert.StartsWith(" 1 select 1", screen[0]);
        Assert.Equal(m.Layout.EditorRows, m.Editor.Viewport);
        Assert.Contains(screen, l => l.Contains("Results") && l.Contains("Messages"));
    }

    [Theory]
    [InlineData(60, 16)]
    [InlineData(80, 24)]
    [InlineData(200, 60)]
    public void Windows_with_room_keep_the_borders_and_never_less_than_three_rows_of_text(int width, int height)
    {
        var m = Frame.Settle(Model(width, height));
        Assert.True(m.Layout.Boxed);
        Assert.StartsWith("╭", Draw(m)[0]);
        Assert.True(m.Editor.Viewport >= PaneLayout.MinPaneRows);
        Assert.True(m.Layout.LogRows >= PaneLayout.MinPaneRows - PaneLayout.TabBarRows);
    }

    [Fact]
    public void A_maximized_pane_keeps_its_box()
    {
        var m = Frame.Settle((KilnModel)Model().Update(new ToggleMaximizeMsg()).Model);
        var screen = Draw(m);
        Assert.StartsWith("╭", screen[0]);
        Assert.StartsWith("╰", screen[m.Height - 3]);
        Assert.Equal(m.Layout.EditorRows - 2, m.Editor.Viewport);
    }

    [Fact]
    public void The_Messages_log_fits_inside_the_box()
    {
        var m = Model() with { Results = Model().Results.WithTab(ResultsTab.Messages) };
        var screen = Draw(m);
        Assert.Equal(m.Layout.ResultsRows - 3, m.Results.LogScroll.ViewportHeight);
        Assert.StartsWith("╰", screen[m.Layout.EditorRows + m.Layout.ResultsRows - 1]);
    }

    [Fact]
    public void The_box_arithmetic_takes_two_rows_per_pane_and_keeps_the_room_inside()
    {
        var plain = PaneLayout.Compute(30, null);
        var boxed = PaneLayout.Compute(30, null, boxed: true);
        Assert.Equal(plain.EditorRows, boxed.EditorRows);
        Assert.Equal(plain.EditorRows - 2, boxed.EditorInnerRows);
        Assert.Equal(plain.LogRows - 2, boxed.LogRows);
        Assert.Equal(5, PaneLayout.ClampEditorRows(28, 0, boxed: true));
        Assert.Equal(3, PaneLayout.ClampEditorRows(28, 0));
    }

    [Fact]
    public void The_status_bar_is_unboxed_and_colours_its_segments()
    {
        var m = Model();
        var bar = TextScreen.Paint(m.View(), m.Width, m.Height, ConsoleForge.Styling.Theme.Adaptive);
        var row = m.Height - 2;
        var line = Draw(m)[row];

        Assert.Equal(Theming.Accent.Fg, bar.StyleAt(line.IndexOf("srv"), row).Fg); // the connection
        Assert.Equal(Theming.Muted.Fg, bar.StyleAt(line.IndexOf("ready") - 4, row).Fg); // the separator
        Assert.Equal(Theming.Muted.Fg, bar.StyleAt(line.IndexOf("ready"), row).Fg);    // nothing has run yet

        var dirty = (KilnModel)m.Update(new KeyMsg(ConsoleKey.C, 'c')).Model;
        var dirtyLine = Draw(dirty)[row];
        Assert.Equal(Theming.Warning.Fg, TextScreen.Paint(dirty.View(), m.Width, m.Height).StyleAt(dirtyLine.IndexOf("[+]"), row).Fg);
    }

    [Fact]
    public void Dialogs_are_rounded_boxes_with_a_padded_title_in_the_focus_colour()
    {
        var m = Model() with { Overlay = new SaveAsOverlay(new TextInputState()) };
        var screen = Draw(m);
        var top = Array.FindIndex(screen, l => l.Contains("╭─ Save as ─"));
        Assert.True(top >= 0);

        var painted = TextScreen.Paint(m.View(), m.Width, m.Height, ConsoleForge.Styling.Theme.Adaptive);
        Assert.Equal(Theming.FocusedBorder, painted.StyleAt(screen[top].IndexOf('╭'), top).Fg);
    }

    [Fact]
    public void A_dialog_wider_than_a_narrow_window_shrinks_to_it()
    {
        var m = Model(40, 12) with { Overlay = new SaveAsOverlay(new TextInputState()) };
        var screen = Draw(m);
        var top = Array.FindIndex(screen, l => l.Contains("Save as"));
        Assert.True(top >= 0);
        Assert.True(screen[top].IndexOf('╭') >= 1);
        Assert.True(screen[top].IndexOf('╮') <= 38);
    }
}
