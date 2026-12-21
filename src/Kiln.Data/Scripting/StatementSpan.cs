namespace Kiln.Data.Scripting;

/// <summary>Where the "current statement" is, found by <see cref="StatementLocator"/>.</summary>
/// <param name="Start">Offset of the first character, in the original script.</param>
/// <param name="Length">Length in characters; the text has no leading or trailing whitespace.</param>
/// <param name="StartLine">1-based line of <paramref name="Start"/>.</param>
/// <param name="Source">How it was found.</param>
public readonly record struct StatementSpan(int Start, int Length, int StartLine, StatementSource Source)
{
    /// <summary>Offset just past the last character.</summary>
    public int End => Start + Length;

    /// <summary>The span's text in <paramref name="script"/>.</summary>
    public string Text(string script) => script.Substring(Start, Length);
}

/// <summary>How a <see cref="StatementSpan"/> was found.</summary>
public enum StatementSource
{
    /// <summary>A statement of a batch that parsed cleanly.</summary>
    Statement,
    /// <summary>The blank-line-delimited block, because the batch did not parse.</summary>
    Block,
}
