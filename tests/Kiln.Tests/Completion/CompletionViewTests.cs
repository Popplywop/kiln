using ConsoleForge.Core;
using ConsoleForge.Styling;

using Kiln.Completion;
using Kiln.Keys;
using Kiln.Tests.Views;
using Kiln.Views;

using static Kiln.Tests.Buffers.BufferTests;

namespace Kiln.Tests.Completion;

/// <summary>Where the completion list is drawn.</summary>
public class CompletionViewTests
{
    private static KilnModel Typed(string text, int width = 100, int height = 24)
    {
        var m = InMain(text) with
        {
            Width = width,
            Height = height,
            Schemas = System.Collections.Immutable.ImmutableDictionary<string, Kiln.Completion.SchemaEntry>.Empty
                .SetItem(KilnModel.SchemaKey("srv", "master"), new Kiln.Completion.SchemaEntry(TestSchema.Snapshot)),
            // The explorer would push the editor right; where the word is on screen is not what is tested.
            StoredSettings = new Kiln.Settings.KilnSettings { Autocomplete = true, Explorer = new Kiln.Settings.ExplorerSettings { Visible = false } },
        };
        m = Frame.Settle(m.Relayout());
        return Frame.Settle(m with { Editor = m.Editor.WithCursorAt(text.Length) });
    }

    private static string[] Draw(KilnModel m) => TextScreen.DrawLaidOut(m.View(), m.Width, m.Height);

    [Fact]
    public void The_list_hangs_below_the_cursor_with_its_labels_under_the_word()
    {
        var m = Frame.Settle(Send(Typed("SELECT * FROM "), Key(ConsoleKey.C, 'C')));
        m = Frame.Settle(Send(m, Key(ConsoleKey.U, 'u')));
        Assert.NotNull(m.ActiveCompletion);

        var screen = Draw(m);
        var word = screen[1].IndexOf("Cu", StringComparison.Ordinal);
        Assert.True(word > 0, screen[1]);

        // Rounded border, one row under the text; the label starts in the word's column.
        Assert.Equal('╭', screen[2][word - 4]);
        var row = screen[3];
        Assert.Equal('│', row[word - 4]);
        Assert.Equal("t Customer", row.Substring(word - 2, 10));
        Assert.Contains("Sales · table", row);
        Assert.Equal('╰', screen[4][word - 4]);
    }

    [Fact]
    public void The_list_is_not_drawn_when_it_is_closed()
    {
        var m = Typed("SELECT * FROM Cu");
        Assert.DoesNotContain(Draw(m), l => l.Contains("Sales · table"));
    }

    [Fact]
    public void The_picked_row_is_drawn_reversed_and_the_detail_dimmed()
    {
        var m = Frame.Settle(Send(Send(Typed("SELECT * FROM "), Key(ConsoleKey.S, 'S')), Key(ConsoleKey.A, 'a')));
        var screen = TextScreen.PaintLaidOut(m.View(), m.Width, m.Height, Theme.Dark);
        var row = Array.FindIndex(screen.Lines, l => l.Contains("s Sales") && l.Contains("schema"));
        Assert.True(row >= 0, string.Join('\n', screen.Lines));

        var label = screen.Lines[row].IndexOf("Sales", StringComparison.Ordinal);
        var detail = screen.Lines[row].IndexOf("schema", StringComparison.Ordinal);
        Assert.NotEqual(screen.StyleAt(label, row), screen.StyleAt(detail, row));
    }

    [Fact]
    public void Near_the_bottom_of_the_screen_the_list_flips_above_the_cursor()
    {
        // Thirty lines in an editor that fills the screen: the cursor is on the last row and there is no room below.
        var text = string.Join('\n', Enumerable.Range(1, 29).Select(i => "-- line " + i)) + "\nSELECT ";
        var m = Typed(text, height: 16) with { Maximized = Pane.Editor };
        m = Frame.Settle(m.Relayout());
        m = Frame.Settle(m with { Editor = m.Editor.WithCursorAt(0) });
        // End of the script, which scrolls the cursor into the last row the editor shows.
        m = Frame.Settle(Send(m, Key(ConsoleKey.End, '\0', ctrl: true)));
        m = Frame.Settle(Send(m, Key(ConsoleKey.Spacebar, ' ', ctrl: true)));
        Assert.NotNull(m.ActiveCompletion);

        var screen = Draw(m);
        var cursorRow = Array.FindIndex(screen, l => l.Contains("SELECT "));
        Assert.True(cursorRow >= 0);

        var boxTop = Enumerable.Range(0, screen.Length).Where(r => screen[r].Skip(3).Contains('╭')).ToList();
        Assert.NotEmpty(boxTop);
        var popupTop = boxTop.First(r => r < cursorRow);
        var popupBottom = Enumerable.Range(popupTop, cursorRow - popupTop).FirstOrDefault(r => screen[r].Skip(3).Contains('╰'));
        Assert.True(popupBottom > popupTop, "the list's box must close above the cursor row");
        Assert.True(popupBottom < cursorRow);
    }

    [Fact]
    public void The_list_is_at_most_ten_rows_and_fifty_columns()
    {
        var m = Frame.Settle(Send(Typed("SELECT "), Key(ConsoleKey.Spacebar, ' ', ctrl: true)));
        Assert.True(m.ActiveCompletion!.Items.Count > 10);

        var screen = Draw(m);
        var top = Array.FindIndex(screen, l => l.Skip(5).Contains('╭'));
        var bottom = Array.FindIndex(screen, top + 1, l => l.Skip(5).Contains('╰'));
        Assert.Equal(CompletionState.Rows, bottom - top - 1);

        var left = screen[top].IndexOf('╭', 5);
        var right = screen[top].IndexOf('╮', left);
        Assert.True(right - left + 1 <= CompletionState.MaxWidth);
    }

    [Fact]
    public void A_dialog_takes_the_list_away()
    {
        var m = Frame.Settle(Send(Send(Typed("SELECT * FROM "), Key(ConsoleKey.C, 'C')), Key(ConsoleKey.U, 'u')));
        var palette = Send(m, new OpenPaletteMsg());
        Assert.DoesNotContain(Draw(palette), l => l.Contains("Sales · table"));
    }

    [Fact]
    public void A_loading_row_and_a_database_are_drawn_with_their_markers()
    {
        var m = Typed("SELECT * FROM ");
        m = m with { Schemas = m.Schemas.SetItem(KilnModel.SchemaKey("srv", "master"), new Kiln.Completion.SchemaEntry(MultiPartCompletionTests.Local)) };
        var (opened, _) = Step(m, Key(ConsoleKey.Spacebar, ' ', ctrl: true));
        Assert.Contains(Draw(Frame.Settle(opened)), l => l.Contains("d AdventureWorks2022") && l.Contains("database"));
        Assert.Contains(Draw(Frame.Settle(opened)), l => l.Contains("l LS1") && l.Contains("linked server"));

        var waiting = Frame.Settle(Type(m, "AdventureWorks2022."));
        Assert.Equal(["loading…"], waiting.ActiveCompletion!.Items.Select(i => i.Label));
        Assert.Contains(Draw(waiting), l => l.Contains("… loading…"));
        // Nothing to pick, so no row is marked: the pick itself is "no row", not a row the view hides.
        Assert.Equal(-1, waiting.ActiveCompletion!.Pick.SelectedIndex);
    }
}
