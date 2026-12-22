using Kiln.Data.Snippets;
using Kiln.Snippets;

namespace Kiln.Tests.Snippets;

/// <summary>The stop-tracking rules, on text alone: the cheap place to test them (see AGENTS.md).</summary>
public class SnippetSessionTests
{
    // "A table B cond C" with stops 1 = table and 2 = cond, expanded at offset 0 of that text.
    private static SnippetSession Start(string body = "A ${1:table} B ${2:cond} C", string? text = null)
    {
        var e = SnippetExpander.Expand(body);
        return SnippetSession.Start(e, 0, text ?? e.Text, 1)!;
    }

    private static string Show(SnippetSession s, int stop = 0) => s.Text[s.Stops[stop].Ranges[0].Start..s.Stops[stop].Ranges[0].End];

    [Fact]
    public void A_body_with_nothing_to_fill_in_has_no_session()
    {
        Assert.Null(SnippetSession.Start(SnippetExpander.Expand("BEGIN TRY\n\t$0\nEND TRY"), 0, "x", 1));
    }

    [Fact]
    public void It_starts_on_the_first_stop()
    {
        var s = Start();
        Assert.Equal(1, s.CurrentStop.Index);
        Assert.Equal("table", Show(s));
        Assert.Equal(new SnippetRange(0, "A table B cond C".Length), s.Span);
    }

    [Fact]
    public void Moving_goes_through_the_stops_and_ends_after_the_last()
    {
        var s = Start();
        s = s.Moved(1)!;
        Assert.Equal("cond", Show(s, s.Current));
        s = s.Moved(1)!;
        Assert.True(s.OnFinal);
        Assert.Null(s.Moved(1));
        Assert.Equal(0, s.Moved(-1)!.Moved(-1)!.Moved(-1)!.Current);
    }

    [Fact]
    public void Typing_over_a_stop_changes_its_length_and_moves_the_ones_after()
    {
        var s = Start();
        var typed = s.Adjusted("A orders B cond C", 2, 8)!;
        Assert.Equal("orders", Show(typed, 0));
        Assert.Equal("cond", Show(typed, 1));
        Assert.Equal(typed.Text.Length, typed.Stops[^1].Ranges[0].Start);
    }

    [Fact]
    public void Deleting_the_whole_text_of_a_stop_leaves_it_empty_and_in_place()
    {
        var s = Start();
        var emptied = s.Adjusted("A  B cond C", 2, 2)!;
        Assert.Equal(new SnippetRange(2, 2), emptied.Stops[0].Ranges[0]);
        Assert.Equal("cond", Show(emptied, 1));
    }

    [Fact]
    public void Typing_at_the_end_of_a_stop_extends_it_even_when_the_next_character_is_the_same()
    {
        // "x" typed after the "x" that follows "ab": the common prefix would put the change a place too far right.
        var s = Start("${1:ab}x ${2:c}", null) with { EditFloor = 2 };
        var typed = s.Adjusted("abxx c", 2, 3)!;
        Assert.Equal("abx", Show(typed, 0));
    }

    [Fact]
    public void An_edit_before_the_snippet_moves_all_of_it_and_one_after_leaves_it()
    {
        var e = SnippetExpander.Expand("A ${1:table} B");
        var s = SnippetSession.Start(e, 2, "> " + e.Text + " tail", 1)!;

        var before = s.Adjusted("xx> " + e.Text + " tail", 2, s.Cursor + 2)!;
        Assert.Equal(new SnippetRange(4, 4 + e.Text.Length), before.Span);
        Assert.Equal("table", Show(before, 0));

        var after = (s with { Cursor = s.EditFloor }).Adjusted("> " + e.Text + " tail and more", 2, s.EditFloor)!;
        Assert.Equal(s.Span, after.Span);
        Assert.Equal(s.Stops[0].Ranges, after.Stops[0].Ranges);
    }

    [Fact]
    public void A_change_that_cuts_across_the_edge_of_a_stop_ends_the_session()
    {
        var s = Start();
        // "le B co" removed: from inside the first stop into the text between.
        Assert.Null(s.Adjusted("A tabnd C", 2, 5));
    }

    [Fact]
    public void Undoing_the_whole_expansion_ends_it()
    {
        var e = SnippetExpander.Expand("${1:x} y");
        var s = SnippetSession.Start(e, 4, "abc " + e.Text, 1)!;
        Assert.Null(s.Adjusted("abc ", 2, 4));
    }

    [Fact]
    public void The_cursor_is_in_the_snippet_up_to_and_including_its_ends()
    {
        var s = Start();
        Assert.True(s.Contains(0));
        Assert.True(s.Contains(s.Span.End));
        Assert.False(s.Contains(s.Span.End + 1));
    }

    // ── Mirrors ──────────────────────────────────────────────────────────────

    [Fact]
    public void A_mirror_is_told_to_repeat_what_was_typed_and_then_follows_it()
    {
        var s = Start("DECLARE ${1:cur} CURSOR; OPEN $1; CLOSE $1;");
        Assert.Equal("DECLARE cur CURSOR; OPEN cur; CLOSE cur;", s.Text);

        var typed = s.Adjusted("DECLARE rows CURSOR; OPEN cur; CLOSE cur;", 2, 12)!;
        var edits = typed.MirrorEdits();
        Assert.Equal([new MirrorEdit(26, 29, "rows"), new MirrorEdit(37, 40, "rows")], edits);

        var synced = typed.WithEdits(edits, "DECLARE rows CURSOR; OPEN rows; CLOSE rows;", 3);
        Assert.Equal("DECLARE rows CURSOR; OPEN rows; CLOSE rows;", synced.Text);
        Assert.Equal([new SnippetRange(8, 12), new SnippetRange(26, 30), new SnippetRange(38, 42)], synced.Stops[0].Ranges);
        Assert.Equal(synced.Text.Length, synced.Span.End);
    }

    [Fact]
    public void A_mirror_that_already_matches_needs_no_edit()
    {
        var s = Start("${1:a} $1");
        Assert.Empty(s.MirrorEdits());
    }

    [Fact]
    public void A_stop_without_mirrors_has_no_edits()
    {
        Assert.Empty(Start().MirrorEdits());
    }

    [Fact]
    public void Emptying_the_stop_empties_its_mirrors()
    {
        var s = Start("${1:ab} $1");
        var typed = s.Adjusted(" ab", 2, 0)!;
        var edits = typed.MirrorEdits();
        Assert.Equal([new MirrorEdit(1, 3, "")], edits);
    }

    [Fact]
    public void Offsets_shift_by_the_edits_that_end_before_them()
    {
        var edits = new[] { new MirrorEdit(10, 12, "abcd") };
        Assert.Equal(5, SnippetSession.Shifted(5, edits));
        Assert.Equal(22, SnippetSession.Shifted(20, edits));
    }
}
