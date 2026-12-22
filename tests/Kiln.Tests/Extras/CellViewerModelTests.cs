using ConsoleForge.Core;

using Kiln.Data.Execution;
using Kiln.Results;

using static Kiln.Tests.Extras.Models;

namespace Kiln.Tests.Extras;

public class CellViewerModelTests
{
    private static readonly string Xml = "<root><a>1</a><b><c/></b></root>";

    private static KilnModel Grid(int row = 0, int column = 3, params object?[][] rows) =>
        MoveTo(WithResults(rows: rows.Length == 0 ? [[1, "Ann", "x\ny"], [2, "Bob", null], [3, "<oops", Xml]] : rows), row, column);

    private static KilnModel MoveTo(KilnModel m, int row, int column) =>
        m with { Results = m.Results.WithCurrent(m.Results.CurrentSet! with { Grid = m.Results.CurrentSet!.Grid.MoveTo(row, column) }) };

    private static CellViewerOverlay Viewer(KilnModel m) => Assert.IsType<CellViewerOverlay>(m.Overlay);

    [Fact]
    public void Enter_and_v_open_the_current_cell_in_the_viewer()
    {
        foreach (var key in new[] { Key(ConsoleKey.Enter), Char('v') })
        {
            var v = Viewer(Send(Grid(), key));
            Assert.Equal("note", v.Column);
            Assert.Equal(1, v.Row);
            Assert.Equal("x\ny", v.Content.Text);
            Assert.Equal(["x", "y"], v.Viewer.Lines);
        }
    }

    [Fact]
    public void Text_that_parses_as_xml_is_indented_in_the_viewer_and_scrolls_sideways()
    {
        var x = Viewer(Send(Grid(0, 3, [1, "a", "<root><a>1</a></root>"]), Key(ConsoleKey.Enter)));
        Assert.Equal(CellKind.Xml, x.Content.Kind);
        Assert.Equal(["<root>", "  <a>1</a>", "</root>"], x.Viewer.Lines);
        Assert.False(x.Viewer.Wrap);
    }

    [Fact]
    public void Text_that_does_not_parse_is_shown_as_it_is_and_wrapped()
    {
        var v = Viewer(Send(Grid(2, 3), Key(ConsoleKey.Enter)));
        Assert.Equal(CellKind.Xml, v.Content.Kind);
        var oops = Viewer(Send(Grid(0, 2, [1, "<oops", "x"]), Key(ConsoleKey.Enter)));
        Assert.Equal(CellKind.Text, oops.Content.Kind);
        Assert.Equal("<oops", oops.Content.Text);
        Assert.True(oops.Viewer.Wrap);
    }

    [Fact]
    public void A_null_cell_opens_as_NULL()
    {
        var v = Viewer(Send(Grid(1, 3), Key(ConsoleKey.Enter)));
        Assert.Equal(CellKind.Null, v.Content.Kind);
        Assert.Equal("NULL", v.Content.Text);
    }

    [Fact]
    public void The_row_number_column_has_no_cell_to_view()
    {
        var m = Send(Grid(0, 0), Key(ConsoleKey.Enter));
        Assert.Null(m.Overlay);
        Assert.Contains("data column", m.Notice);
    }

    [Fact]
    public void The_keys_belong_to_the_grid_and_do_not_open_the_viewer_from_the_editor()
    {
        var m = Send(Grid(), new FocusPaneMsg(Keys.Pane.Editor));
        Assert.Null(Send(m, Char('v')).Overlay);
        Assert.Contains("v", Send(m, Char('v')).Editor.FullText);
    }

    [Fact]
    public void Esc_Enter_and_q_close_it()
    {
        foreach (var key in new[] { Key(ConsoleKey.Escape), Key(ConsoleKey.Enter), Char('q') })
            Assert.Null(Send(Send(Grid(), Key(ConsoleKey.Enter)), key).Overlay);
    }

    [Fact]
    public void W_toggles_wrap_and_the_arrows_scroll()
    {
        var long_ = string.Join('\n', Enumerable.Range(1, 200).Select(i => "row " + i));
        var m = Send(Grid(0, 3, [1, "a", long_]), Key(ConsoleKey.Enter));
        Assert.True(Viewer(m).Viewer.Wrap);
        Assert.False(Viewer(Send(m, Char('w'))).Viewer.Wrap);
        m = Send(m, Key(ConsoleKey.DownArrow));
        Assert.Equal(1, Viewer(m).Viewer.Top);
        m = Send(m, Key(ConsoleKey.End));
        Assert.Equal(200, Viewer(m).Viewer.VisibleLines.Last);
        m = Send(m, Key(ConsoleKey.Home));
        Assert.Equal(0, Viewer(m).Viewer.Top);
    }

