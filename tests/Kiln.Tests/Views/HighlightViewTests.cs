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

    /// <summary>
    /// Whether <paramref name="ansi"/>, a frame as the terminal receives it, switches reverse video on anywhere: an SGR
    /// sequence (<c>ESC [ … m</c>) with a 7 among its parameters. Colours are parameters too (<c>38;2;7;…</c>), so a 7 after
    /// a 38 or 48 is skipped with the rest of its colour.
    /// </summary>
    private static bool SendsReverse(string ansi)
    {
        for (var at = ansi.IndexOf("\e[", StringComparison.Ordinal); at >= 0; at = ansi.IndexOf("\e[", at + 2, StringComparison.Ordinal))
        {
            var end = at + 2;
            while (end < ansi.Length && (char.IsAsciiDigit(ansi[end]) || ansi[end] == ';')) end++;
            if (end >= ansi.Length || ansi[end] != 'm') continue;
            var parts = ansi[(at + 2)..end].Split(';');
            for (var i = 0; i < parts.Length; i++)
            {
                if (parts[i] is "38" or "48" or "58") i += i + 1 < parts.Length && parts[i + 1] == "5" ? 2 : 4;
                else if (parts[i] == "7") return true;
            }
        }
        return false;
    }

    [Fact]
    public void The_terminal_output_check_sees_reverse_video_and_not_a_colour_with_a_seven_in_it()
    {
        Assert.True(SendsReverse(Style.Default.Reverse().Render("x", ColorProfile.TrueColor)));
        Assert.True(SendsReverse(Style.Default.Bold().Reverse().Foreground(Color.FromHex("#FF0000")).Render("x", ColorProfile.TrueColor)));
        Assert.False(SendsReverse(Style.Default.Bold().Background(Color.FromHex("#070707")).Render("x", ColorProfile.TrueColor)));
        Assert.False(SendsReverse(Style.Default.Foreground(Color.FromHex("#FF0707")).Render("x", ColorProfile.TrueColor)));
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
                Assert.False(s.IsReverse);
            });
    }

    [Fact]
    public void A_chip_is_its_colour_as_a_background_with_text_that_reads_on_it()
    {
        var chip = Theming.ModeChip(ConsoleForge.Core.VimMode.Insert);
        Assert.Equal(Theming.Success.Fg, chip.Bg);
        Assert.NotNull(chip.Fg);
        Assert.NotEqual(chip.Bg, chip.Fg);
        Assert.False(chip.IsReverse);
        Assert.Equal(Theming.Error.Fg, Theming.EnvChip(ConnectionEnvironment.Prod).Bg);
        Assert.False(Theming.EnvChip(ConnectionEnvironment.Prod).IsReverse);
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
            // What the terminal is sent, not the styles the widgets asked for: the frame as the framework writes it.
            var frame = ConsoleForge.Core.ViewDescriptor.From((m with { Focus = focus }).View(), width: m.Width, height: m.Height, theme: Theming.Theme);
            Assert.False(SendsReverse(frame.Content), $"reverse video with {focus} focused");
        }

        // The check sees reverse video in a real frame: under 16 colours the grid's row falls back to it, as a List's does.
        var ansi = ConsoleForge.Core.ViewDescriptor.From((m with { Focus = Pane.Results }).View(), width: m.Width, height: m.Height, theme: Theming.Theme, colorProfile: ColorProfile.Ansi);
        Assert.True(SendsReverse(ansi.Content));
    }
}
