using ConsoleForge.Styling;

using Kiln.Connection;
using Kiln.Data.Connections;
using Kiln.Data.Execution;
using Kiln.Editor;
using Kiln.Keys;
using Kiln.Settings;
using Kiln.Views;

using static Kiln.Tests.Buffers.BufferTests;
using static Kiln.Tests.Connections.BufferConnectionTests;
using static Kiln.Tests.Connections.ChangeConnectionTests;

namespace Kiln.Tests.Views;

/// <summary>Kiln's highlights are the theme's backgrounds, as in Vim, never reverse video.</summary>
public class HighlightViewTests
{
    private static readonly ColumnInfo[] Columns = [new(0, "id", "int", 4, 10, 0, false), new(1, "name", "nvarchar", 20, null, null, true)];

    [Fact]
    public void The_reverse_check_sees_reverse_video()
    {
        Assert.True(TextScreen.IsReverse(Style.Default.Reverse()));
        Assert.True(TextScreen.IsReverse(Style.Default.Bold().Reverse().Foreground(Color.FromHex("#FF0000"))));
        Assert.False(TextScreen.IsReverse(Style.Default.Bold().Background(Color.FromHex("#FF0000"))));
    }

    [Fact]
    public void Kiln_runs_with_a_theme_that_sets_every_highlight_as_a_background()
    {
        var t = Theming.Theme;
        Assert.All(
            [t.SelectionStyle, t.SearchMatchStyle, t.CurrentSearchMatchStyle, t.CursorLineStyle, t.SelectedRowStyle, t.SelectedRowInactiveStyle, t.SelectedCellStyle],
            s =>
            {
                Assert.NotNull(s.Bg);
                Assert.False(TextScreen.IsReverse(s));
            });
    }

    [Fact]
    public void A_chip_is_its_colour_as_a_background_with_text_that_reads_on_it()
    {
        var chip = Theming.ModeChip(ConsoleForge.Core.VimMode.Insert);
        Assert.Equal(Theming.Success.Fg, chip.Bg);
        Assert.NotNull(chip.Fg);
        Assert.NotEqual(chip.Bg, chip.Fg);
        Assert.False(TextScreen.IsReverse(chip));
        Assert.Equal(Theming.Error.Fg, Theming.EnvChip(ConnectionEnvironment.Prod).Bg);
        Assert.False(TextScreen.IsReverse(Theming.EnvChip(ConnectionEnvironment.Prod)));
    }

    [Fact]
    public void Nothing_on_a_busy_main_screen_is_drawn_in_reverse_video()
    {
        // Two buffers (a chip for the one in front), a prod connection (its chip), Vim (the mode chip), a grid with a
        // cursor, and a find with matches: every place Kiln used to reverse.
        var m = WithSession(out _);
        m = NewBuffer(m) with
        {
            Opener = new SessionOpener(Local, "local", ConnectionEnvironment.Prod),
            StoredSettings = new KilnSettings { Autocomplete = false },
            Width = 140,
            Height = 40,
        };
        m = (m with { Editor = EditorState.Open(null, "select id from t\nselect name from t") }).Relayout();
        m = WithRun(m);
        m = Send(m, new QueryEventMsg(1, new ResultSetStarted(0, 0, Columns)));
        m = Send(m, new QueryEventMsg(1, new RowsReceived(0, 0, [new object?[] { 1, "ada" }, new object?[] { 2, "bob" }])));
        m = Send(m, Key(ConsoleKey.F, 'f', ctrl: true));
        m = Type(m, "select");
        m = m with { Editor = m.Editor.WithVim(true) };

        foreach (var focus in new[] { Pane.Editor, Pane.Results })
        {
            var screen = TextScreen.Paint((m with { Focus = focus }).View(), m.Width, m.Height, Theming.Theme);
            Assert.False(screen.AnyReverse, $"reverse video with {focus} focused");
        }
    }
}
