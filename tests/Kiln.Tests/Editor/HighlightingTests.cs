using Kiln.Editor;

namespace Kiln.Tests.Editor;

public class HighlightingTests
{
    [Fact]
    public void Styled_lines_match_the_buffer_line_for_line()
    {
        const string script = "-- c\nSELECT 'a\nb' AS x, 1\n/* block\ncomment */\nFROM t";
        var lines = Highlighting.Compute(script);
        Assert.Equal(script.Split('\n'), lines.Select(l => l.PlainText));
    }

    [Fact]
    public void Keywords_strings_comments_and_numbers_get_styles_and_identifiers_do_not()
    {
        var line = Highlighting.Compute("SELECT 1 FROM t -- x")[0];
        var styled = line.Spans.Where(s => !s.Style.Equals(ConsoleForge.Styling.Style.Default)).Select(s => s.Text.Trim()).ToList();
        Assert.Contains("SELECT", styled);
        Assert.Contains("1", styled);
        Assert.Contains("-- x", styled);
        Assert.DoesNotContain("t", styled);
    }

    [Fact]
    public void A_comment_spanning_lines_is_styled_on_every_line()
    {
        var lines = Highlighting.Compute("/* a\nb\nc */");
        Assert.All(lines, l => Assert.All(l.Spans, s => Assert.NotEqual(ConsoleForge.Styling.Style.Default, s.Style)));
    }

    [Fact]
    public void Empty_text_gives_one_empty_line()
    {
        Assert.Single(Highlighting.Compute(""));
    }
}
