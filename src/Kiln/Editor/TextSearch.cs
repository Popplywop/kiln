using System.Text;

namespace Kiln.Editor;

/// <summary>One occurrence of the search text within a single line.</summary>
/// <param name="Row">0-based line.</param>
/// <param name="Col">0-based UTF-16 column of its first character.</param>
/// <param name="Length">Length in UTF-16 characters.</param>
internal readonly record struct Match(int Row, int Col, int Length)
{
    /// <summary>The column just past the match.</summary>
    public int EndCol => Col + Length;
}

/// <summary>What a search is case- and word-sensitive to.</summary>
/// <param name="MatchCase">Letters must match in case.</param>
/// <param name="WholeWord">A match must not touch a letter, digit or underscore on either side.</param>
internal readonly record struct SearchOptions(bool MatchCase = false, bool WholeWord = false);

/// <summary>
/// Plain-text search over the lines of the buffer, as pure functions. No regular expressions: a
/// linear scan with <see cref="string.IndexOf(string, int, StringComparison)"/> has no pattern that can
/// run away, and is vectorized, so searching a few thousand lines on every keystroke costs well under a
/// millisecond. Matches never span a line break, never overlap (<c>aa</c> in <c>aaa</c> is one
/// match), and are listed in text order.
/// </summary>
internal static class TextSearch
{
    /// <summary>
    /// The most matches listed. A one-letter query over a large script would otherwise build a list
    /// as big as the script itself; past the cap the list is cut and the caller says so.
    /// </summary>
    public const int MaxMatches = 50_000;

    private static StringComparison Comparison(SearchOptions o) => o.MatchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;

    /// <summary>Every match of <paramref name="query"/> in <paramref name="lines"/>, at most <paramref name="limit"/> of them.</summary>
    public static IReadOnlyList<Match> FindAll(IReadOnlyList<string> lines, string query, SearchOptions options, int limit = MaxMatches)
    {
        if (query.Length == 0) return [];
        var found = new List<Match>();
        for (var row = 0; row < lines.Count && found.Count < limit; row++)
        {
            foreach (var m in InLine(lines[row], row, query, options))
            {
                found.Add(m);
                if (found.Count >= limit) break;
            }
        }
        return found;
    }

    /// <summary>The matches on one line, left to right.</summary>
    public static IEnumerable<Match> InLine(string line, int row, string query, SearchOptions options)
    {
        if (query.Length == 0 || line.Length < query.Length) yield break;
        var comparison = Comparison(options);
        var from = 0;
        while (from <= line.Length - query.Length)
        {
            var at = line.IndexOf(query, from, comparison);
            if (at < 0) yield break;
            if (!options.WholeWord || IsWholeWord(line, at, query))
            {
                yield return new Match(row, at, query.Length);
                from = at + query.Length;
            }
            else
            {
                from = at + 1;
            }
        }
    }

    // A boundary is only demanded next to a word character of the query itself: "@id" as a whole word
    // can sit right after a space or a paren, and a query of punctuation has no words to separate.
    private static bool IsWholeWord(string line, int at, string query)
    {
        var end = at + query.Length;
        if (IsWordAt(query, 0) && at > 0 && IsWordBefore(line, at)) return false;
        if (IsWordBefore(query, query.Length) && end < line.Length && IsWordAt(line, end)) return false;
        return true;
    }

    private static bool IsWordChar(Rune r) => Rune.IsLetterOrDigit(r) || r.Value == '_';

    private static bool IsWordAt(string s, int index) =>
        index < s.Length && Rune.TryGetRuneAt(s, index, out var r) && IsWordChar(r);

    // The character before an index, which may be the second half of a surrogate pair.
    private static bool IsWordBefore(string s, int index)
    {
        if (index <= 0) return false;
        var i = index - 1;
        if (char.IsLowSurrogate(s[i]) && i > 0 && char.IsHighSurrogate(s[i - 1])) i--;
        return IsWordAt(s, i);
    }

    /// <summary>
    /// The index of the first match starting at or after (<paramref name="row"/>, <paramref name="col"/>),
    /// or -1 when there is none. With <paramref name="after"/>, a match starting exactly there does not count.
    /// </summary>
    public static int FirstFrom(IReadOnlyList<Match> matches, int row, int col, bool after = false)
    {
        int lo = 0, hi = matches.Count;
        while (lo < hi)
        {
            var mid = (lo + hi) / 2;
            var m = matches[mid];
            var before = m.Row < row || (m.Row == row && (after ? m.Col <= col : m.Col < col));
            if (before) lo = mid + 1; else hi = mid;
        }
        return lo < matches.Count ? lo : -1;
    }

    /// <summary>The index of the last match starting before (<paramref name="row"/>, <paramref name="col"/>), or -1.</summary>
    public static int LastBefore(IReadOnlyList<Match> matches, int row, int col)
    {
        var next = FirstFrom(matches, row, col);
        return next < 0 ? matches.Count - 1 : next - 1;
    }

    /// <summary>
    /// The text of the span from the first match to the end of the last, with every match in it
    /// replaced by <paramref name="replacement"/>, and where that span starts and ends. Replacing the
    /// span in one go is a single edit for the undo history, however many matches there are.
    /// </summary>
    public static (string Text, (int Row, int Col) Start, (int Row, int Col) End) ReplaceAll(
        IReadOnlyList<string> lines, IReadOnlyList<Match> matches, string replacement)
    {
        var first = matches[0];
        var last = matches[^1];
        var text = new StringBuilder();
        var next = 0;
        for (var row = first.Row; row <= last.Row; row++)
        {
            var line = lines[row];
            var from = row == first.Row ? first.Col : 0;
            var to = row == last.Row ? last.EndCol : line.Length;
            while (next < matches.Count && matches[next].Row == row)
            {
                var m = matches[next++];
                text.Append(line, from, m.Col - from).Append(replacement);
                from = m.EndCol;
            }
            text.Append(line, from, to - from);
            if (row < last.Row) text.Append('\n');
        }
        return (text.ToString(), (first.Row, first.Col), (last.Row, last.EndCol));
    }
}
