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
}

/// <summary>One display line of the Messages tab.</summary>
internal sealed record LogLine(LogKind Kind, string Text)
{
    /// <summary>
    /// The 1-based script line an error points at, so the editor can jump to it, or null.
    /// Only set on an error's header line.
    /// </summary>
    public int? ScriptLine { get; init; }
}
