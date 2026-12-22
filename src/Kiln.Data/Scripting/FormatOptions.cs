namespace Kiln.Data.Scripting;

/// <summary>How <see cref="SqlFormatter"/> writes keywords.</summary>
public enum KeywordCase
{
    /// <summary><c>SELECT</c>, <c>FROM</c>: the usual T-SQL convention.</summary>
    Upper,
    /// <summary><c>select</c>, <c>from</c>.</summary>
    Lower,
    /// <summary><c>Select</c>, <c>From</c>.</summary>
    Pascal,
}

/// <summary>
/// The few choices <see cref="SqlFormatter"/> offers. Everything else (where clauses start, how a
/// join is laid out, what is written on one line) is ScriptDom's own layout, unchanged, so that
/// output does not depend on a growing list of knobs.
/// </summary>
public sealed record FormatOptions
{
    /// <summary>How keywords are cased. Identifiers, built-in function names and literals are never recased.</summary>
    public KeywordCase KeywordCase { get; init; } = KeywordCase.Upper;

    /// <summary>Spaces per indent level, 1 to 8 (anything else is brought into range).</summary>
    public int IndentSize { get; init; } = 4;

    /// <summary>
    /// Whether the bodies of clauses line up in one column (<c>SELECT   a</c>, <c>FROM     t</c>) rather
    /// than following the keyword after one space. Off: aligned bodies leave wide gaps after short
    /// keywords, and a long keyword such as <c>ORDER BY</c> sets the column for the whole statement.
    /// </summary>
    public bool AlignClauseBodies { get; init; }

    /// <summary>Whether each <c>AND</c>/<c>OR</c> predicate of a <c>WHERE</c> or <c>HAVING</c> goes on its own line.</summary>
    public bool PredicatePerLine { get; init; } = true;

    /// <summary>The indent size within its allowed range.</summary>
    public int EffectiveIndentSize => Math.Clamp(IndentSize, 1, 8);
}
