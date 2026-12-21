using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Kiln.Data.Scripting;

/// <summary>Finds the statement under a cursor, for "run current statement".</summary>
public static class StatementLocator
{
    /// <summary>
    /// Finds the statement at <paramref name="offset"/> (clamped to the script).
    /// <list type="number">
    /// <item>The cursor's batch is the last <c>GO</c> batch starting at or before it (the first batch
    /// if the cursor is above all of them), so a cursor on a <c>GO</c> line belongs to the batch above.</item>
    /// <item>If that batch parses without errors, the answer is the top-level statement containing the
    /// cursor, its end counting as inside (cursor right after the <c>;</c>). A statement nested in
    /// <c>BEGIN...END</c> or <c>IF</c> is not returned on its own.</item>
    /// <item>On whitespace or comments between statements: the statement above if the cursor is on its
    /// last line; otherwise the statement below if nothing but comments and whitespace without a blank
    /// line lies between the cursor and it (a comment heading the statement); otherwise the statement
    /// above; before the first statement, the first.</item>
    /// <item>If the batch has syntax errors (the user is mid-typing) the answer is the block of
    /// consecutive non-blank lines holding the cursor, or the nearest block above when the cursor is on
    /// a blank line, or below if there is none above. <see cref="StatementSource.Block"/> says so.</item>
    /// </list>
    /// Returns null when the script has no batch, or the batch parses and has no statement.
    /// </summary>
    public static StatementSpan? Find(string script, int offset)
    {
        ArgumentNullException.ThrowIfNull(script);
        var batches = BatchSplitter.Split(script);
        if (batches.Count == 0) return null;
        offset = Math.Clamp(offset, 0, script.Length);

        var batch = batches[0];
        foreach (var b in batches)
        {
            if (b.Start <= offset) batch = b; else break;
        }

        var lines = new LineMap(script);
        var fragment = ScriptParsers.Create().Parse(new StringReader(batch.Text), out var errors);
        if (errors.Count > 0 || fragment is not TSqlScript parsed) return FindBlock(script, lines, batch, offset);

        var spans = new List<(int Start, int End)>();
        foreach (var b in parsed.Batches)
        {
            foreach (var s in b.Statements)
            {
                if (s.StartOffset < 0 || s.FragmentLength <= 0) continue;
                spans.Add((batch.Start + s.StartOffset, batch.Start + s.StartOffset + s.FragmentLength));
            }
        }
        if (spans.Count == 0) return null;
        spans.Sort();

        var pick = Choose(script, lines, spans, offset);
        return Make(script, lines, spans[pick].Start, spans[pick].End, StatementSource.Statement);
    }

    private static int Choose(string script, LineMap lines, List<(int Start, int End)> spans, int offset)
    {
        for (var i = 0; i < spans.Count; i++)
        {
            if (offset >= spans[i].Start && offset < spans[i].End) return i;
        }
        var prev = -1;
        var next = -1;
        for (var i = 0; i < spans.Count; i++)
        {
            if (spans[i].End <= offset) prev = i;
            else if (next < 0) next = i;
        }
        if (prev < 0) return next;
        if (next < 0) return prev;
        if (lines.LineOf(offset) == lines.LineOf(Math.Max(spans[prev].End - 1, 0))) return prev;
        return HasBlankLine(script, lines.LineStart(lines.LineOf(offset)), spans[next].Start) ? prev : next;
    }

    private static bool HasBlankLine(string s, int from, int to)
    {
        // Two line breaks with only blanks between them. Scanning starts at a line start, which
        // counts as a break already, so a blank cursor line is itself a blank line.
        var breaks = 1;
        for (var i = from; i < to; i++)
        {
            var c = s[i];
            if (c == '\r') { breaks++; if (i + 1 < to && s[i + 1] == '\n') i++; }
            else if (c == '\n') breaks++;
            else if (!char.IsWhiteSpace(c)) breaks = 0; // text between: a comment line
            if (breaks >= 2) return true;
        }
        return false;
    }

    private static StatementSpan? FindBlock(string script, LineMap lines, ScriptBatch batch, int offset)
    {
        var firstLine = lines.LineOf(batch.Start);
        var lastLine = lines.LineOf(Math.Max(batch.Start + batch.Length - 1, batch.Start));

        bool Blank(int line)
        {
            var from = lines.LineStart(line);
            var to = line < lines.LineCount ? lines.LineStart(line + 1) : script.Length;
            to = Math.Min(to, batch.Start + batch.Length);
            for (var i = Math.Max(from, batch.Start); i < to; i++)
            {
                if (!char.IsWhiteSpace(script[i])) return false;
            }
            return true;
        }

        var line = Math.Clamp(lines.LineOf(offset), firstLine, lastLine);
        if (Blank(line))
        {
            var found = -1;
            for (var l = line - 1; l >= firstLine; l--) { if (!Blank(l)) { found = l; break; } }
            if (found < 0)
            {
                for (var l = line + 1; l <= lastLine; l++) { if (!Blank(l)) { found = l; break; } }
            }
            if (found < 0) return null;
            line = found;
        }

        var top = line;
        while (top > firstLine && !Blank(top - 1)) top--;
        var bottom = line;
        while (bottom < lastLine && !Blank(bottom + 1)) bottom++;

        var start = Math.Max(lines.LineStart(top), batch.Start);
        var end = Math.Min(bottom < lines.LineCount ? lines.LineStart(bottom + 1) : script.Length, batch.Start + batch.Length);
        return Make(script, lines, start, end, StatementSource.Block);
    }

    private static StatementSpan Make(string script, LineMap lines, int start, int end, StatementSource source)
    {
        while (start < end && char.IsWhiteSpace(script[start])) start++;
        while (end > start && char.IsWhiteSpace(script[end - 1])) end--;
        return new StatementSpan(start, end - start, lines.LineOf(start), source);
    }
}
