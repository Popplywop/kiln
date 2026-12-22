namespace Kiln.Data.Execution;

/// <summary>
/// Something that happened while a script ran. Immutable; a consumer folds them into its model in
/// the order received, which is the order SQL Server sent them.
/// </summary>
public abstract record QueryEvent;

/// <summary>A batch (one repeat of it) is about to run.</summary>
/// <param name="BatchIndex">0-based index in the script's batch list; repeats of <c>GO n</c> share it.</param>
/// <param name="Iteration">1-based repeat number.</param>
/// <param name="Repeat">Total repeats (<c>n</c> of <c>GO n</c>).</param>
/// <param name="StartLine">1-based script line where the batch text starts.</param>
public sealed record BatchStarted(int BatchIndex, int Iteration, int Repeat, int StartLine) : QueryEvent;

/// <summary>A result set's metadata arrived; its rows follow as <see cref="RowsReceived"/>.</summary>
/// <param name="BatchIndex">Batch it belongs to.</param>
/// <param name="ResultSetIndex">0-based, counted from the start of the whole run, not the batch.</param>
/// <param name="Columns">Column metadata.</param>
public sealed record ResultSetStarted(int BatchIndex, int ResultSetIndex, IReadOnlyList<ColumnInfo> Columns) : QueryEvent;

/// <summary>
/// A slice of a result set's rows: up to <see cref="QueryRunOptions.RowBatchSize"/> rows, or fewer
/// when <see cref="QueryRunOptions.RowFlushInterval"/> passed or the server stalled. Values are raw
/// provider values (SQL NULL is <c>null</c>); <see cref="CellFormatter"/> makes display text.
/// </summary>
public sealed record RowsReceived(int BatchIndex, int ResultSetIndex, IReadOnlyList<object?[]> Rows) : QueryEvent;

/// <summary>
/// A result set reached <see cref="QueryRunOptions.MaxRows"/>: no more of its rows are delivered, and
/// <see cref="ResultSetCompleted"/> follows at once. The server still sends the rest and the runner reads past it without
/// keeping it, so a later statement of the batch is not lost to a cancel.
/// </summary>
/// <param name="BatchIndex">Batch it belongs to.</param>
/// <param name="ResultSetIndex">As in <see cref="ResultSetStarted"/>.</param>
/// <param name="Limit">The limit that was reached.</param>
public sealed record ResultSetTruncated(int BatchIndex, int ResultSetIndex, long Limit) : QueryEvent;

/// <summary>A result set has no more rows.</summary>
/// <param name="BatchIndex">Batch it belongs to.</param>
/// <param name="ResultSetIndex">As in <see cref="ResultSetStarted"/>.</param>
/// <param name="RowCount">Rows delivered: all it returned, or <see cref="QueryRunOptions.MaxRows" /> after a <see cref="ResultSetTruncated"/>.</param>
public sealed record ResultSetCompleted(int BatchIndex, int ResultSetIndex, long RowCount) : QueryEvent;

/// <summary>
/// A statement finished and reported a row count (the "(3 rows affected)" line). SQL Server sends
/// one per statement unless <c>SET NOCOUNT ON</c>, including SELECTs, so it follows the matching
/// <see cref="ResultSetCompleted"/> for those.
/// </summary>
public sealed record RecordsAffected(int BatchIndex, long Count) : QueryEvent;

/// <summary>Fields shared by <see cref="InfoMessage"/> and <see cref="QueryError"/>.</summary>
public abstract record ServerMessage : QueryEvent
{
    /// <summary>Batch that produced it; -1 if it came from outside any batch (a failure to run at all).</summary>
    public required int BatchIndex { get; init; }
    /// <summary>The message text.</summary>
    public required string Message { get; init; }
    /// <summary>Error number; 0 for PRINT, 50000 for a plain RAISERROR.</summary>
    public int Number { get; init; }
    /// <summary>Severity (class): 0-10 informational, 11 and up errors.</summary>
    public int Severity { get; init; }
    /// <summary>State.</summary>
    public int State { get; init; }
    /// <summary>Line within the batch (or within <see cref="Procedure"/>), 1-based; 0 if unknown.</summary>
    public int LineNumber { get; init; }
    /// <summary>Stored procedure, function or trigger that raised it, or null.</summary>
    public string? Procedure { get; init; }
    /// <summary>
    /// Line in the whole script (batch start line plus <see cref="LineNumber"/>), or null when it is
    /// not in script text: raised inside a procedure, or no line given.
    /// </summary>
    public int? ScriptLine { get; init; }
}

/// <summary>A PRINT, or a RAISERROR/server message with severity 10 or lower.</summary>
public sealed record InfoMessage : ServerMessage;

/// <summary>An error with severity 11 or higher, or a failure to execute.</summary>
public sealed record QueryError : ServerMessage;

/// <summary>A batch (one repeat of it) finished, with or without errors.</summary>
/// <param name="BatchIndex">As in <see cref="BatchStarted"/>.</param>
/// <param name="Iteration">As in <see cref="BatchStarted"/>.</param>
/// <param name="Elapsed">Wall time of this batch run.</param>
/// <param name="HadError">True if an error was reported during it.</param>
public sealed record BatchCompleted(int BatchIndex, int Iteration, TimeSpan Elapsed, bool HadError) : QueryEvent;

/// <summary>The whole script ran (errors in some batches do not stop later ones). Always the last event unless cancelled.</summary>
/// <param name="Elapsed">Wall time of the run.</param>
/// <param name="ErrorCount">Errors reported.</param>
public sealed record QueryCompleted(TimeSpan Elapsed, int ErrorCount) : QueryEvent;

/// <summary>The run was cancelled; the last event, in place of <see cref="QueryCompleted"/>.</summary>
/// <param name="Elapsed">Wall time until the cancel took effect.</param>
public sealed record QueryCancelled(TimeSpan Elapsed) : QueryEvent;
