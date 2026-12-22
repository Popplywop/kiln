using Kiln.Results;

using static Kiln.Tests.Extras.Models;

namespace Kiln.Tests.Extras;

public class GridCopyTests
{
    private static KilnModel Grid(int row = 0, int column = 1) =>
        Send(WithResults(), new Kiln.FocusPaneMsg(Keys.Pane.Results)) is var m
            ? m with { Results = m.Results.WithCurrent(m.Results.CurrentSet! with { Grid = m.Results.CurrentSet!.Grid.MoveTo(row, column) }) }
            : m;

    private static string? Clip(KilnModel m, char key, out KilnModel after)
    {
        var (model, cmd) = Step(m, Char(key));
        after = model;
        return ClipboardOf(cmd);
    }

    // ── What is copied ───────────────────────────────────────────────────────

    [Fact]
    public void Y_copies_the_cell_under_the_cursor_whole()
    {
        Assert.Equal("likes, commas", Clip(Grid(0, 3), 'y', out var after));
        Assert.Equal("Copied cell note, row 1", after.Notice);
        // A NULL is what the grid shows.
        Assert.Equal("NULL", Clip(Grid(1, 3), 'y', out _));
        // One cell is copied as it is, unquoted.
        Assert.Equal("Bob \"B\"", Clip(Grid(1, 2), 'y', out _));
    }

    [Fact]
    public void On_the_row_number_column_the_cell_is_the_row_number()
    {
        Assert.Equal("3", Clip(Grid(2, 0), 'y', out _));
    }

    [Fact]
    public void Ctrl_C_still_copies_the_row_and_a_cell_with_a_line_break_stays_one_cell()
    {
        var (after, cmd) = Step(Grid(2, 1), Key(ConsoleKey.C, 'c', ctrl: true));
        Assert.Equal("3\tCy\t\"two\nlines\"", ClipboardOf(cmd));
        Assert.Equal("Copied row 3", after.Notice);
    }

    [Fact]
    public void Shift_Y_copies_the_row_with_the_column_names_above_it()
    {
        Assert.Equal("id\tname\tnote\n1\tAnn\tlikes, commas", Clip(Grid(0), 'Y', out var after));
        Assert.Equal("Copied row 1 with headers", after.Notice);
    }

    [Fact]
    public void C_copies_the_column_one_value_per_line_and_shift_C_adds_the_name()
    {
        Assert.Equal("Ann\n\"Bob \"\"B\"\"\"\nCy", Clip(Grid(0, 2), 'c', out var after));
        Assert.Equal("Copied column name (3 values)", after.Notice);
        Assert.Equal("name\nAnn\n\"Bob \"\"B\"\"\"\nCy", Clip(Grid(0, 2), 'C', out _));
    }

    [Fact]
    public async Task The_whole_set_is_one_palette_entry_away_as_tsv_with_headers()
    {
        var m = Send(Grid(), new Kiln.OpenPaletteMsg());
        var entry = Assert.IsType<PaletteOverlay>(m.Overlay).State.Entries.Single(e => e.Description.StartsWith("grid: copy all rows", StringComparison.Ordinal));
        var msg = await entry.Command();
        var (_, cmd) = Step(Grid(), msg!);
        Assert.StartsWith("id\tname\tnote\r\n1\tAnn\tlikes, commas\r\n", ClipboardOf(cmd));
    }

    // ── When ─────────────────────────────────────────────────────────────────

    [Fact]
    public void The_letters_are_keys_only_with_the_grid_focused_and_otherwise_palette_entries()
    {
        var editor = Send(Grid(), new Kiln.FocusPaneMsg(Keys.Pane.Editor));
        // In the editor 'y' types a letter.
        Assert.Equal("select * from ty", Send(Send(editor, new Kiln.FocusPaneMsg(Keys.Pane.Editor)) with { Editor = editor.Editor.WithCursorAt(15) }, Char('y')).Editor.FullText);

        var palette = Assert.IsType<PaletteOverlay>(Send(editor, new Kiln.OpenPaletteMsg()).Overlay).State.Entries;
        Assert.Contains(palette, e => e.Description == "grid: copy cell" && e.Key == "");
        var inGrid = Assert.IsType<PaletteOverlay>(Send(Grid(), new Kiln.OpenPaletteMsg()).Overlay).State.Entries;
        Assert.Contains(inGrid, e => e.Description == "grid: copy cell" && e.Key == "y");
    }

    [Fact]
    public void On_the_messages_tab_there_is_no_grid_to_copy_from()
    {
        var m = Send(Grid(), new Kiln.ToggleResultsTabMsg());
        var (after, cmd) = Step(m, Char('y'));
        Assert.Null(ClipboardOf(cmd));
        // The grid's keys belong to the grid tab only, so on Messages `y` is not a grid key at all.
        Assert.DoesNotContain("Copied", after.Notice ?? "");
    }

    [Fact]
    public void Enter_on_the_messages_tab_is_not_the_cell_viewer()
    {
        var m = Send(Grid(), new Kiln.ToggleResultsTabMsg());
        var after = Send(m, new ConsoleForge.Core.KeyMsg(ConsoleKey.Enter, '\r'));
        Assert.IsNotType<CellViewerOverlay>(after.Overlay);
    }

    [Fact]
    public void A_column_too_big_for_the_clipboard_says_so_instead_of_sending_it()
    {
        var rows = Enumerable.Range(0, 20_000).Select(i => new object?[] { i, new string('x', 40), "n" }).ToArray();
        var m = WithResults(rows: rows);
        var (after, cmd) = Step(m with { Results = m.Results.WithCurrent(m.Results.CurrentSet! with { Grid = m.Results.CurrentSet!.Grid.MoveTo(0, 2) }) }, Char('c'));
        Assert.Null(ClipboardOf(cmd));
        Assert.True(after.NoticeIsError);
        Assert.Contains("Alt+E", after.Notice);
    }

    [Fact]
    public void The_copy_text_is_pure()
    {
        var set = WithResults().Results.CurrentSet!;
        Assert.Equal("Ann", GridCopy.Cell(set, 0, 1));
        Assert.Equal("1\tAnn\tlikes, commas", GridCopy.Row(set, 0, headers: false));
    }
}
