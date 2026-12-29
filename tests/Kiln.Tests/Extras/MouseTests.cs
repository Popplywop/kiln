using ConsoleForge.Core;
using ConsoleForge.Layout;
using ConsoleForge.Widgets;

using Kiln.Data.Execution;
using Kiln.Editor;
using Kiln.Keys;
using Kiln.Results;
using Kiln.Settings;
using Kiln.Tests.Views;
using Kiln.Views;

using static Kiln.Tests.Extras.Models;

namespace Kiln.Tests.Extras;

[Collection(TimingCollection.Name)]
public class MouseTests
{
    private static MouseMsg Click(int col, int row, bool shift = false) => new(MouseButton.Left, MouseAction.Press, col, row, shift);

    private static MouseMsg Wheel(int col, int row, int direction) =>
        new(direction < 0 ? MouseButton.ScrollUp : MouseButton.ScrollDown, MouseAction.Press, col, row);

    private static string Script(int lines) => string.Join('\n', Enumerable.Range(1, lines).Select(i => $"select {i} -- line number {i}"));

    // A settled model: layout has reported the editor's and the grid's regions, as a frame would.
    private static KilnModel Settled(string text = "select 1\nselect 22\nfrom t", int width = 120, int height = 40, int buffers = 1)
    {
        var m = WithResults(text, width: width, height: height);
        for (var i = 1; i < buffers; i++) m = Send(m, new NewBufferMsg());
        if (buffers > 1) m = Send(m, new SwitchBufferMsg(0));
        return Frame.Settle(m);
    }

    private static (int Col, int Row) Where(KilnModel m, string text)
    {
        var screen = TextScreen.Draw(m.View(), m.Width, m.Height);
        for (var row = 0; row < screen.Length; row++)
            if (screen[row].IndexOf(text, StringComparison.Ordinal) is var col and >= 0) return (col, row);
        throw new Xunit.Sdk.XunitException($"'{text}' is not on the screen:\n" + string.Join('\n', screen));
    }

    // ── The regions ──────────────────────────────────────────────────────────

    [Fact]
    public void The_model_keeps_the_regions_layout_reports_and_still_sizes_its_viewports_from_them()
    {
        var m = Settled();
        Assert.NotNull(m.Regions.Editor);
        Assert.NotNull(m.Regions.Grid);
        Assert.Equal(m.Regions.Editor!.Value.Height, m.Editor.Viewport);
        Assert.Equal(m.Regions.Grid!.Value.Height - 1, m.Results.Viewport);
    }

    // ── Clicking in the editor ───────────────────────────────────────────────

    [Fact]
    public void A_click_in_the_editor_puts_the_cursor_under_the_pointer_and_focuses_it()
    {
        var m = Settled() with { Focus = Pane.Results };
        var at = Where(m, "select 22");
        var after = Send(m, Click(at.Col + 4, at.Row));

        Assert.Equal(Pane.Editor, after.Focus);
        Assert.Equal((1, 4), (after.Editor.Text.CursorRow, after.Editor.Text.CursorCol));
        Assert.False(after.Editor.Text.HasSelection);
        // Moving the cursor is not an edit.
        Assert.Equal(m.Editor.Version, after.Editor.Version);
    }

    [Fact]
    public void A_click_past_the_end_of_a_line_goes_to_its_end_and_below_the_text_to_the_last_line()
    {
        var m = Settled();
        var at = Where(m, "select 1");
        Assert.Equal((0, 8), Cursor(Send(m, Click(at.Col + 40, at.Row))));
        Assert.Equal(2, Cursor(Send(m, Click(at.Col, at.Row + 10))).Row);
        // The gutter is the start of the line.
        Assert.Equal((0, 0), Cursor(Send(m, Click(at.Col - 2, at.Row))));
    }

    private static (int Row, int Col) Cursor(KilnModel m) => (m.Editor.Text.CursorRow, m.Editor.Text.CursorCol);

    [Fact]
    public void A_click_clears_a_selection()
    {
        var m = Settled();
        m = m with { Editor = m.Editor.With(m.Editor.Text.SelectAll(), out _) };
        var at = Where(m, "select 22");
        Assert.False(Send(m, Click(at.Col, at.Row)).Editor.Text.HasSelection);
    }

