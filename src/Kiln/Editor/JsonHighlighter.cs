using Kiln.Data.Scripting;

namespace Kiln.Editor;

/// <summary>
/// Turns JSON, with comments, into highlight tokens. It reads text that is half typed as well as text that is done: a string
/// without its closing quote ends with its line, so the rest of the file keeps its colours.
/// </summary>
internal static class JsonHighlighter
{
    /// <summary>The tokens of <paramref name="text"/> in order, in the kinds the palette has colours for: a property's name is a variable, true, false and null are keywords.</summary>
    public static IReadOnlyList<SqlToken> Tokenize(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var tokens = new List<SqlToken>();
        // A string is a name when a colon turns out to follow it.
        var lastString = -1;
        for (var at = 0; at < text.Length;)
        {
            var c = text[at];
            if (char.IsWhiteSpace(c)) { at++; continue; }
            var (length, kind) = c switch
            {
                '"' => (StringLength(text, at), SqlTokenKind.String),
                '/' when at + 1 < text.Length && text[at + 1] is '/' or '*' => (CommentLength(text, at), SqlTokenKind.Comment),
                '{' or '}' or '[' or ']' or ',' or ':' => (1, SqlTokenKind.Operator),
                _ => Word(text, at),
            };
            if (kind == SqlTokenKind.String) lastString = tokens.Count;
            else if (kind != SqlTokenKind.Comment)
            {
                if (c == ':' && lastString >= 0) tokens[lastString] = new SqlToken(tokens[lastString].Start, tokens[lastString].Length, SqlTokenKind.Variable);
                lastString = -1;
            }
            tokens.Add(new SqlToken(at, length, kind));
            at += length;
        }
        return tokens;
    }

    private static int StringLength(string text, int start)
    {
        for (var at = start + 1; at < text.Length; at++)
        {
            if (text[at] == '"') return at + 1 - start;
            if (text[at] is '\r' or '\n') return at - start;
            if (text[at] == '\\' && at + 1 < text.Length && text[at + 1] is not ('\r' or '\n')) at++;
        }
        return text.Length - start;
    }

    private static int CommentLength(string text, int start)
    {
        if (text[start + 1] == '/') return text.AsSpan(start).IndexOfAny('\r', '\n') is >= 0 and var line ? line : text.Length - start;
        return text.IndexOf("*/", start + 2, StringComparison.Ordinal) is >= 0 and var close ? close + 2 - start : text.Length - start;
    }

    private static (int Length, SqlTokenKind Kind) Word(string text, int start)
    {
        var at = start + 1;
        while (at < text.Length && (char.IsLetterOrDigit(text[at]) || text[at] is '.' or '+' or '-' or '_')) at++;
        var word = text.AsSpan(start, at - start);
        return (word.Length, word is "true" or "false" or "null" ? SqlTokenKind.Keyword
            : char.IsAsciiDigit(word[0]) || (word[0] == '-' && word.Length > 1) ? SqlTokenKind.Number
            : SqlTokenKind.Other);
    }
}