    [Fact]
    public void The_viewer_follows_the_window_size()
    {
        var m = Send(Grid(0, 3, [1, "a", string.Join('\n', Enumerable.Range(1, 200).Select(i => "row " + i))]), Key(ConsoleKey.Enter));
        var (_, _, rows, columns) = CellViewerOverlay.Layout(m.Width, m.Height);
        Assert.Equal((rows, columns), (Viewer(m).Viewer.Height, Viewer(m).Viewer.Width));
        var smaller = m with { Width = 60, Height = 20 };
        var moved = Viewer(Send(smaller, Key(ConsoleKey.PageDown))).Viewer;
        Assert.Equal((CellViewerOverlay.Layout(60, 20).Rows, CellViewerOverlay.Layout(60, 20).Columns), (moved.Height, moved.Width));
    }

    [Fact]
    public void Y_and_Ctrl_C_copy_what_is_shown_and_shift_Y_the_raw_value_and_the_viewer_stays_open()
    {
        var m = Send(Grid(0, 3, [1, "a", "<r><a>1</a></r>"]), Key(ConsoleKey.Enter));
        var (after, cmd) = Step(m, Char('y'));
        Assert.Equal("<r>\n  <a>1</a>\n</r>", ClipboardOf(cmd));
        Assert.NotNull(after.Overlay);
        Assert.Equal("Copied value of note, row 1", Viewer(after).Note);
        Assert.Equal("<r>\n  <a>1</a>\n</r>", ClipboardOf(Step(m, Key(ConsoleKey.C, 'c', ctrl: true)).Cmd));
        Assert.Equal("<r><a>1</a></r>", ClipboardOf(Step(m, Char('Y')).Cmd));
        // Any other key takes the note away.
        Assert.Null(Viewer(Send(after, Key(ConsoleKey.DownArrow))).Note);
    }

    [Fact]
    public void Too_much_for_the_clipboard_says_so_in_the_dialog_and_copies_nothing()
    {
        var m = Send(Grid(0, 3, [1, "a", new string('x', KilnModel.ClipboardLimit + 1)]), Key(ConsoleKey.Enter));
        var (after, cmd) = Step(m, Char('y'));
        Assert.Null(ClipboardOf(cmd));
        Assert.True(Viewer(after).NoteIsError);
        Assert.Contains("Too much", Viewer(after).Note);
    }

    [Fact]
    public void Binary_copies_as_hex()
    {
        var m = Send(Grid(0, 3, [1, "a", new byte[] { 0xCA, 0xFE }]), Key(ConsoleKey.Enter));
        Assert.Equal(CellKind.Binary, Viewer(m).Content.Kind);
        Assert.Equal("0xCAFE", ClipboardOf(Step(m, Char('y')).Cmd));
    }

    [Fact]
    public void A_huge_value_opens_without_reading_it_all_into_the_window()
    {
        var huge = string.Join('\n', Enumerable.Repeat(new string('q', 120), 100_000));   // ~12 MB
        var m = Send(Grid(0, 3, [1, "a", huge]), Key(ConsoleKey.Enter));
        Assert.Equal(Viewer(m).Viewer.Height, Viewer(m).Viewer.Window().Count);
    }

    [Fact]
    public void The_palette_lists_it_and_the_help_bar_says_which_key()
    {
        var m = Send(Grid(), new OpenPaletteMsg());
        var entry = Assert.IsType<PaletteOverlay>(m.Overlay).State.Entries.Single(e => e.Description == "grid: view cell");
        Assert.Equal("enter", entry.Key);
    }

    [Fact]
    public void Vim_ex_cell_opens_it()
    {
        var m = Send(Grid(), new FocusPaneMsg(Keys.Pane.Editor));
        m = Send(m, new ToggleVimMsg());
        m = Send(m, Char(':'));
        m = Type(m, "cell");
        Assert.IsType<CellViewerOverlay>(Send(m, Key(ConsoleKey.Enter)).Overlay);
    }
}
