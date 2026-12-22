using ConsoleForge.Core;

namespace Kiln.Results;

/// <summary>
/// The scroll state of the cell viewer: a text split into lines, and which part of it is on screen. ConsoleForge
/// has no scrollable text viewer, so this is the reducer for one (the same shape as <c>TextInputState</c>): the model
/// holds it, <see cref="HandleKey"/> moves it, and <see cref="Window"/> hands the view only the rows in sight, so a
/// value of several megabytes costs what the screen shows.
/// <para>
/// With wrapping a line takes as many rows as its length needs and the scroll position is a row within a line, so one
/// enormous line (a minified blob) can still be read to its end. Lines are cut by character count, not by display
/// width, which is exact for the text values this shows apart from wide (CJK) characters.
/// </para>
/// </summary>
internal sealed record TextViewerState
{
    /// <summary>Columns one Left or Right moves when not wrapping.</summary>
    public const int HorizontalStep = 8;

    /// <summary>The text, a display line each: tabs spread to spaces and control characters made visible.</summary>
    public required string[] Lines { get; init; }

    /// <summary>Length of the longest line, to stop sideways scrolling at the end of it.</summary>
    public int LongestLine { get; init; }

    /// <summary>Lines are broken at the width instead of scrolled sideways.</summary>
    public bool Wrap { get; init; }

    /// <summary>First line in view (0-based).</summary>
    public int Top { get; init; }

    /// <summary>Row of <see cref="Top"/> that is the first in view, when wrapping.</summary>
    public int TopRow { get; init; }

    /// <summary>First column in view, when not wrapping.</summary>
    public int Left { get; init; }

    /// <summary>Rows in view.</summary>
    public int Height { get; init; } = 10;

    /// <summary>Columns in view.</summary>
    public int Width { get; init; } = 80;

    /// <summary>A viewer of <paramref name="text"/> in a region of this size, at the top.</summary>
    public static TextViewerState Of(string text, int height, int width, bool wrap)
    {
        var lines = SplitLines(text);
        var longest = 0;
        foreach (var l in lines) longest = Math.Max(longest, l.Length);
        return new TextViewerState { Lines = lines, LongestLine = longest, Wrap = wrap, Height = Math.Max(1, height), Width = Math.Max(1, width) }.Normalized();
    }

    /// <summary>The text as display lines: any line break ends a line; a tab is four spaces; other control characters show as a dot.</summary>
    public static string[] SplitLines(string text)
    {
        var lines = new List<string>();
        var start = 0;
        while (true)
        {
            var end = text.AsSpan(start).IndexOfAny('\r', '\n');
            if (end < 0)
            {
                lines.Add(Display(text.AsSpan(start)));
                break;
            }
            lines.Add(Display(text.AsSpan(start, end)));
            start += end + 1;
            if (text[start - 1] == '\r' && start < text.Length && text[start] == '\n') start++;
        }
        return [.. lines];
    }

    private static string Display(ReadOnlySpan<char> line)
    {
        if (line.IndexOfAnyInRange('\0', '\x1f') < 0 && line.IndexOf('\x7f') < 0) return line.ToString();
        var sb = new System.Text.StringBuilder(line.Length + 8);
        foreach (var c in line)
            sb.Append(c == '\t' ? "    " : c is < ' ' or '\x7f' ? '·' : c);
        return sb.ToString();
    }

    /// <summary>The viewer in a region of another size, still showing the same place.</summary>
    public TextViewerState WithViewport(int height, int width)
    {
        height = Math.Max(1, height);
        width = Math.Max(1, width);
        return height == Height && width == Width ? this : (this with { Height = height, Width = width, TopRow = 0 }).Normalized();
    }

    /// <summary>Wrapping on or off; the viewer stays on the same line.</summary>
    public TextViewerState ToggleWrap() => (this with { Wrap = !Wrap, TopRow = 0, Left = 0 }).Normalized();

