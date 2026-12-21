namespace Kiln.Data.Scripting;

/// <summary>Splits a script into batches on <c>GO</c>, the way SSMS and sqlcmd do.</summary>
public static class BatchSplitter
{
    /// <summary>
    /// Splits <paramref name="script"/>. A <c>GO</c> line has only whitespace before the word on its
    /// line, any case, then optionally a repeat count, then optionally a <c>--</c> comment.
    /// <c>GO</c> inside a string, a quoted identifier or a block comment is not a separator because
    /// the decision rests on ScriptDom tokens, and neither is <c>GO</c> followed by anything else
    /// on its line (<c>GO;</c>, <c>GO x</c>, a count too big for an int).
    /// Batches with nothing but whitespace and comments are dropped: SSMS sends them to the server
    /// where they do nothing, and the caller has nothing to show for them.
    /// A script with no <c>GO</c> is one batch; an empty script is none.
    /// </summary>
    public static IReadOnlyList<ScriptBatch> Split(string script)
    {
        ArgumentNullException.ThrowIfNull(script);
        var tokens = SqlHighlighter.Tokenize(script);
        var lines = new LineMap(script);
        var batches = new List<ScriptBatch>();
        var batchStart = 0;
        var firstToken = 0; // tokens before this index end before batchStart

        for (var i = 0; i < tokens.Count; i++)
        {
            var t = tokens[i];
            if (t.Length != 2 || t.Kind is not (SqlTokenKind.Keyword or SqlTokenKind.Identifier)) continue;
            if (!script.AsSpan(t.Start, 2).Equals("GO", StringComparison.OrdinalIgnoreCase)) continue;
            if (!OnlyBlankBefore(script, t.Start)) continue;
            if (!TryReadTail(script, t.End, out var repeat, out var next)) continue;

            Add(batchStart, t.Start, repeat);
            batchStart = next;
        }
        Add(batchStart, script.Length, 1);
        return batches;

        void Add(int start, int end, int repeat)
        {
            while (firstToken < tokens.Count && tokens[firstToken].End <= start) firstToken++;
            var hasContent = false;
            for (var j = firstToken; j < tokens.Count && tokens[j].Start < end; j++)
            {
                if (tokens[j].Kind != SqlTokenKind.Comment) { hasContent = true; break; }
            }
            if (!hasContent) return;
            batches.Add(new ScriptBatch(script[start..end], start, lines.LineOf(start), repeat));
        }
    }

    private static bool OnlyBlankBefore(string s, int index)
    {
        for (var i = index - 1; i >= 0; i--)
        {
            var c = s[i];
            if (c is '\n' or '\r') return true;
            if (!char.IsWhiteSpace(c)) return false;
        }
        return true;
    }

    // After the word: [ws] [digits] [ws] [-- comment] then a line break or the end of the script.
    private static bool TryReadTail(string s, int pos, out int repeat, out int next)
    {
        repeat = 1;
        next = pos;
        while (pos < s.Length && IsBlank(s[pos])) pos++;

        var digitsStart = pos;
        while (pos < s.Length && char.IsAsciiDigit(s[pos])) pos++;
        if (pos > digitsStart && !int.TryParse(s.AsSpan(digitsStart, pos - digitsStart), out repeat)) return false;
        if (pos == digitsStart) repeat = 1;

        while (pos < s.Length && IsBlank(s[pos])) pos++;
        if (pos + 1 < s.Length && s[pos] == '-' && s[pos + 1] == '-')
        {
            while (pos < s.Length && s[pos] is not ('\n' or '\r')) pos++;
        }

        if (pos >= s.Length) { next = pos; return true; }
        if (s[pos] == '\r')
        {
            pos++;
            if (pos < s.Length && s[pos] == '\n') pos++;
            next = pos;
            return true;
        }
        if (s[pos] == '\n') { next = pos + 1; return true; }
        return false;
    }

    private static bool IsBlank(char c) => c is ' ' or '\t' || (c != '\n' && c != '\r' && char.IsWhiteSpace(c));
}
