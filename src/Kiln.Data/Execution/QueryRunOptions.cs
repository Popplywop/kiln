namespace Kiln.Data.Execution;

/// <summary>Tuning for <see cref="QueryRunner"/>.</summary>
/// <param name="RowBatchSize">Most rows in one <see cref="RowsReceived"/>.</param>
/// <param name="RowFlushInterval">Longest rows are held back before being sent on, so a slow trickle still shows up.</param>
/// <param name="CommandTimeoutSeconds">Per-batch timeout; 0 means none, as in SSMS.</param>
/// <param name="Plan">Whether to collect execution plans, and which kind.</param>
/// <param name="MaxRows">
/// Most rows kept of each result set; 0 means no limit. Rows past it are read off the connection and dropped rather than
/// the command cancelled, so the rest of the batch still runs (see <see cref="ResultSetTruncated"/>).
/// </param>
/// <param name="Statistics">
/// Whether to run with <c>SET STATISTICS IO, TIME ON</c>, so the server reports each statement's reads and times as
/// info messages. Ignored for an estimated plan, which executes nothing.
/// </param>
public sealed record QueryRunOptions(
    int RowBatchSize = 1000,
    TimeSpan? RowFlushInterval = null,
    int CommandTimeoutSeconds = 0,
    PlanMode Plan = PlanMode.None,
    long MaxRows = 0,
    bool Statistics = false)
{
    /// <summary>The flush interval in effect: 50 ms unless set.</summary>
    public TimeSpan EffectiveFlushInterval => RowFlushInterval ?? TimeSpan.FromMilliseconds(50);
}

/// <summary>Which execution plans a run collects.</summary>
public enum PlanMode
{
    /// <summary>None.</summary>
    None,

    /// <summary>
    /// The estimated plan of each batch, with <c>SET SHOWPLAN_XML ON</c>: nothing is executed, and each
    /// batch answers with one result set holding the plan XML.
    /// </summary>
    Estimated,

    /// <summary>
    /// The actual plan of each statement, with <c>SET STATISTICS XML ON</c>: the script runs normally and
    /// each statement is followed by an extra result set holding its plan XML.
    /// </summary>
    Actual,
}
