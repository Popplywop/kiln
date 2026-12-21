namespace Kiln.Data.Scripting;

/// <summary>One batch of a script, as split on <c>GO</c>.</summary>
/// <param name="Text">The batch text exactly as in the script (not trimmed, no <c>GO</c> line).</param>
/// <param name="Start">Offset of <paramref name="Text"/> in the original script.</param>
/// <param name="StartLine">1-based line in the original script of the first character of <paramref name="Text"/>.
/// A server error line number is relative to the batch; add <c>StartLine - 1</c> to get the script line.</param>
/// <param name="Repeat">How many times to run it (<c>GO 3</c> gives 3, plain <c>GO</c> or no <c>GO</c> gives 1).</param>
public sealed record ScriptBatch(string Text, int Start, int StartLine, int Repeat)
{
    /// <summary>Length of <see cref="Text"/>.</summary>
    public int Length => Text.Length;
}
