namespace Kiln.Data.Scripting;

/// <summary>Offset to line lookup. Line breaks are CRLF, LF or a lone CR, as in the ScriptDom lexer.</summary>
internal sealed class LineMap
{
    private readonly List<int> _starts = [0];
    private readonly int _length;

    public LineMap(string text)
    {
        _length = text.Length;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (c == '\r')
            {
                if (i + 1 < text.Length && text[i + 1] == '\n') i++;
                _starts.Add(i + 1);
            }
            else if (c == '\n')
            {
                _starts.Add(i + 1);
            }
        }
    }

    /// <summary>1-based line containing <paramref name="offset"/>.</summary>
    public int LineOf(int offset)
    {
        var i = _starts.BinarySearch(offset);
        return (i >= 0 ? i : ~i - 1) + 1;
    }

    /// <summary>Offset of the first character of a 1-based line.</summary>
    public int LineStart(int line) => _starts[line - 1];

    public int LineCount => _starts.Count;
}
