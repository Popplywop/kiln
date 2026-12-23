using ConsoleForge.Styling;
using ConsoleForge.Widgets;

using Kiln.Views;

namespace Kiln.Tests.Views;

/// <summary>The rows Kiln draws itself mark their selected row as the framework's lists do, at every colour profile.</summary>
public class RowBlockTests
{
    private static readonly StyledText[] Lines =
    [
        new([new StyledSpan("alpha", Theming.Accent), new StyledSpan(" one")]),
        new([new StyledSpan("beta", Theming.Accent), new StyledSpan(" two")]),
    ];

    private static TextScreen Paint(RowBlock block, ColorProfile profile = ColorProfile.TrueColor) =>
        TextScreen.Paint(block, 20, 2, Theming.Theme, profile);

    [Fact]
    public void The_selected_row_has_the_themes_row_background_under_its_own_colours()
    {
        var active = Paint(new RowBlock(Lines, 1, Active: true));
        Assert.Equal(Theming.Theme.SelectedRowStyle.Bg, active.StyleAt(0, 1).Bg);
        Assert.Equal(Theming.Theme.SelectedRowStyle.Bg, active.StyleAt(6, 1).Bg);
        Assert.Equal(Theming.Accent.Fg, active.StyleAt(0, 1).Fg);
        Assert.Null(active.StyleAt(0, 0).Bg);
        Assert.False(active.AnyReverse);

        var idle = Paint(new RowBlock(Lines, 1, Active: false));
        Assert.Equal(Theming.Theme.SelectedRowInactiveStyle.Bg, idle.StyleAt(0, 1).Bg);
    }

    [Fact]
    public void No_row_is_marked_for_minus_one()
    {
        var screen = Paint(new RowBlock(Lines, -1, Active: true));
        Assert.Null(screen.StyleAt(0, 0).Bg);
        Assert.Null(screen.StyleAt(0, 1).Bg);
    }

    [Theory]
    [InlineData(ColorProfile.TrueColor, true)]
    [InlineData(ColorProfile.Ansi256, false)]
    [InlineData(ColorProfile.Ansi, true)]
    [InlineData(ColorProfile.Ansi, false)]
    [InlineData(ColorProfile.NoColor, true)]
    public void It_marks_its_row_as_a_List_does_at_the_same_profile(ColorProfile profile, bool active)
    {
        var rows = Paint(new RowBlock(Lines, 0, active), profile).StyleAt(0, 0);
        var expected = Theming.Theme.ResolveSelectedRow(active, profile);
        Assert.Equal(expected.Bg, rows.Bg);
        Assert.Equal(expected.IsReverse, rows.IsReverse);
        Assert.Equal(profile < ColorProfile.Ansi256, rows.IsReverse);

        // And a List, focused or not, draws the same row.
        var widget = TextScreen.Paint(new List(["alpha"], 0) { HasFocus = active, FocusKey = "list", PaddingLeft = 0 }, 20, 1, Theming.Theme, profile);
        Assert.Equal(widget.StyleAt(0, 0).Bg, rows.Bg);
        Assert.Equal(widget.StyleAt(0, 0).IsReverse, rows.IsReverse);
    }
}
