namespace Kiln.Data.Scripting;

/// <summary>A statement or batch <see cref="SqlFormatter"/> left as it found it, and why.</summary>
/// <param name="Line">1-based line in the script where the statement or batch starts.</param>
/// <param name="Message">What happened, in a sentence.</param>
public sealed record FormatNote(int Line, string Message);

/// <summary>
/// A stretch of the script and where it went. Formatted statements and untouched batches are listed;
/// the text between them (blank lines, <c>GO</c> lines, comments between statements) is not, and
/// <see cref="FormatResult.MapOffset"/> treats it as moved by whatever the segment before it moved by.
/// </summary>
/// <param name="OldStart">Offset in the script.</param>
/// <param name="OldLength">Length in the script.</param>
/// <param name="NewStart">Offset in <see cref="FormatResult.Text"/>.</param>
/// <param name="NewLength">Length in <see cref="FormatResult.Text"/>.</param>
/// <param name="Verbatim">Copied as it was, so offsets inside it map one to one.</param>
public readonly record struct FormatSegment(int OldStart, int OldLength, int NewStart, int NewLength, bool Verbatim)
{
    /// <summary>Offset just past the segment in the script.</summary>
    public int OldEnd => OldStart + OldLength;

    /// <summary>Offset just past the segment in the result.</summary>
    public int NewEnd => NewStart + NewLength;
}

/// <summary>What <see cref="SqlFormatter.Format"/> made of a script.</summary>
public sealed class FormatResult
{
    private readonly string _original;
    private readonly IReadOnlyList<FormatSegment> _segments;

    internal FormatResult(string original, string text, IReadOnlyList<ScriptError> errors, IReadOnlyList<FormatNote> skipped, IReadOnlyList<FormatSegment> segments)
    {
        _original = original;
        Text = text;
        Errors = errors;
        Skipped = skipped;
        _segments = segments;
    }

    /// <summary>
    /// The formatted script. Batches that did not parse are in it exactly as they were, so it is always
    /// complete; callers that want all-or-nothing check <see cref="Errors"/>.
    /// </summary>
    public string Text { get; }

    /// <summary>Syntax errors, positioned in the original script. Their batches are untouched in <see cref="Text"/>.</summary>
    public IReadOnlyList<ScriptError> Errors { get; }

    /// <summary>Statements and batches that parsed but were left as they were (see <see cref="FormatNote"/>).</summary>
    public IReadOnlyList<FormatNote> Skipped { get; }

    /// <summary>Where each formatted statement and each untouched batch went.</summary>
    public IReadOnlyList<FormatSegment> Segments => _segments;

    /// <summary>Whether <see cref="Text"/> differs from the script.</summary>
    public bool Changed => !string.Equals(Text, _original, StringComparison.Ordinal);

    /// <summary>
    /// Where <paramref name="offset"/> of the script is in <see cref="Text"/>, roughly. Inside a
    /// formatted statement the position is the same number of non-blank characters from its start
    /// (formatting moves and adds blanks, rarely much else); elsewhere it moves with the text before it.
    /// </summary>
    public int MapOffset(int offset)
    {
        offset = Math.Clamp(offset, 0, _original.Length);
        var delta = 0;
        foreach (var s in _segments)
        {
            if (offset >= s.OldEnd) { delta = s.NewEnd - s.OldEnd; continue; }
            if (offset < s.OldStart) break;
            if (s.Verbatim) return s.NewStart + (offset - s.OldStart);

            var seen = 0;
            for (var i = s.OldStart; i < offset; i++) if (!char.IsWhiteSpace(_original[i])) seen++;
            var at = s.NewStart;
            while (at < s.NewEnd)
            {
                if (!char.IsWhiteSpace(Text[at])) { if (seen == 0) break; seen--; }
                at++;
            }
            return at;
        }
        return Math.Clamp(offset + delta, 0, Text.Length);
    }
}
