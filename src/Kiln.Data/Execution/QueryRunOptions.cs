namespace Kiln.Data.Execution;

/// <summary>Tuning for <see cref="QueryRunner"/>.</summary>
/// <param name="RowBatchSize">Most rows in one <see cref="RowsReceived"/>.</param>
/// <param name="RowFlushInterval">Longest rows are held back before being sent on, so a slow trickle still shows up.</param>
/// <param name="CommandTimeoutSeconds">Per-batch timeout; 0 means none, as in SSMS.</param>
public sealed record QueryRunOptions(
    int RowBatchSize = 1000,
    TimeSpan? RowFlushInterval = null,
    int CommandTimeoutSeconds = 0)
{
    /// <summary>The flush interval in effect: 50 ms unless set.</summary>
    public TimeSpan EffectiveFlushInterval => RowFlushInterval ?? TimeSpan.FromMilliseconds(50);
}
