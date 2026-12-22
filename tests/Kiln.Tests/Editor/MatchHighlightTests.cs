using ConsoleForge.Styling;

using Kiln.Editor;

namespace Kiln.Tests.Editor;

public class MatchHighlightTests
{
    private static readonly Style Keyword = Style.Default.Foreground(Color.FromHex("#0000FF")).Bold();
    private static readonly Style Hit = Style.Default.Background(Color.FromHex("#FFFF00"));
    private static readonly Style Current = Style.Default.Background(Color.FromHex("#FF8800")).Bold();

    private static MatchHighlight Over(string[] lines, IReadOnlyList<StyledText>? syntax, string query, int current = -1) =>
        new(lines, syntax, TextSearch.FindAll(lines, query, default), current, Hit, Current);

    [Fact]
    public void Lines_without_a_match_are_the_syntax_line_unchanged()
    {
        var syntax = new[] { StyledText.Of(new StyledSpan("select", Keyword), " 1") };
        var lines = Over(["select 1", "x"], syntax, "zzz");
        Assert.Same(syntax[0], lines[0]);
        Assert.Equal(StyledText.Empty, lines[1]); // no syntax for it, so nothing to add
    }

    [Fact]
    public void A_match_is_cut_out_of_a_plain_line()
    {
        var line = Over(["a foo b"], null, "foo")[0];
        Assert.Equal("a foo b", line.PlainText);
        Assert.Equal(["a ", "foo", " b"], line.Spans.Select(s => s.Text));
        Assert.Equal(Hit, line.Spans[1].Style);
    }

    [Fact]
    public void The_match_keeps_the_syntax_colour_under_it_and_the_rest_keeps_its_own()
    {
        var syntax = new[] { StyledText.Of(new StyledSpan("select", Keyword), " x ", new StyledSpan("select", Keyword)) };
        var line = Over(["select x select"], syntax, "ele")[0];
        Assert.Equal("select x select", line.PlainText);
        // s | ele | ct | " x " | s | ele | ct
        Assert.Equal(["s", "ele", "ct", " x ", "s", "ele", "ct"], line.Spans.Select(s => s.Text));
        Assert.Equal(Keyword, line.Spans[0].Style);
        Assert.Equal(Hit.Inherit(Keyword), line.Spans[1].Style);
        Assert.Equal(Keyword.Fg, line.Spans[1].Style.Fg); // the colour of the keyword shows through
        Assert.Equal(Hit.Bg, line.Spans[1].Style.Bg);
        Assert.Equal(Style.Default, line.Spans[3].Style);
    }

    [Fact]
    public void A_match_across_two_syntax_spans_is_cut_in_both()
    {
        var syntax = new[] { StyledText.Of(new StyledSpan("ab", Keyword), "cd") };
        var line = Over(["abcd"], syntax, "bc")[0];
        Assert.Equal(["a", "b", "c", "d"], line.Spans.Select(s => s.Text));
        Assert.Equal(Hit.Inherit(Keyword), line.Spans[1].Style);
        Assert.Equal(Hit, line.Spans[2].Style);
    }

    [Fact]
    public void The_current_match_has_its_own_style()
    {
        var lines = Over(["x x"], null, "x", current: 1);
        Assert.Equal(Hit, lines[0].Spans[0].Style);
        Assert.Equal(Current, lines[0].Spans[2].Style);
    }

    [Fact]
    public void Stale_syntax_for_a_line_is_ignored()
    {
        var syntax = new[] { StyledText.Of(new StyledSpan("old text", Keyword)) };
        var line = Over(["new foo"], syntax, "foo")[0];
        Assert.Equal("new foo", line.PlainText);
        Assert.DoesNotContain(line.Spans, s => s.Style.Fg is not null);
    }

    [Fact]
    public void Only_the_lines_asked_for_are_built()
    {
        var lines = Enumerable.Repeat("foo bar foo", 3000).ToArray();
        var view = Over(lines, null, "foo");
        Assert.Equal(3000, view.Count);
        Assert.Equal("foo bar foo", view[2999].PlainText);
        Assert.Equal(3, view[1500].Spans.Count);
    }
}