    [Fact]
    public void In_Vim_normal_mode_a_click_past_the_end_stops_on_the_last_character()
    {
        var m = Settled();
        m = m with { Editor = m.Editor.WithVim(true) };
        var at = Where(m, "select 1");
        Assert.Equal((0, 7), Cursor(Send(m, Click(at.Col + 40, at.Row))));
    }

    [Fact]
    public void A_click_is_ignored_while_vims_command_line_is_open()
    {
        var m = Settled();
        m = Send(m with { Editor = m.Editor.WithVim(true), Focus = Pane.Editor }, Char(':'));
        Assert.Equal(VimMode.CommandLine, m.Editor.Vim!.Mode);
        var at = Where(m, "select 22");
        Assert.Equal((0, 0), Cursor(Send(m, Click(at.Col + 3, at.Row))));
    }

    [Fact]
    public void Clicks_and_the_wheel_do_nothing_under_a_dialog()
    {
        var m = Send(Settled(), new OpenPaletteMsg());
        var at = Where(Settled(), "select 22");
        Assert.Equal(m, Send(m, Click(at.Col, at.Row)));
        Assert.Equal(m, Send(m, Wheel(at.Col, at.Row, 1)));
    }

    [Fact]
    public void Only_the_left_button_pressing_clicks()
    {
        var m = Settled();
        var at = Where(m, "select 22");
        Assert.Equal(m, Send(m, new MouseMsg(MouseButton.Left, MouseAction.Release, at.Col, at.Row)));
        Assert.Equal(m, Send(m, new MouseMsg(MouseButton.Right, MouseAction.Press, at.Col, at.Row)));
        Assert.Equal(m, Send(m, new MouseMsg(MouseButton.None, MouseAction.Move, at.Col, at.Row)));
    }

    // ── The inverse of the framework's own mapping ───────────────────────────

    [Theory]
    [InlineData(true, 40)]
    [InlineData(false, 40)]
    [InlineData(true, 12)]
    public void The_hit_test_inverts_what_TextArea_draws_for_every_character_of_every_line(bool focused, int width)
    {
        string[] lines = [.. Enumerable.Range(0, 12).Select(i => i % 3 == 0 ? "" : new string('a', 30 + i) + " tail " + i), "x\ty", "日本語 mixed ラ"];
        for (var cursorRow = 0; cursorRow < lines.Length; cursorRow += 3)
        {
            foreach (var cursorCol in new[] { 0, lines[cursorRow].Length / 2, lines[cursorRow].Length })
            {
                var area = new TextArea(new TextAreaState(lines) with { CursorRow = cursorRow, CursorCol = cursorCol }, 0)
                {
                    HasFocus = focused,
                    LineNumbers = true,
                    GutterMarkers = new Dictionary<int, ConsoleForge.Styling.StyledText>(),
                };
                for (var row = 0; row < lines.Length; row++)
                {
                    for (var col = 0; col < lines[row].Length; col++)
                    {
                        var (x, y) = area.CellOf(row, col, width);
                        if (x < area.GutterWidth || x >= width) continue; // scrolled out of view: not clickable
                        var hit = EditorHit.At(lines, 0, cursorRow, cursorCol, focused, width, x, y);
                        // A character is found at its own cell; two that share one (a zero-width mark) resolve to the later.
                        Assert.True(hit.Row == row && hit.Col >= col && TextUtils.VisualWidth(lines[row].AsSpan(0, hit.Col)) == TextUtils.VisualWidth(lines[row].AsSpan(0, col)),
                            $"line {row} col {col} drawn at ({x},{y}) hit {hit} (cursor {cursorRow},{cursorCol}, width {width}, focused {focused})");
                    }
                }
            }
        }
    }

    [Fact]
    public void The_gutter_follows_the_digits_of_the_line_count()
    {
        Assert.Equal(3, EditorHit.GutterWidth(9));
        Assert.Equal(4, EditorHit.GutterWidth(10));
        Assert.Equal(6, EditorHit.GutterWidth(1000));
        var lines = Enumerable.Range(0, 100).Select(_ => "abc").ToArray();
        Assert.Equal((50, 2), EditorHit.At(lines, 40, 0, 0, false, 80, 5 + 2, 10));
    }

    [Fact]
    public void A_very_long_line_is_hit_without_scanning_it_character_by_character()
    {
        var line = new string('x', 200_000);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var (_, col) = EditorHit.At([line], 0, 0, line.Length, true, 100, 50, 0);
        clock.Stop();
        Assert.True(clock.ElapsedMilliseconds < 500, $"took {clock.ElapsedMilliseconds} ms");
        // Scrolled so the cursor at the end is the last column: cell 50 is 49 left of it less the gutter.
        Assert.Equal(line.Length - (99 - 50), col);
    }

