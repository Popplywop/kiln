using Kiln.Data.Snippets;

namespace Kiln.Tests.Snippets;

public class SnippetParserTests
{
    private static IReadOnlyList<SnippetPart> Parts(string body) => SnippetParser.Parse(body).Parts;

    [Fact]
    public void Plain_text_is_one_literal()
    {
        Assert.Equal([new LiteralPart("SELECT 1")], Parts("SELECT 1"));
    }

    [Fact]
    public void Placeholders_with_and_without_defaults()
    {
        Assert.Equal(
            [new LiteralPart("A "), new StopPart(1, "table"), new LiteralPart(" B "), new StopPart(2, null), new LiteralPart(" C "), new StopPart(3, null), new StopPart(0, null)],
            Parts("A ${1:table} B $2 C ${3}$0"));
    }

    [Fact]
    public void A_default_may_be_empty_or_hold_punctuation()
    {
        Assert.Equal([new StopPart(1, ""), new StopPart(2, "@p INT = NULL")], Parts("${1:}${2:@p INT = NULL}"));
    }

    [Fact]
    public void Multi_digit_numbers_are_one_number()
    {
        Assert.Equal([new StopPart(12, null), new LiteralPart("3")], Parts("${12}3"));
        Assert.Equal([new StopPart(10, null)], Parts("$10"));
    }

    [Fact]
    public void Escapes_give_the_character_itself()
    {
        Assert.Equal([new LiteralPart("$1 \\ }")], Parts(@"\$1 \\ \}"));
        Assert.Equal([new StopPart(1, "a}b$c\\d")], Parts(@"${1:a\}b\$c\\d}"));
    }

    [Fact]
    public void Other_backslashes_are_kept_for_paths_and_strings()
    {
        Assert.Equal([new LiteralPart(@"N'C:\temp\x'")], Parts(@"N'C:\temp\x'"));
    }

    [Theory]
    [InlineData("$IDENTITY")]
    [InlineData("price $")]
    [InlineData("$ 1")]
    [InlineData("${x}")]
    [InlineData("${1:never closed")]
    [InlineData("${1")]
    [InlineData("$99999999999")]
    public void A_dollar_that_is_not_a_placeholder_is_text(string body)
    {
        Assert.Equal([new LiteralPart(body)], Parts(body));
    }

    [Fact]
    public void A_placeholder_inside_a_default_is_not_supported_the_first_close_ends_the_default()
    {
        // Documented limit: no nesting. The default ends at the first unescaped brace and the second one is text.
        Assert.Equal([new StopPart(1, "a ${2:b"), new LiteralPart("}")], Parts("${1:a ${2:b}}"));
    }

    [Fact]
    public void An_empty_body_has_no_parts()
    {
        Assert.Empty(Parts(""));
    }
}