    /// <summary>The viewer after <paramref name="key"/>: scrolling by line, page, or to either end.</summary>
    public TextViewerState HandleKey(KeyMsg key)
    {
        if (key is null || key.Alt) return this;
        return key.Key switch
        {
            ConsoleKey.UpArrow => ScrollRows(-1),
            ConsoleKey.DownArrow => ScrollRows(1),
            ConsoleKey.PageUp => ScrollRows(-Math.Max(1, Height - 1)),
            ConsoleKey.PageDown => ScrollRows(Math.Max(1, Height - 1)),
            ConsoleKey.Home => (this with { Top = 0, TopRow = 0, Left = 0 }).Normalized(),
            // The last row to the top; Normalized pulls it back up so the text ends at the bottom edge.
            ConsoleKey.End => (this with { Top = Lines.Length - 1, TopRow = int.MaxValue }).Normalized(),
            ConsoleKey.LeftArrow when !Wrap => (this with { Left = Left - HorizontalStep }).Normalized(),
            ConsoleKey.RightArrow when !Wrap => (this with { Left = Left + HorizontalStep }).Normalized(),
            _ => this,
        };
    }

    /// <summary>Moves the top by <paramref name="rows"/> (negative is up), stopping at either end of the text.</summary>
    public TextViewerState ScrollRows(int rows)
    {
        var (line, row) = (Top, TopRow);
        Move(ref line, ref row, rows);
        return (this with { Top = line, TopRow = row }).Normalized();
    }

    /// <summary>The rows in view, each already cut to the width (and to the sideways offset when not wrapping).</summary>
    public IReadOnlyList<string> Window()
    {
        var rows = new List<string>(Height);
        var (line, row) = (Top, TopRow);
        while (rows.Count < Height && line < Lines.Length)
        {
            var text = Lines[line];
            if (Wrap)
            {
                var from = row * Width;
                rows.Add(from >= text.Length ? "" : text.Substring(from, Math.Min(Width, text.Length - from)));
            }
            else
            {
                rows.Add(Left >= text.Length ? "" : text.Substring(Left, Math.Min(Width, text.Length - Left)));
            }
            Move(ref line, ref row, 1, stopAtEnd: false);
        }
        return rows;
    }

    /// <summary>The first and last line (1-based) that are at least partly in view.</summary>
    public (int First, int Last) VisibleLines
    {
        get
        {
            var (line, row) = (Top, TopRow);
            Move(ref line, ref row, Height - 1);
            return (Top + 1, Math.Min(line, Lines.Length - 1) + 1);
        }
    }

    private int RowsOf(int line) => Wrap ? Math.Max(1, (Lines[line].Length + Width - 1) / Width) : 1;

    // Steps the position by n rows and says how many it took. Down it stops on the last row of the text, or
    // (stopAtEnd false) one past it, which is how Window knows it has run out.
    private int Move(ref int line, ref int row, int n, bool stopAtEnd = true)
    {
        var moved = 0;
        for (; n > 0; n--)
        {
            if (row + 1 < RowsOf(line)) row++;
            else if (line + 1 < Lines.Length) { line++; row = 0; }
            else
            {
                if (!stopAtEnd) line++;
                break;
            }
            moved++;
        }
        for (; n < 0; n++)
        {
            if (row > 0) row--;
            else if (line > 0) { line--; row = RowsOf(line) - 1; }
            else break;
            moved++;
        }
        return moved;
    }

    // Puts the position back in range, and scrolled up from the end if the last row would leave blank rows under it.
    private TextViewerState Normalized()
    {
        var line = Math.Clamp(Top, 0, Math.Max(0, Lines.Length - 1));
        var row = Math.Clamp(TopRow, 0, RowsOf(line) - 1);
        var left = Wrap ? 0 : Math.Clamp(Left, 0, Math.Max(0, LongestLine - Width));

        var (endLine, endRow) = (line, row);
        var shortage = Height - 1 - Move(ref endLine, ref endRow, Height - 1);
        if (shortage > 0) Move(ref line, ref row, -shortage);
        return line == Top && row == TopRow && left == Left ? this : this with { Top = line, TopRow = row, Left = left };
    }
}
