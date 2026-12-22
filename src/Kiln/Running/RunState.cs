using Kiln.Data.Execution;

namespace Kiln.Running;

/// <summary>A run in progress.</summary>
internal sealed record RunState
{
    /// <summary>Identifies the run in its messages and its subscription key.</summary>
    public required int Id { get; init; }

    /// <summary>Stops it.</summary>
    public required RunHandle Handle { get; init; }

    /// <summary>Text being run.</summary>
    public required string Script { get; init; }

    /// <summary>Script line of the first line of <see cref="Script"/>.</summary>
    public int StartLine { get; init; } = 1;

    /// <summary>Which plans the run collects.</summary>
    public PlanMode Plan { get; init; }

    /// <summary>Seconds a batch may run, as settled when the run started; 0 for no limit.</summary>
    public int TimeoutSeconds { get; init; }

    /// <summary>Most rows kept per result set, as settled when the run started; 0 for no limit.</summary>
    public long MaxRows { get; init; }

    /// <summary>Whether the run asks the server for STATISTICS IO and TIME.</summary>
    public bool Statistics { get; init; }

    /// <summary>For a debug step or the watches: what to send in place of <see cref="Script"/>; null for a run of the script.</summary>
    public Debugging.DebugWork? Debug { get; init; }

    /// <summary>When the subscription began, once it has told us.</summary>
    public DateTimeOffset? Started { get; init; }

    /// <summary>The latest clock reading; elapsed time is measured to it.</summary>
    public DateTimeOffset Now { get; init; }

    /// <summary>The user asked to cancel and the run has not yet said it stopped.</summary>
    public bool Cancelling { get; init; }

    /// <summary>Time since the run began.</summary>
    public TimeSpan Elapsed => Started is { } s && Now > s ? Now - s : TimeSpan.Zero;
}

/// <summary>How the last finished run went, for the status bar.</summary>
/// <param name="Elapsed">Wall time.</param>
/// <param name="Rows">Rows returned across all result sets.</param>
/// <param name="Errors">Errors reported.</param>
/// <param name="Cancelled">Whether it was cancelled.</param>
/// <param name="Failure">Why it could not start, or null.</param>
internal sealed record RunSummary(TimeSpan Elapsed, long Rows, int Errors, bool Cancelled, string? Failure = null);

/// <summary>
/// What a buffer has changed about how its runs are limited with <c>:set</c>; a null field defers to the connection's value, then the setting.
/// </summary>
/// <param name="TimeoutSeconds">Seconds a batch may run (0 for no limit), or null.</param>
/// <param name="MaxRows">Most rows kept per result set (0 for no limit), or null.</param>
internal sealed record RunLimits(int? TimeoutSeconds = null, long? MaxRows = null)
{
    /// <summary>Whether it changes nothing.</summary>
    public bool IsEmpty => TimeoutSeconds is null && MaxRows is null;
}
