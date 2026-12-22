using Kiln.Data.Scripting;
using Kiln.Data.Snippets;

namespace Kiln.Tests.Snippets;

public class SnippetExpanderTests
{
    private static string Marked(ExpandedSnippet e, int index)
    {
        // The text with the first range of a stop shown as [..]
        var r = e.Stops.Single(s => s.Index == index).Ranges[0];
        return e.Text.Insert(r.Start + r.Length, "]").Insert(r.Start, "[");
    }

    [Fact]
    public void Stops_are_in_visiting_order_and_the_last_is_zero()
    {
        var e = SnippetExpander.Expand("$2 ${1:a} $0 $3");
        Assert.Equal([1, 2, 3, 0], e.Stops.Select(s => s.Index));
    }

    [Fact]
    public void A_body_without_zero_ends_at_its_end()
    {
        var e = SnippetExpander.Expand("SELECT ${1:x}");
        Assert.Equal("SELECT x", e.Text);
        Assert.Equal((8, 0), e.Stops[^1].Ranges[0]);
        Assert.Equal((7, 1), e.Stops[0].Ranges[0]);
    }

    [Fact]
    public void Default_text_is_what_the_stop_covers()
    {
        var e = SnippetExpander.Expand("FROM ${1:table} WHERE ${2:cond}$0");
        Assert.Equal("FROM table WHERE cond", e.Text);
        Assert.Equal("FROM [table] WHERE cond", Marked(e, 1));
        Assert.Equal("FROM table WHERE [cond]", Marked(e, 2));
    }

    [Fact]
    public void A_mirror_shows_the_first_default_and_comes_after_the_primary()
    {
        var e = SnippetExpander.Expand("WITH ${1:cte} AS (1) SELECT * FROM $1");
        Assert.Equal("WITH cte AS (1) SELECT * FROM cte", e.Text);
        Assert.Equal([(5, 3), (30, 3)], e.Stops.Single(s => s.Index == 1).Ranges);
    }

    [Fact]
    public void A_default_given_on_a_later_use_still_counts_for_all_of_them()
    {
        var e = SnippetExpander.Expand("$1 and ${1:name}");
        Assert.Equal("name and name", e.Text);
    }

    [Fact]
    public void Later_lines_get_the_indent_of_the_line_and_tabs_become_the_indent_unit()
    {
        var e = SnippetExpander.Expand("BEGIN\n\t$0\nEND", new SnippetExpansionOptions { LineIndent = "  ", IndentUnit = "   " });
        Assert.Equal("BEGIN\n     \n  END", e.Text);
        Assert.Equal((11, 0), e.Stops[^1].Ranges[0]);
    }

    [Fact]
    public void A_blank_line_keeps_no_trailing_spaces()
    {
        var e = SnippetExpander.Expand("a\n\nb", new SnippetExpansionOptions { LineIndent = "    " });
        Assert.Equal("a\n\n    b", e.Text);
    }

    [Fact]
    public void A_stop_that_begins_a_line_is_after_the_indent()
    {
        var e = SnippetExpander.Expand("a\n${1:x}", new SnippetExpansionOptions { LineIndent = "  " });
        Assert.Equal("a\n  x", e.Text);
        Assert.Equal((4, 1), e.Stops[0].Ranges[0]);
    }

    [Fact]
    public void A_default_that_spans_lines_is_indented_too()
    {
        var e = SnippetExpander.Expand("${1:a\nb}", new SnippetExpansionOptions { LineIndent = "  " });
        Assert.Equal("a\n  b", e.Text);
        Assert.Equal((0, 5), e.Stops[0].Ranges[0]);
    }

