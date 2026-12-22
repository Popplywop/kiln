using System.Text;

using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Kiln.Data.Scripting;

/// <summary>
/// Puts the comments of a statement back into text the ScriptDom generator wrote without them. The
/// generated text and the original are matched token by token (the generator only changes case,
/// layout and a few optional tokens, see <see cref="SqlTokenEquivalence"/>), and each comment is
/// attached to the token it stood next to.
/// </summary>
internal static class CommentPlacer
{
    private enum Where { EndOfLine, After, Above }

    private sealed record Placement(Where Where, int Line, int Column, string Text);

    /// <summary>
    /// <paramref name="generated"/> with the comments of tokens <paramref name="first"/> to
    /// <paramref name="last"/> of <paramref name="tokens"/> put back, or null when the tokens do not
    /// line up or a comment has no safe place.
    /// </summary>
    public static string? Place(TSql180Parser parser, string generated, IList<TSqlParserToken> tokens, int first, int last, LineMap originalLines)
    {
        // The original's code tokens, and the comments with the number of code tokens before each.
        var code = new List<TSqlParserToken>();
        var comments = new List<(int Before, TSqlParserToken Token, bool SameLine)>();
        var codeEndLine = -1;
        for (var i = first; i <= last; i++)
        {
            var t = tokens[i];
            if (t.TokenType == TSqlTokenType.WhiteSpace) continue;
            if (t.TokenType is TSqlTokenType.SingleLineComment or TSqlTokenType.MultilineComment)
            {
                comments.Add((code.Count, t, originalLines.LineOf(t.Offset) == codeEndLine));
                continue;
            }
            code.Add(t);
            codeEndLine = originalLines.LineOf(t.Offset + Math.Max(t.Text.Length - 1, 0));
        }

        var written = parser.GetTokenStream(new StringReader(generated), out _)
            .Where(t => t.TokenType is not (TSqlTokenType.WhiteSpace or TSqlTokenType.EndOfFile) && t.Text is not null)
            .ToList();
        var map = Match(code, written);
        if (map is null) return null;

        var lines = new LineMap(generated);
        var text = generated.Split('\n');

        // Lines that start (or end) inside a multi-line token: a comment cannot go there.
        var startsInside = new HashSet<int>();
        var endsInside = new HashSet<int>();
        foreach (var w in written)
        {
            var (a, b) = (lines.LineOf(w.Offset), lines.LineOf(w.Offset + Math.Max(w.Text.Length - 1, 0)));
            for (var l = a; l < b; l++) endsInside.Add(l);
            for (var l = a + 1; l <= b; l++) startsInside.Add(l);
        }

        var placements = new List<Placement>();
        foreach (var (before, token, sameLine) in comments)
        {
            var body = token.TokenType == TSqlTokenType.SingleLineComment ? token.Text.TrimEnd() : token.Text.ReplaceLineEndings("\n");
            var single = token.TokenType == TSqlTokenType.SingleLineComment;

            // Nearest matched code token before the comment (for a trailing comment) or after it (for one on its own line).
            var back = before - 1;
            while (back >= 0 && map[back] < 0) back--;
            var forward = before;
            while (forward < code.Count && map[forward] < 0) forward++;

            if (sameLine && back >= 0)
            {
                var w = written[map[back]];
                var endOffset = w.Offset + Math.Max(w.Text.Length - 1, 0);
                var line = lines.LineOf(endOffset);
                if (single)
                {
                    if (endsInside.Contains(line)) return null;
                    placements.Add(new Placement(Where.EndOfLine, line, 0, " " + body));
                }
                else
                {
                    placements.Add(new Placement(Where.After, line, endOffset + 1 - lines.LineStart(line), " " + body));
                }
            }
            else if (forward < code.Count)
            {
                var line = lines.LineOf(written[map[forward]].Offset);
                if (startsInside.Contains(line)) return null;
                placements.Add(new Placement(Where.Above, line, 0, body));
            }
            else if (back >= 0)
            {
                var w = written[map[back]];
                var line = lines.LineOf(w.Offset + Math.Max(w.Text.Length - 1, 0));
                if (endsInside.Contains(line)) return null;
                placements.Add(new Placement(Where.EndOfLine, line, 0, " " + body));
            }
            else
            {
                return null;
            }
        }

        // Two line comments on one line would read back as one comment (`-- a -- b`). The later one
        // goes on its own line above the next line instead, ahead of what is already placed there.
        var firstOnLine = new HashSet<int>();
        for (var i = 0; i < placements.Count; i++)
        {
            var p = placements[i];
            if (p.Where != Where.EndOfLine || p.Text.TrimStart().StartsWith("/*", StringComparison.Ordinal) || firstOnLine.Add(p.Line)) continue;
            if (p.Line >= text.Length || startsInside.Contains(p.Line + 1)) return null;
            placements.RemoveAt(i);
            placements.Insert(placements.FindIndex(q => q.Where == Where.Above && q.Line == p.Line + 1) is var at and >= 0 ? at : placements.Count,
                new Placement(Where.Above, p.Line + 1, 0, p.Text.TrimStart()));
        }

        var result = new StringBuilder(generated.Length + comments.Count * 24);
        for (var line = 1; line <= text.Length; line++)
        {
            var current = text[line - 1];
            foreach (var p in placements.Where(p => p.Where == Where.Above && p.Line == line))
            {
                var indent = current[..(current.Length - current.TrimStart().Length)];
                result.Append(indent).Append(p.Text).Append('\n');
            }

            // Inline comments right to left so earlier columns stay put; equal columns in reverse order so the first ends up first.
            foreach (var p in placements.Where(p => p.Where == Where.After && p.Line == line).Reverse().OrderByDescending(p => p.Column))
                current = current.Insert(Math.Min(p.Column, current.Length), p.Text);
            foreach (var p in placements.Where(p => p.Where == Where.EndOfLine && p.Line == line))
                current += p.Text;

            result.Append(current);
            if (line < text.Length) result.Append('\n');
        }
        return result.ToString();
    }

    // For each original code token the index of its twin in the generated tokens, or -1 when the
    // generator left it out (an optional token). Null when they do not line up.
    private static int[]? Match(List<TSqlParserToken> original, List<TSqlParserToken> written) =>
        SqlTokenEquivalence.Align(SqlTokenEquivalence.Code(original), SqlTokenEquivalence.Code(written), out _);
}
