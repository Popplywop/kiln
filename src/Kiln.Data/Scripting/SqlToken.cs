namespace Kiln.Data.Scripting;

/// <summary>A highlighted span of a script. Whitespace is not reported.</summary>
/// <param name="Start">Absolute character offset in the script.</param>
/// <param name="Length">Length in characters.</param>
/// <param name="Kind">Classification.</param>
public readonly record struct SqlToken(int Start, int Length, SqlTokenKind Kind)
{
    /// <summary>Offset just past the token.</summary>
    public int End => Start + Length;
}
