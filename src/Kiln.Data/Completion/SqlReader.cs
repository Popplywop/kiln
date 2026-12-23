namespace Kiln.Data.Completion;

/// <summary>
/// Reads T-SQL tokens straight from the characters, comments left out, without allocating: for what has to look at a whole batch
/// on each keystroke, where <see cref="SqlWindow"/> (which lexes with ScriptDom) is for the statement at the cursor. A struct, so a
/// copy is a place to come back to.
/// </summary>
/// <param name="text">The script.</param>
/// <param name="start">Offset to start at, outside any comment or string.</param>
/// <param name="end">Offset to stop at.</param>
/// <param name="bracketStart">A <c>[</c> that is being typed and has no end yet, read as a letter; -1 for none.</param>
internal struct SqlReader(string text, int start, int end, int bracketStart = -1)
{
    /// <summary>What a token is.</summary>
    public enum Kind
    {
        /// <summary>There are no more.</summary>
        End,

        /// <summary>A keyword or a plain name.</summary>
        Word,

        /// <summary>A name in brackets or double quotes.</summary>
        Quoted,

        /// <summary>A <c>@variable</c>.</summary>
        Variable,

        /// <summary>One character of punctuation or an operator.</summary>
        Punct,

        /// <summary>A string, a number, a <c>@@value</c>.</summary>
        Other,
    }

    private int _at = start;

    /// <summary>Where the last token read starts.</summary>
    public int Start { get; private set; } = start;

    /// <summary>Where it ends.</summary>
    public readonly int End => _at;

    /// <summary>Its text.</summary>
    public readonly ReadOnlySpan<char> Text => text.AsSpan(Start, _at - Start);

    /// <summary>The script from <paramref name="from"/> to <paramref name="to"/>.</summary>
    public readonly ReadOnlySpan<char> Slice(int from, int to) => text.AsSpan(from, to - from);

    /// <summary>Whether the last token is the punctuation character <paramref name="c"/>, given that it is of kind <see cref="Kind.Punct"/>.</summary>
    public readonly bool Is(char c) => _at - Start == 1 && text[Start] == c;

    /// <summary>Whether the last token is the word <paramref name="word"/>, in any case.</summary>
    public readonly bool Is(string word) => Text.Equals(word, StringComparison.OrdinalIgnoreCase);

    /// <summary>Moves to the next token.</summary>
    public Kind Next()
    {
        while (_at < end)
        {
            var c = text[_at];
            if (char.IsWhiteSpace(c)) _at++;
            else if (c == '-' && Peek(1) == '-') { while (_at < end && text[_at] != '\n') _at++; }
            else if (c == '/' && Peek(1) == '*') SkipBlockComment();
            else break;
        }
        Start = _at;
        if (_at >= end) return Kind.End;

        var first = text[_at++];
        switch (first)
        {
            case '\'': SkipTo('\''); return Kind.Other;
            case '"': SkipTo('"'); return Kind.Quoted;
            case '[' when Start != bracketStart: SkipTo(']'); return Kind.Quoted;
        }
        if (first is 'N' or 'n' && Peek(0) == '\'') { _at++; SkipTo('\''); return Kind.Other; }
        if (!IsNameChar(first) && Start != bracketStart) return Kind.Punct;
        while (_at < end && IsNameChar(text[_at])) _at++;
        if (first == '@') return _at - Start > 1 && text[Start + 1] != '@' ? Kind.Variable : Kind.Other;
        return char.IsDigit(first) ? Kind.Other : Kind.Word;
    }

    /// <summary>After a <c>(</c>, moves to the <c>)</c> that closes it; false when there is none.</summary>
    public bool SkipParentheses()
    {
        for (var depth = 1; depth > 0;)
        {
            var kind = Next();
            if (kind == Kind.End) return false;
            if (kind == Kind.Punct) depth += Is('(') ? 1 : Is(')') ? -1 : 0;
        }
        return true;
    }

    private readonly char Peek(int by) => _at + by < end ? text[_at + by] : '\0';

    private static bool IsNameChar(char c) => char.IsLetterOrDigit(c) || c is '_' or '@' or '#' or '$';

    // Past the closing character; doubled, it stands for itself.
    private void SkipTo(char close)
    {
        while (_at < end)
        {
            if (text[_at++] != close) continue;
            if (_at < end && text[_at] == close) { _at++; continue; }
            return;
        }
    }

    private void SkipBlockComment()
    {
        var depth = 0;
        while (_at < end)
        {
            if (text[_at] == '/' && Peek(1) == '*') { depth++; _at += 2; }
            else if (text[_at] == '*' && Peek(1) == '/') { _at += 2; if (--depth == 0) return; }
            else _at++;
        }
    }
}
