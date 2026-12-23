using System.Collections;

using ConsoleForge.Widgets;

namespace Kiln.Editor;

/// <summary>
/// The find matches as <c>TextArea.Highlights</c> wants them. A view over the list rather than a copy: the text area
/// finds the lines in view by binary search, so a script with 50 000 matches costs per frame what the screen shows,
/// not a new list that size. <see cref="Match"/> is already in text order and never overlaps, as the area requires.
/// </summary>
internal sealed class FindHighlights(IReadOnlyList<Match> matches) : IReadOnlyList<TextHighlight>
{
    /// <inheritdoc/>
    public int Count => matches.Count;

    /// <inheritdoc/>
    public TextHighlight this[int index]
    {
        get
        {
            var m = matches[index];
            return new TextHighlight(m.Row, m.Col, m.EndCol);
        }
    }

    /// <inheritdoc/>
    public IEnumerator<TextHighlight> GetEnumerator()
    {
        for (var i = 0; i < Count; i++) yield return this[i];
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
