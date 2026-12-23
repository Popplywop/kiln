using Kiln.Data.Scripting;

namespace Kiln.Data.Completion;

/// <summary>What a token is, as far as completion cares.</summary>
internal enum Tk
{
    /// <summary>A keyword or an unquoted identifier (<c>#temp</c> too).</summary>
    Word,

    /// <summary>A <c>[bracketed]</c> or <c>"double-quoted"</c> identifier.</summary>
    Quoted,

    /// <summary>A string literal.</summary>
    Str,

    /// <summary>A number.</summary>
    Num,

    /// <summary>A <c>@variable</c>.</summary>
    Var,

    /// <summary>An operator or punctuation, one character each (<c>&lt;=</c> is two).</summary>
    Punct,
}

/// <summary>A token with offsets into the whole script.</summary>
internal readonly record struct Tok(int Start, int End, Tk Kind);

/// <summary>
/// The tokens of a stretch of a script, comments dropped, offsets absolute. Lexed by ScriptDom (through
/// <see cref="SqlHighlighter"/>, which never fails on half-typed text) over just that stretch.
/// </summary>
internal sealed class SqlWindow
{
    private readonly string _src;
    private readonly Tok[] _tokens;

    private readonly int _start, _end, _bracketStart;

    private SqlWindow(string src, Tok[] tokens, int start, int end, int bracketStart)
    {
        (_src, _tokens) = (src, tokens);
        (_start, _end, _bracketStart) = (start, end, bracketStart);
    }

    /// <summary>Token indexes where a statement starts, 0 first (<see cref="StatementFinder"/> has the rules).</summary>
    public List<int> StatementStarts()
    {
        var starts = new List<int> { 0 };
        foreach (var offset in StatementFinder.Starts(_src, _start, _end, _bracketStart))
        {
            var i = LastEndingBy(offset) + 1;
            if (i > starts[^1] && i < Count) starts.Add(i);
        }
        return starts;
    }

    /// <summary>Number of tokens.</summary>
    public int Count => _tokens.Length;

    /// <summary>Token <paramref name="i"/>.</summary>
    public Tok this[int i] => _tokens[i];

    /// <summary>
    /// Lexes <c>script[start..end]</c>. A <c>[</c> at <paramref name="bracketStart"/> (a name being typed that has
    /// no <c>]</c> yet, which would swallow the rest of the text as one quoted name) and a <c>]</c> at the cursor
    /// are lexed as letters, so the text after the cursor still reads as what it is.
    /// </summary>
    public static SqlWindow Lex(string script, int start, int end, int bracketStart, int cursor)
    {
        var piece = script.AsSpan(start, end - start).ToString();
        if (bracketStart >= start && bracketStart < end)
        {
            var chars = piece.ToCharArray();
            chars[bracketStart - start] = '_';
            if (cursor >= start && cursor < end && chars[cursor - start] == ']') chars[cursor - start] = '_';
            piece = new string(chars);
        }

        var raw = SqlHighlighter.Tokenize(piece);
        var tokens = new List<Tok>(raw.Count);
        foreach (var t in raw)
        {
            if (t.Kind == SqlTokenKind.Comment) continue;
            var kind = t.Kind switch
            {
                SqlTokenKind.QuotedIdentifier => Tk.Quoted,
                SqlTokenKind.String => Tk.Str,
                SqlTokenKind.Number => Tk.Num,
                SqlTokenKind.Variable => Tk.Var,
                SqlTokenKind.Operator => Tk.Punct,
                SqlTokenKind.Other => char.IsLetter(piece[t.Start]) || piece[t.Start] is '_' or '#' or '$' ? Tk.Word : Tk.Punct,
                _ => Tk.Word,
            };
            tokens.Add(new Tok(start + t.Start, start + t.End, kind));
        }
        return new SqlWindow(script, [.. tokens], start, end, bracketStart);
    }

    /// <summary>The text of token <paramref name="i"/>, quotes and all.</summary>
    public ReadOnlySpan<char> Span(int i) => _src.AsSpan(_tokens[i].Start, _tokens[i].End - _tokens[i].Start);

    /// <summary>Whether token <paramref name="i"/> exists and is the word <paramref name="word"/> (any case).</summary>
    public bool IsWord(int i, string word) =>
        i >= 0 && i < _tokens.Length && _tokens[i].Kind == Tk.Word && Span(i).Equals(word, StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether token <paramref name="i"/> exists and is the single punctuation character <paramref name="c"/>.</summary>
    public bool IsPunct(int i, char c) =>
        i >= 0 && i < _tokens.Length && _tokens[i].Kind == Tk.Punct && _tokens[i].End - _tokens[i].Start == 1 && _src[_tokens[i].Start] == c;

    /// <summary>Whether token <paramref name="i"/> can be (part of) a name: a word, or a quoted name.</summary>
    public bool IsName(int i) => i >= 0 && i < _tokens.Length && _tokens[i].Kind is Tk.Word or Tk.Quoted;

    /// <summary>The kind of token <paramref name="i"/>, or null past either end.</summary>
    public Tk? KindAt(int i) => i >= 0 && i < _tokens.Length ? _tokens[i].Kind : null;

    /// <summary>A name token as the name itself: brackets and quotes taken off, doubled closers undoubled.</summary>
    public string Name(int i)
    {
        var s = Span(i);
        if (_tokens[i].Kind != Tk.Quoted || s.Length < 2) return s.ToString();
        var open = s[0];
        var close = open == '[' ? ']' : open;
        var inner = s[1..];
        if (inner.Length > 0 && inner[^1] == close) inner = inner[..^1];
        return inner.ToString().Replace(new string(close, 2), close.ToString(), StringComparison.Ordinal);
    }

    /// <summary>The upper-case text of word token <paramref name="i"/>, or an empty string for any other kind.</summary>
    public string Upper(int i) => i >= 0 && i < _tokens.Length && _tokens[i].Kind == Tk.Word ? Span(i).ToString().ToUpperInvariant() : "";

    /// <summary>Index of the last token that ends at or before <paramref name="offset"/>, or -1.</summary>
    public int LastEndingBy(int offset)
    {
        int lo = 0, hi = _tokens.Length - 1, found = -1;
        while (lo <= hi)
        {
            var mid = (lo + hi) >>> 1;
            if (_tokens[mid].End <= offset) { found = mid; lo = mid + 1; }
            else hi = mid - 1;
        }
        return found;
    }

    /// <summary>
    /// Index of the <c>)</c> that closes the <c>(</c> at <paramref name="open"/>, or <paramref name="limit"/> when
    /// it is not there yet (the user is still typing).
    /// </summary>
    public int MatchClose(int open, int limit)
    {
        var depth = 0;
        for (var i = open; i < limit; i++)
        {
            if (IsPunct(i, '(')) depth++;
            else if (IsPunct(i, ')') && --depth == 0) return i;
        }
        return limit;
    }
}
