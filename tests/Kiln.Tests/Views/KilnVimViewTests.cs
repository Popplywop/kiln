using ConsoleForge.Core;

using Kiln.Connection;
using Kiln.Editor;

namespace Kiln.Tests.Views;

public class KilnVimViewTests
{
    private static KilnModel Model(string text = "select 1", bool vim = true) =>
        (KilnModel.Start(new ConnectState(), EditorState.Open("demo.sql", text).WithVim(vim)) with
        {
            Screen = Screen.Main,
            Info = new SessionInfo("srv", "master", 55),
            Width = 80,
            Height = 24,
        }).Relayout();

    private static KilnModel Keys(KilnModel m, string keys) =>
        keys.Aggregate(m, (acc, ch) => (KilnModel)acc.Update(ch == '\n' ? new KeyMsg(ConsoleKey.Enter, '\r') : new KeyMsg(ConsoleKey.A, ch)).Model);

    private static string[] Draw(KilnModel m) => TextScreen.Draw(m.View(), m.Width, m.Height);

    [Fact]
    public void The_status_bar_names_the_mode()
    {
        var m = Model();
        Assert.Contains("NORMAL", Draw(m)[^2]);
        Assert.Contains("INSERT", Draw(Keys(m, "i"))[^2]);
        Assert.Contains("VISUAL", Draw(Keys(m, "v"))[^2]);
        Assert.DoesNotContain("NORMAL", string.Join('\n', Draw(Model(vim: false))));
    }

    [Fact]
    public void The_status_bar_shows_the_half_typed_command_and_vims_own_message()
    {
        var m = Keys(Model(), "2d");
        Assert.Contains("NORMAL 2d", Draw(m)[^2]);

        var missed = Keys(Model(), "/zzz\n");
        Assert.Contains("E486: Pattern not found: zzz", Draw(missed)[^2]);
    }

    [Fact]
    public void The_colon_line_takes_the_bottom_row_in_place_of_the_help_bar_and_has_the_cursor()
    {
        var m = Keys(Model(), ":wq");
        var (screen, cursor) = TextScreen.DrawWithCursor(m.View(), m.Width, m.Height);
        Assert.StartsWith(":wq", screen[^1]);
        Assert.DoesNotContain("quit", screen[^1]);
        // Cursor on the bottom row after ":wq", not in the text.
        Assert.Equal(m.Height - 1, cursor?.Row);
        Assert.Equal(3, cursor?.Col);

        var search = Keys(Model(), "/sel");
        Assert.StartsWith("/sel", Draw(search)[^1]);
    }

    [Fact]
    public void The_help_bar_comes_back_when_the_line_is_left()
    {
        var m = Keys(Model(), ":x");
        m = (KilnModel)m.Update(new KeyMsg(ConsoleKey.Escape, null)).Model;
        Assert.Contains("insert", Draw(m)[^1]);
    }

    [Fact]
    public void The_text_cursor_follows_the_mode()
    {
        static ConsoleForge.Layout.CursorShape? Shape(KilnModel m)
        {
            return TextScreen.DrawWithCursor(m.View(), m.Width, m.Height).Cursor?.Shape;
        }

        var m = Model();
        Assert.Equal(ConsoleForge.Layout.CursorShape.Block, Shape(m));
        Assert.Equal(ConsoleForge.Layout.CursorShape.Bar, Shape(Keys(m, "i")));
    }

    [Fact]
    public void A_visual_selection_is_drawn()
    {
        var m = Keys(Model("select 1"), "vll");
        var screen = TextScreen.Paint(m.View(), m.Width, m.Height, ConsoleForge.Styling.Theme.Dark);
        var row = Array.FindIndex(screen.Lines, l => l.Contains("select 1"));
        var col = screen.Lines[row].IndexOf("select 1", StringComparison.Ordinal);
        // From the anchor up to the cursor: the first two characters, not the rest.
        Assert.NotEqual(screen.StyleAt(col, row), screen.StyleAt(col + 5, row));
        Assert.Equal(screen.StyleAt(col, row), screen.StyleAt(col + 1, row));
        // The cell under the cursor is the terminal's block cursor, not part of the drawn highlight.
    }
}
