namespace Kiln.Data.Completion;

/// <summary>What one pass over a script says about a cursor position.</summary>
/// <param name="Blocked">The cursor is inside a comment or a string literal, where nothing is completed.</param>
/// <param name="BracketStart">Offset of an unclosed <c>[</c> on the cursor's line that the cursor is inside, or -1.</param>
/// <param name="BatchStart">Offset where the cursor's <c>GO</c> batch starts.</param>
/// <param name="WindowStart">Offset where the text worth tokenizing starts.</param>
/// <param name="WindowEnd">Offset where it ends (exclusive).</param>
internal readonly record struct ScanProbe(bool Blocked, int BracketStart, int BatchStart, int WindowStart, int WindowEnd);

/// <summary>
/// A pass over the raw characters of a script that never builds a token: it follows comments, strings
/// and brackets, and finds the statement around the cursor between semicolons and <c>GO</c> lines. That
/// is what keeps completion cheap on a long script, where running the ScriptDom lexer over everything
/// on each keystroke would take tens of milliseconds and megabytes: only the window is lexed.
/// </summary>
internal static class SqlScanner
{
    /// <summary>
    /// Lines either side of the cursor a window is cut at when a statement runs on longer than that: far past anything
    /// written by hand, since what is cut off (a CTE at the top, the FROM below) cannot be completed from.
    /// </summary>
    public const int ContextLines = 2000;

    private enum State { Normal, Line, Block, Str, Quoted, Bracket }

    /// <summary>Scans <paramref name="text"/> for the position <paramref name="cursor"/>.</summary>
    public static ScanProbe Probe(string text, int cursor)
    {
        cursor = Math.Clamp(cursor, 0, text.Length);
        var state = State.Normal;
        var depth = 0;
        var batchStart = 0;
        var batchEnd = text.Length;
        var stmtStart = 0;
        var stmtEnd = text.Length;
        var bracketStart = -1;
        var blocked = false;
        var captured = false;
        var cursorLine = 0;
        var line = 0;
        var safeStarts = new List<(int Offset, int Line)>(64);

        void Capture(int at)
        {
            captured = true;
            blocked = state is State.Line or State.Block or State.Str or State.Quoted;
            if (state == State.Bracket) bracketStart = at;
        }
        var bracketOpen = -1;

        for (var i = 0; i < text.Length; i++)
        {
            if (!captured && i == cursor)
            {
                cursorLine = line;
                Capture(bracketOpen);
            }

            var c = text[i];
            var lineStart = i == 0 || text[i - 1] == '\n';
            if (lineStart && state == State.Normal)
            {
                safeStarts.Add((i, line));
                if (GoLineEnd(text, i) is { } end && end >= 0)
                {
                    // The cursor on the GO line itself leaves the batch as it is: it is typing a word there.
                    if (end < cursor) { batchStart = stmtStart = end; }
                    else if (i >= cursor && batchEnd == text.Length) { batchEnd = i; }
                }
            }

            switch (state)
            {
                case State.Normal:
                    switch (c)
                    {
                        case '-' when i + 1 < text.Length && text[i + 1] == '-': state = State.Line; i++; break;
                        case '/' when i + 1 < text.Length && text[i + 1] == '*': state = State.Block; depth = 1; i++; break;
                        case '\'': state = State.Str; break;
                        case '"': state = State.Quoted; break;
                        case '[': state = State.Bracket; bracketOpen = i; break;
                        case ';':
                            if (i < cursor) stmtStart = i + 1;
                            else if (stmtEnd == text.Length) stmtEnd = i;
                            break;
                    }
                    break;
                case State.Line:
                    if (c == '\n') state = State.Normal;
                    break;
                case State.Block:
                    if (c == '*' && i + 1 < text.Length && text[i + 1] == '/')
                    {
                        i++;
                        if (--depth == 0) state = State.Normal;
                    }
                    else if (c == '/' && i + 1 < text.Length && text[i + 1] == '*') { depth++; i++; }
                    break;
                case State.Str:
                    if (c == '\'') { if (i + 1 < text.Length && text[i + 1] == '\'') i++; else state = State.Normal; }
                    break;
                case State.Quoted:
                    if (c == '"') { if (i + 1 < text.Length && text[i + 1] == '"') i++; else state = State.Normal; }
                    break;
                case State.Bracket:
                    if (c == ']') { if (i + 1 < text.Length && text[i + 1] == ']') i++; else state = State.Normal; }
                    break;
            }
            if (c == '\n') line++;
        }
        if (!captured)
        {
            cursorLine = line;
            Capture(bracketOpen);
        }

        // A bracket that began on an earlier line is not a name being typed.
        if (bracketStart >= 0 && text.AsSpan(bracketStart, cursor - bracketStart).Contains('\n')) { bracketStart = -1; blocked = true; }
        if (bracketStart >= 0 && bracketStart >= cursor) bracketStart = -1;

        var windowStart = Math.Max(stmtStart, batchStart);
        var windowEnd = Math.Min(stmtEnd, batchEnd);
        // Without semicolons that is every statement up to the last one, or the whole batch: only the one at the cursor is wanted.
        if (windowEnd > windowStart) (windowStart, windowEnd) = StatementFinder.Around(text, windowStart, windowEnd, cursor);
        // A statement longer than a few thousand lines is cut where the scan was outside any comment or string.
        foreach (var (offset, ln) in safeStarts)
        {
            if (ln <= cursorLine - ContextLines && offset > windowStart) windowStart = offset;
            if (ln >= cursorLine + ContextLines && offset < windowEnd && offset > cursor) { windowEnd = offset; break; }
        }
        return new ScanProbe(blocked, bracketStart, batchStart, windowStart, Math.Max(windowEnd, windowStart));
    }

    // The end offset of a line that holds only GO (and a count, and a comment), or null when it is not one.
    private static int? GoLineEnd(string text, int lineStart)
    {
        var i = lineStart;
        while (i < text.Length && text[i] is ' ' or '\t') i++;
        if (i + 1 >= text.Length || (text[i] is not ('G' or 'g')) || (text[i + 1] is not ('O' or 'o'))) return null;
        i += 2;
        if (i < text.Length && !(text[i] is ' ' or '\t' or '\r' or '\n' or '-')) return null;
        while (i < text.Length && text[i] is ' ' or '\t' or '\r' || (i < text.Length && char.IsDigit(text[i]))) i++;
        if (i + 1 < text.Length && text[i] == '-' && text[i + 1] == '-') while (i < text.Length && text[i] != '\n') i++;
        if (i < text.Length && text[i] != '\n') return null;
        return i;
    }
}
