using System.Collections;

using ConsoleForge.Styling;

namespace Kiln.Editor;

/// <summary>
/// The syntax-highlighted lines with ranges laid over them, as <c>TextArea.StyledLines</c>
/// wants them: the statement the debugger is paused on. (Find matches are <c>TextArea.Highlights</c>, which only
/// offers the theme's search styles.) Lazy: a line is only built when the text area asks for it, and the text area only
/// asks for the lines in view, so a 3000-line script with 50 000 matches costs what the screen shows.
/// A match style sets what it needs (a background) and leaves the rest to the syntax colour under it.
/// </summary>
internal sealed class MatchHighlight : IReadOnlyList<StyledText>
{
    private readonly IReadOnlyList<string> _lines;
    private readonly IReadOnlyList<StyledText>? _syntax;
    private readonly IReadOnlyList<Match> _matches;
    private readonly int _current;
    private readonly Style _match;
    private readonly Style _currentMatch;

    /// <summary>Lays <paramref name="matches"/> over <paramref name="syntax"/>.</summary>
    /// <param name="lines">The buffer's lines.</param>
    /// <param name="syntax">The syntax highlighting, which may be stale or missing.</param>
    /// <param name="matches">Matches in text order.</param>
    /// <param name="current">Index of the match to draw as the current one, or -1.</param>
    /// <param name="match">Style of a match.</param>
    /// <param name="currentMatch">Style of the current match.</param>
    public MatchHighlight(
        IReadOnlyList<string> lines, IReadOnlyList<StyledText>? syntax, IReadOnlyList<Match> matches, int current, Style match, Style currentMatch)
    {
        (_lines, _syntax, _matches, _current, _match, _currentMatch) = (lines, syntax, matches, current, match, currentMatch);
    }

    /// <inheritdoc/>
    public int Count => _lines.Count;

    /// <inheritdoc/>
    public StyledText this[int index]
    {
        get
        {
            var line = _lines[index];
            // Colours the parser has not caught up with are dropped, as TextArea would drop them.
            var syntax = _syntax is not null && index < _syntax.Count && string.Equals(_syntax[index].PlainText, line, StringComparison.Ordinal)
                ? _syntax[index]
                : null;

            var first = TextSearch.FirstFrom(_matches, index, 0);
            if (first < 0 || _matches[first].Row != index) return syntax ?? StyledText.Empty;

            var spans = syntax?.Spans ?? [new StyledSpan(line)];
            var result = new List<StyledSpan>(spans.Count + 4);
            var m = first;
            var at = 0; // offset in the line of the start of span s
            foreach (var span in spans)
            {
                var end = at + span.Text.Length;
                var from = at;
                while (m < _matches.Count && _matches[m].Row == index && _matches[m].Col < end)
                {
                    var hit = _matches[m];
                    var hitFrom = Math.Max(hit.Col, from);
                    var hitTo = Math.Min(hit.EndCol, end);
                    if (hitFrom > from) result.Add(new StyledSpan(span.Text[(from - at)..(hitFrom - at)], span.Style));
                    if (hitTo > hitFrom)
                    {
                        var style = (m == _current ? _currentMatch : _match).Inherit(span.Style);
                        result.Add(new StyledSpan(span.Text[(hitFrom - at)..(hitTo - at)], style));
                    }
                    from = Math.Max(from, hitTo);
                    // A match that runs past this span goes on in the next one.
                    if (hit.EndCol > end) break;
                    m++;
                }
                if (from < end) result.Add(new StyledSpan(span.Text[(from - at)..], span.Style));
                at = end;
            }
            return new StyledText(result);
        }
    }

    /// <inheritdoc/>
    public IEnumerator<StyledText> GetEnumerator()
    {
        for (var i = 0; i < Count; i++) yield return this[i];
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
