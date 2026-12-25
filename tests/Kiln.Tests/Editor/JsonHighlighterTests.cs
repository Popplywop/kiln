using Kiln.Data.Scripting;
using Kiln.Editor;

namespace Kiln.Tests.Editor;

public class JsonHighlighterTests
{
    private static string[] Tokens(string text) => [.. JsonHighlighter.Tokenize(text).Select(t => $"{t.Kind}:{text.Substring(t.Start, t.Length)}")];

    [Fact]
    public void Names_values_and_comments_are_told_apart() => Assert.Equal(
    [
        "Comment:// top", "Operator:{", "Variable:\"a\\\"b\"", "Comment:/* : */", "Operator::", "String:\"x\"", "Operator:,",
        "Variable:\"n\"", "Operator::", "Operator:[", "Number:-1.5e+3", "Operator:,", "Keyword:true", "Operator:,", "Keyword:null", "Operator:]", "Operator:}",
    ], Tokens("// top\n{ \"a\\\"b\" /* : */ : \"x\", \"n\": [-1.5e+3, true, null] }"));

    [Fact]
    public void Text_that_is_half_typed_keeps_the_colours_of_the_lines_after_it() => Assert.Equal(
        ["Operator:{", "String:\"vim", "Variable:\"mouse\"", "Operator::", "Other:fals", "Operator:}"],
        Tokens("{\n\"vim\n\"mouse\": fals\n}"));

    [Theory]
    [InlineData("\"")]
    [InlineData("\"\\")]
    [InlineData("/")]
    [InlineData("/*")]
    [InlineData("-")]
    [InlineData("\"a\\\n:")]
    [InlineData("@ # é 😀")]
    public void Any_text_is_covered_without_overlap(string text)
    {
        var at = 0;
        foreach (var t in JsonHighlighter.Tokenize(text))
        {
            Assert.True(t.Start >= at && t.Length > 0 && t.Start + t.Length <= text.Length);
            Assert.True(string.IsNullOrWhiteSpace(text[at..t.Start]));
            at = t.Start + t.Length;
        }
        Assert.True(string.IsNullOrWhiteSpace(text[at..]));
    }
}