    // ── The wheel ────────────────────────────────────────────────────────────

    [Fact]
    public void The_wheel_scrolls_the_editor_three_lines_and_takes_the_cursor_along_when_it_would_be_left_behind()
    {
        var m = Settled(Script(100));
        var at = Where(m, "select 1 -- line number 1");
        var down = Send(m, Wheel(at.Col, at.Row, 1));
        Assert.Equal(3, down.Editor.ScrollRow);
        Assert.Equal(3, down.Editor.Text.CursorRow);
        Assert.Equal(m.Editor.Version, down.Editor.Version);

        Assert.Equal(0, Send(down, Wheel(at.Col, at.Row, -1)).Editor.ScrollRow);
        // Not past the top.
        Assert.Equal(m, Send(m, Wheel(at.Col, at.Row, -1)));
    }

    [Fact]
    public void The_wheel_stops_when_the_last_line_is_at_the_bottom()
    {
        var m = Settled(Script(100));
        var at = Where(m, "select 1 -- line number 1");
        for (var i = 0; i < 100; i++) m = Send(m, Wheel(at.Col, at.Row, 1));
        Assert.Equal(100 - m.Editor.Viewport, m.Editor.ScrollRow);
        Assert.True(m.Editor.Text.CursorRow >= m.Editor.ScrollRow);
    }

    [Fact]
    public void The_wheel_over_the_grid_moves_its_row_cursor_and_over_messages_the_log()
    {
        var rows = Enumerable.Range(1, 200).Select(i => new object?[] { i, "n" + i, null }).ToArray();
        var m = Frame.Settle(WithResults(rows: rows));
        var at = Where(m, "n1 ");
        var down = Send(m, Wheel(at.Col, at.Row, 1));
        Assert.Equal(3, down.Results.CurrentSet!.Grid.SelectedIndex);
        Assert.Equal(0, Send(down, Wheel(at.Col, at.Row, -1)).Results.CurrentSet!.Grid.SelectedIndex);

        var messages = Send(Frame.Settle(m), new ToggleResultsTabMsg());
        Assert.Equal(ResultsTab.Messages, messages.Results.Tab);
        var scrolled = Send(Frame.Settle(messages), Wheel(at.Col, at.Row, 1));
        Assert.Equal(ResultsTab.Messages, scrolled.Results.Tab);
    }

    // ── The grid ─────────────────────────────────────────────────────────────

    [Fact]
    public void A_click_in_the_grid_selects_that_cell_and_focuses_the_grid()
    {
        var m = Settled() with { Focus = Pane.Editor };
        var at = Where(m, "Bob");
        var after = Send(m, Click(at.Col + 1, at.Row));

        Assert.Equal(Pane.Results, after.Focus);
        var grid = after.Results.CurrentSet!.Grid;
        Assert.Equal(1, grid.SelectedIndex);
        Assert.Equal(2, grid.SelectedColumn);

        var note = Where(m, "likes, commas");
        var other = Send(after, Click(note.Col, note.Row));
        Assert.Equal((0, 3), (other.Results.CurrentSet!.Grid.SelectedIndex, other.Results.CurrentSet.Grid.SelectedColumn));
    }

    [Fact]
    public void A_click_on_the_header_picks_the_column_and_keeps_the_row()
    {
        var m = Settled();
        m = m with { Results = m.Results.WithCurrent(m.Results.CurrentSet! with { Grid = m.Results.CurrentSet!.Grid.MoveTo(2, 1) }) };
        var header = Where(m, "note");
        var after = Send(m, Click(header.Col, header.Row));
        Assert.Equal((2, 3), (after.Results.CurrentSet!.Grid.SelectedIndex, after.Results.CurrentSet.Grid.SelectedColumn));
    }

    [Fact]
    public void A_click_below_the_last_row_keeps_the_selection_but_still_focuses_the_grid()
    {
        var m = Settled() with { Focus = Pane.Editor };
        var last = Where(m, "Cy");
        var after = Send(m, Click(last.Col, last.Row + 3));
        Assert.Equal(Pane.Results, after.Focus);
        Assert.Equal(m.Results.CurrentSet!.Grid.SelectedIndex, after.Results.CurrentSet!.Grid.SelectedIndex);
    }

