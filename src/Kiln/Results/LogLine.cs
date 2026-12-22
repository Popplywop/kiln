namespace Kiln.Results;

/// <summary>What a line of the Messages tab is, which decides how it is styled.</summary>
internal enum LogKind
{
    /// <summary>PRINT and low-severity messages.</summary>
    Info,

    /// <summary>An error header or its text.</summary>
    Error,

    /// <summary>"(N rows affected)".</summary>
    Rows,

    /// <summary>Run bookkeeping: completion time, cancellation.</summary>
    Meta,

    /// <summary>A line of STATISTICS IO or TIME, which the Stats tab has as numbers; shown muted.</summary>
    Stats,
}

/// <summary>One display line of the Messages tab.</summary>
internal sealed record LogLine(LogKind Kind, string Text)
{
    /// <summary>
    /// The 1-based script line an error points at, so the editor can jump to it, or null. Set on every line of
    /// the error (its header and its message), so Enter works wherever the cursor is in it.
    /// </summary>
    public int? ScriptLine { get; init; }

    /// <summary>The first line of an error ("Msg 208, Level 16..."): the one next/previous error steps between.</summary>
    public bool IsHeader { get; init; }
}
