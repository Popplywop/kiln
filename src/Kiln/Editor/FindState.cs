using ConsoleForge.Core;

namespace Kiln.Editor;

/// <summary>Which field of the find bar takes typing.</summary>
internal enum FindField
{
    /// <summary>The text to look for.</summary>
    Find,

    /// <summary>The text to put in its place.</summary>
    Replace,
}

/// <summary>
/// The find bar: what is being looked for, the options, and every match in the buffer as it was
/// at <see cref="MatchedVersion"/>. The list is rebuilt whenever the query, the options or the text
/// change, so counting and stepping never search again. The match the editor is on is not stored: it is
/// whichever match the editor's selection covers (<see cref="CurrentIn"/>), so it cannot drift from
/// what the user sees selected.
/// </summary>
internal sealed record FindState
{
    /// <summary>The text to look for.</summary>
    public TextInputState Query { get; init; } = new();

    /// <summary>The text that replaces a match.</summary>
    public TextInputState Replacement { get; init; } = new();

    /// <summary>Case and word sensitivity.</summary>
    public SearchOptions Options { get; init; }

    /// <summary>Whether the replace row is showing.</summary>
    public bool Replacing { get; init; }

    /// <summary>The field typing goes to.</summary>
    public FindField Field { get; init; } = FindField.Find;

    /// <summary>Every match, in text order, up to <see cref="TextSearch.MaxMatches"/>.</summary>
    public IReadOnlyList<Match> Matches { get; init; } = [];

    /// <summary>More matches exist than <see cref="Matches"/> lists.</summary>
    public bool Truncated { get; init; }

    /// <summary>The editor <see cref="Editor.EditorState.Version"/> the matches were found in; -1 before the first search.</summary>
    public int MatchedVersion { get; init; } = -1;

    /// <summary>The last step ran off one end of the buffer and came round the other.</summary>
    public bool Wrapped { get; init; }

    /// <summary>The field that is being typed in.</summary>
    public TextInputState Active => Field == FindField.Find ? Query : Replacement;

    /// <summary>The bar with <paramref name="input"/> in the field that has focus.</summary>
    public FindState WithActive(TextInputState input) =>
        Field == FindField.Find ? this with { Query = input } : this with { Replacement = input };

    /// <summary>The matches of the current query in <paramref name="lines"/>.</summary>
    public FindState Searched(IReadOnlyList<string> lines, int version)
    {
        var found = TextSearch.FindAll(lines, Query.Value, Options, TextSearch.MaxMatches + 1);
        var truncated = found.Count > TextSearch.MaxMatches;
        return this with { Matches = truncated ? [.. found.Take(TextSearch.MaxMatches)] : found, Truncated = truncated, MatchedVersion = version };
    }

    /// <summary>The index of the match that <paramref name="text"/>'s selection covers exactly, or -1.</summary>
    public int CurrentIn(TextAreaState text)
    {
        if (!text.HasSelection || Matches.Count == 0) return -1;
        var (start, end) = (text.SelectionStart, text.SelectionEnd);
        if (start.Row != end.Row) return -1;
        var i = TextSearch.FirstFrom(Matches, start.Row, start.Col);
        return i >= 0 && Matches[i] == new Match(start.Row, start.Col, end.Col - start.Col) ? i : -1;
    }

    /// <summary>The count shown in the bar: <c>3 of 17</c>, <c>17 found</c> when the editor is not on a match, or <c>no matches</c>.</summary>
    public string Summary(TextAreaState text)
    {
        if (Query.IsEmpty) return "";
        if (Matches.Count == 0) return "no matches";
        var count = Matches.Count.ToString(System.Globalization.CultureInfo.InvariantCulture) + (Truncated ? "+" : "");
        return CurrentIn(text) is var i and >= 0 ? $"{i + 1} of {count}" : $"{count} found";
    }
}