    // ── The tabs ─────────────────────────────────────────────────────────────

    [Fact]
    public void A_click_on_a_results_tab_brings_it_to_the_front()
    {
        var m = Settled();
        var messages = Where(m, "Messages");
        var onMessages = Send(m, Click(messages.Col + 2, messages.Row));
        Assert.Equal(ResultsTab.Messages, onMessages.Results.Tab);
        Assert.Equal(Pane.Results, onMessages.Focus);

        var results = Where(Frame.Settle(onMessages), "Results (1)");
        Assert.Equal(ResultsTab.Results, Send(onMessages, Click(results.Col, results.Row)).Results.Tab);
    }

    [Fact]
    public void The_tab_bar_hit_test_matches_how_Tabs_lays_its_labels_out()
    {
        string[] labels = ["Results (2)", "Messages", "Plan"];
        // " Results (2) " is 13 cells, a separator, " Messages " is 10, a separator, " Plan ".
        Assert.Equal([0, 0, 1, 1, 2], new[] { ResultTabs.TabAt(labels, 0), ResultTabs.TabAt(labels, 12), ResultTabs.TabAt(labels, 14), ResultTabs.TabAt(labels, 23), ResultTabs.TabAt(labels, 25) });
        Assert.Equal(-1, ResultTabs.TabAt(labels, 13));
        Assert.Equal(-1, ResultTabs.TabAt(labels, 24));
        Assert.Equal(-1, ResultTabs.TabAt(labels, 31));
    }

    [Fact]
    public void A_click_on_a_buffer_tab_switches_to_it()
    {
        var m = Settled(buffers: 3);
        Assert.Equal(0, m.ActiveIndex);
        var second = Where(m, " [Query 2]");
        var after = Send(m, Click(second.Col + 3, second.Row));
        Assert.Equal(1, after.ActiveIndex);

        var third = Where(Frame.Settle(after), " [Query 3]");
        Assert.Equal(2, Send(after, Click(third.Col + 5, third.Row)).ActiveIndex);
        // The separator between two plain tabs is nobody's.
        var edge = Where(Frame.Settle(after), "│");
        Assert.Equal(1, Send(after, Click(edge.Col, edge.Row)).ActiveIndex);
    }

    [Fact]
    public void A_click_in_the_text_lands_on_its_line_below_the_tabs()
    {
        var m = Settled(buffers: 2);
        var at = Where(m, "select 22");
        var clicked = Send(m, Click(at.Col + 3, at.Row));
        Assert.StartsWith("select 22", clicked.Editor.Text.Lines[clicked.Editor.Text.CursorRow].TrimStart());
        Assert.Equal(Cursor(Send(Settled(), Click(at.Col + 3, at.Row - 1))), Cursor(clicked));
    }

    [Fact]
    public void The_buffer_strip_hit_test_follows_the_tabs_and_their_markers()
    {
        BufferTab[] tabs = [new(1, "a.sql", false, false, true), new(2, "b.sql", true, true, false), new(3, "c.sql", false, false, false)];
        var plain = BufferStrip.Plain(tabs, 80);
        var (second, bar) = (plain.IndexOf(" b.sql", StringComparison.Ordinal), plain.IndexOf('│'));
        for (var x = 0; x < plain.Length; x++)
        {
            var expected = x < second ? 0 : x < bar ? 1 : x == bar ? -1 : 2;
            Assert.True(expected == BufferStrip.TabAt(tabs, 80, x), $"x={x} in '{plain}': {BufferStrip.TabAt(tabs, 80, x)} not {expected}");
        }
        Assert.Equal(-1, BufferStrip.TabAt(tabs, 80, plain.Length));
        Assert.Equal(-1, BufferStrip.TabAt([], 80, 0));
    }

    // ── Settings ─────────────────────────────────────────────────────────────

    [Fact]
    public void The_mouse_is_on_unless_the_settings_turn_it_off()
    {
        Assert.True(new KilnSettings().Mouse);
        var dir = Path.Combine(Path.GetTempPath(), "kiln-tests-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new SettingsStore(Path.Combine(dir, "settings.json"));
            store.Save(new KilnSettings { Mouse = false });
            Assert.False(store.Load(out _).Mouse);
            File.WriteAllText(store.Path, "{\"vim\":true}");
            Assert.True(store.Load(out _).Mouse);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }
}
