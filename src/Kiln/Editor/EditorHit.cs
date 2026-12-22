using ConsoleForge.Layout;

namespace Kiln.Editor;

/// <summary>
/// Which character of the script is under a cell of the editor: the inverse of <c>TextArea.CellOf</c>, which
/// the framework has only in the one direction (text position to cell). It repeats the arithmetic the widget
/// draws with (gutter, sideways scroll that follows the cursor while focused, characters wider than a cell);
/// a test checks the two against each other.
/// </summary>
internal static class EditorHit
{
    /// <summary>Columns the gutter takes: the marker column Kiln always reserves, the line number, a space.</summary>
    public static int GutterWidth(int lineCount)
    {
        var digits = 1;
        for (var n = lineCount; n >= 10; n /= 10) digits++;
        return 1 + digits + 1;
    }

    /// <summary>
    /// The line and column (0-based, UTF-16) at the cell (<paramref name="x"/>, <paramref name="y"/>) of an editor area
    /// <paramref name="width"/> wide, counted from its top-left. A cell in the gutter is column 0; one past the end of a
    /// line is the line's end; one below the text is the last line. <paramref name="focused"/> is whether the
    /// area is drawn with the cursor, since only then does it scroll sideways.
    /// </summary>
    public static (int Row, int Col) At(IReadOnlyList<string> lines, int scrollRow, int cursorRow, int cursorCol, bool focused, int width, int x, int y)
    {
        var row = Math.Clamp(scrollRow + y, 0, Math.Max(0, lines.Count - 1));
        var gutter = GutterWidth(lines.Count);
        var scroll = 0;
        if (focused && cursorRow >= 0 && cursorRow < lines.Count)
        {
            var cursorLine = lines[cursorRow];
            var cursorCell = TextUtils.VisualWidth(cursorLine.AsSpan(0, Math.Clamp(cursorCol, 0, cursorLine.Length)));
            var room = width - gutter;
            scroll = room <= 0 ? 0 : Math.Max(0, cursorCell - (room - 1));
        }

        var target = Math.Max(0, x - gutter + scroll);
        var line = lines[row];

        // Where each character starts. The prefix widths only grow from one start to the next, so the character
        // under the cell is found by bisection: a line of tens of thousands of characters (a pasted blob)
        // costs a few dozen measurements, not one per character.
        var starts = new List<int>(line.Length + 1);
        for (var i = 0; i < line.Length; i += char.IsHighSurrogate(line[i]) && i + 1 < line.Length ? 2 : 1) starts.Add(i);
        starts.Add(line.Length);

        // The last start whose prefix is no wider than the cell: the character from there on covers it, or it is the end.
        int lo = 0, hi = starts.Count - 1;
        while (lo < hi)
        {
            var mid = (lo + hi + 1) / 2;
            if (TextUtils.VisualWidth(line.AsSpan(0, starts[mid])) <= target) lo = mid; else hi = mid - 1;
        }
        return (row, starts[lo]);
    }
}
