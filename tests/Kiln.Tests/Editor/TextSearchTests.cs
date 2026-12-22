using Kiln.Editor;

namespace Kiln.Tests.Editor;

public class TextSearchTests
{
    private static IReadOnlyList<Match> Find(string text, string query, bool matchCase = false, bool wholeWord = false) =>
        TextSearch.FindAll(text.Split('\n'), query, new SearchOptions(matchCase, wholeWord));

    private static string Show(IEnumerable<Match> matches) => string.Join(" ", matches.Select(m => $"{m.Row}:{m.Col}+{m.Length}"));

    [Fact]
    public void Finds_every_occurrence_in_text_order()
    {
        Assert.Equal("0:0+3 0:8+3 2:4+3", Show(Find("foo bar foo\nnone\nxyz foo", "foo")));
    }

    [Fact]
    public void An_empty_query_matches_nothing()
    {
        Assert.Empty(Find("abc", ""));
        Assert.Empty(Find("", "a"));
    }

    [Fact]
    public void Case_is_ignored_unless_asked_for()
    {
        Assert.Equal("0:0+6", Show(Find("SELECT x", "select")));
        Assert.Empty(Find("SELECT x", "select", matchCase: true));
        Assert.Equal("0:0+6", Show(Find("SELECT x", "SELECT", matchCase: true)));
    }

    [Fact]
    public void Matches_do_not_overlap()
    {
        Assert.Equal("0:0+2 0:2+2", Show(Find("aaaa", "aa")));
        Assert.Equal("0:0+2", Show(Find("aaa", "aa")));
        Assert.Equal("0:0+3", Show(Find("ababab", "aba"))); // the aba at column 2 overlaps the first, so it is not a second match
    }

    [Fact]
    public void Whole_word_rejects_matches_inside_identifiers()
    {
        Assert.Equal("0:13+2", Show(Find("select id_x, id from t", "id", wholeWord: true)));
        Assert.Empty(Find("xid idx _id id1", "id", wholeWord: true));
        Assert.Equal("0:0+2 0:4+2", Show(Find("id (id)", "id", wholeWord: true)));
    }

    [Fact]
    public void Whole_word_needs_a_boundary_only_next_to_a_word_character_of_the_query()
    {
        Assert.Equal("0:4+3", Show(Find("set @id = 1", "@id", wholeWord: true)));
        Assert.Single(Find("x@id", "@id", wholeWord: true)); // the query starts with @, so nothing is demanded before it
        Assert.Empty(Find("@idx", "@id", wholeWord: true));
    }

    [Fact]
    public void Unicode_letters_fold_and_columns_count_utf16_units()
    {
        Assert.Equal("0:5+5", Show(Find("café ÉCOLE", "école")));
        Assert.Single(Find("naïve", "NAÏVE"));
        // An astral character takes two UTF-16 units, so the match after it starts at column 3.
        var emoji = Find("😀 x", "x");
        Assert.Equal(new Match(0, 3, 1), emoji[0]);
        // A letter outside the BMP is a word character for whole-word.
        Assert.Empty(Find("𝒜x", "x", wholeWord: true));
        Assert.Single(Find("😀x", "x", wholeWord: true));
    }

    [Fact]
    public void A_match_never_crosses_a_line()
    {
        Assert.Empty(Find("ab\ncd", "bc"));
    }

    [Fact]
    public void The_list_is_cut_at_the_limit()
    {
        Assert.Equal(3, TextSearch.FindAll([new string('a', 100)], "a", default, limit: 3).Count);
    }

    [Fact]
    public void Stepping_finds_the_next_and_previous_match_and_says_when_there_is_none()
    {
        var m = Find("a a a\nb a", "a"); // 0:0 0:2 0:4 1:2
        Assert.Equal(1, TextSearch.FirstFrom(m, 0, 1));
        Assert.Equal(1, TextSearch.FirstFrom(m, 0, 2));
        Assert.Equal(2, TextSearch.FirstFrom(m, 0, 2, after: true));
        Assert.Equal(3, TextSearch.FirstFrom(m, 1, 0));
        Assert.Equal(-1, TextSearch.FirstFrom(m, 1, 3));
        Assert.Equal(-1, TextSearch.FirstFrom(m, 5, 0));
        Assert.Equal(0, TextSearch.FirstFrom([m[0]], 0, 0));

        Assert.Equal(2, TextSearch.LastBefore(m, 0, 5));
        Assert.Equal(-1, TextSearch.LastBefore(m, 0, 0));
        Assert.Equal(0, TextSearch.LastBefore(m, 0, 2));
        Assert.Equal(3, TextSearch.LastBefore(m, 9, 0));
        Assert.Equal(-1, TextSearch.LastBefore([], 0, 0));
    }

    [Fact]
    public void Replace_all_builds_the_replaced_span_from_the_first_match_to_the_last()
    {
        var lines = "x foo y\nfoo foo\nz foo w".Split('\n');
        var matches = TextSearch.FindAll(lines, "foo", default);
        var (text, start, end) = TextSearch.ReplaceAll(lines, matches, "QUUX");
        Assert.Equal("QUUX y\nQUUX QUUX\nz QUUX", text);
        Assert.Equal((0, 2), start);
        Assert.Equal((2, 5), end);
    }

    [Fact]
    public void Replace_all_with_a_longer_shorter_or_empty_replacement()
    {
        var lines = new[] { "aXbXc" };
        var matches = TextSearch.FindAll(lines, "X", default);
        Assert.Equal("--b--", TextSearch.ReplaceAll(lines, matches, "--").Text);
        Assert.Equal("b", TextSearch.ReplaceAll(lines, matches, "").Text);
    }
}