    [Theory]
    [InlineData(KeywordCase.Upper, "SELECT TOP (100) * FROM table; IF OBJECT_ID(N'u') IS NOT NULL; @@FETCH_STATUS #from")]
    [InlineData(KeywordCase.Lower, "select top (100) * from table; if object_id(N'u') is not null; @@FETCH_STATUS #from")]
    [InlineData(KeywordCase.Pascal, "Select Top (100) * From table; If Object_Id(N'u') Is Not Null; @@FETCH_STATUS #from")]
    public void Keywords_and_functions_follow_the_case_but_names_variables_and_strings_do_not(KeywordCase c, string expected)
    {
        var e = SnippetExpander.Expand("select top (100) * from ${1:table}; if object_id(N'u') is not null; @@FETCH_STATUS #from", new SnippetExpansionOptions { KeywordCase = c });
        Assert.Equal(expected, e.Text);
    }

    [Fact]
    public void Placeholder_text_is_never_recased_and_a_body_with_no_case_is_left_alone()
    {
        Assert.Equal("select TaBle", SnippetExpander.Expand("select ${1:TaBle}", new SnippetExpansionOptions { KeywordCase = KeywordCase.Upper }).Text.Replace("SELECT", "select"));
        Assert.Equal("select from", SnippetExpander.Expand("select from").Text);
    }

    [Fact]
    public void An_escaped_dollar_is_written_as_a_dollar()
    {
        Assert.Equal("$1", SnippetExpander.Expand(@"\$1").Text);
    }
}

public class BuiltInSnippetsTests
{
    [Fact]
    public void Names_are_unique_words_and_the_set_covers_the_ones_promised()
    {
        var names = BuiltInSnippets.All.Select(s => s.Name).ToList();
        Assert.Equal(names.Count, names.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.All(names, n => Assert.Matches("^[a-z]+$", n));
        foreach (var promised in new[] { "sel", "selc", "ift", "ifo", "cte", "tran", "tc", "proc", "fn", "cur", "ins", "upd", "del", "tmp", "decl" })
            Assert.Contains(promised, names);
    }

    [Fact]
    public void Every_body_expands_with_a_final_stop_and_no_placeholder_left_as_text()
    {
        foreach (var s in BuiltInSnippets.All)
        {
            var e = SnippetExpander.Expand(s.Body);
            Assert.True(e.Stops.Count >= 1, s.Name + " has no final stop");
            Assert.Equal(0, e.Stops[^1].Index);
            Assert.DoesNotContain("${", e.Text);
            Assert.False(string.IsNullOrWhiteSpace(s.Description));
        }
    }

    [Fact]
    public void The_cursor_loop_repeats_its_names()
    {
        var e = SnippetExpander.Expand(BuiltInSnippets.All.Single(s => s.Name == "cur").Body);
        Assert.Equal(6, e.Stops.Single(s => s.Index == 3).Ranges.Count);
        Assert.Equal(3, e.Stops.Single(s => s.Index == 1).Ranges.Count);
    }
}

public class SnippetLibraryTests
{
    [Fact]
    public void A_user_snippet_replaces_a_built_in_one_in_place_and_others_are_added()
    {
        var merged = SnippetLibrary.Merge(BuiltInSnippets.All, [new Snippet("SEL", "SELECT 1"), new Snippet("mine", "x")]);
        Assert.Equal("SELECT 1", merged[0].Body);
        Assert.Equal("SEL", merged[0].Name);
        Assert.Equal("mine", merged[^1].Name);
        Assert.Equal(BuiltInSnippets.All.Count + 1, merged.Count);
    }

    [Fact]
    public void An_empty_body_removes_a_built_in_one_and_a_nameless_one_is_ignored()
    {
        var merged = SnippetLibrary.Merge(BuiltInSnippets.All, [new Snippet("sel", ""), new Snippet(" ", "x")]);
        Assert.DoesNotContain(merged, s => s.Name == "sel");
        Assert.Equal(BuiltInSnippets.All.Count - 1, merged.Count);
        Assert.Null(SnippetLibrary.Find(merged, "sel"));
        Assert.NotNull(SnippetLibrary.Find(merged, "SELC"));
    }
}
