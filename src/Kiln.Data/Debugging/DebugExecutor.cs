using System.Collections.Immutable;
using System.Runtime.CompilerServices;

using Kiln.Data.Execution;

namespace Kiln.Data.Debugging;

/// <summary>Something that happened while a debug request ran on the server.</summary>
public abstract record DebugEvent;

/// <summary>A result set, row batch or message of the statement, as a normal run reports it.</summary>
/// <param name="Event">The event, its result set numbered on from the ones the session already showed.</param>
public sealed record DebugQueryEvent(QueryEvent Event) : DebugEvent;

/// <summary>The request is done; always the last event.</summary>
/// <param name="Outcome">How it went.</param>
public sealed record DebugCompleted(DebugOutcome Outcome) : DebugEvent;

/// <summary>Runs <see cref="DebugRequest"/>s on a session. An interface so the interpreter's tests drive it with a fake.</summary>
public interface IDebugExecutor
{
    /// <summary>Runs <paramref name="request"/>: the statement's own results and messages, then its outcome.</summary>
    /// <param name="request">What to run.</param>
    /// <param name="resultSetBase">Result sets the session has shown so far, so this one's are numbered after them.</param>
    /// <param name="cancellationToken">Cancels the statement on the server.</param>
    IAsyncEnumerable<DebugEvent> RunAsync(DebugRequest request, int resultSetBase, CancellationToken cancellationToken = default);

    /// <summary>Evaluates a watch expression.</summary>
    /// <param name="expression">The expression as the user typed it, for the result.</param>
    /// <param name="request">Its request, from <see cref="DebugState.WatchRequest"/>.</param>
    /// <param name="cancellationToken">Cancels it.</param>
    Task<WatchValue> WatchAsync(string expression, DebugRequest request, CancellationToken cancellationToken = default);
}

/// <summary>
/// Runs debug requests on one <see cref="SqlSession"/>, through the same <see cref="QueryRunner"/> a normal run uses,
/// so results, messages, errors, row limits and cancelling behave as they do there. The capture row
/// (<see cref="DebugBatch"/>) is taken out of the stream and becomes the <see cref="DebugOutcome"/>.
/// </summary>
/// <param name="session">The debug session's connection: one session, so temp tables, cursors and the transaction persist from statement to statement.</param>
/// <param name="options">Row limits and timeout, as for a normal run.</param>
public sealed class DebugExecutor(SqlSession session, QueryRunOptions? options = null) : IDebugExecutor
{
    /// <inheritdoc/>
    public async IAsyncEnumerable<DebugEvent> RunAsync(DebugRequest request, int resultSetBase, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var built = DebugBatch.Build(request);
        int? capture = null;
        var captureDone = false;
        object?[]? row = null;
        CaughtError? error = null;
        var cancelled = false;

        await foreach (var e in new QueryRunner(session, options).RunAsync(built.Sql, built.StartLine, cancellationToken).ConfigureAwait(false))
        {
            switch (e)
            {
                case ResultSetStarted s when s.Columns.Count > 0 && s.Columns[0].Name == DebugBatch.CaptureColumn:
                    capture = s.ResultSetIndex;
                    continue;
                case RowsReceived r when r.ResultSetIndex == capture:
                    row ??= r.Rows.Count > 0 ? r.Rows[0] : null;
                    continue;
                case ResultSetTruncated t when t.ResultSetIndex == capture:
                    continue;
                case ResultSetCompleted c when c.ResultSetIndex == capture:
                    captureDone = true;
                    continue;
                // The capture's own "(1 row affected)" comes after it; nothing of the statement does.
                case RecordsAffected when captureDone:
                    continue;
                case BatchStarted or BatchCompleted or QueryCompleted:
                    continue;
                case QueryCancelled:
                    cancelled = true;
                    continue;
                // "Uncommittable transaction is detected at the end of the batch": the batch is one statement only because of the
                // debugger, and the capture row already told it (DebugState.WithDoomed).
                case QueryError { Number: 3998 } when captureDone:
                    continue;
                case QueryError q:
                    error ??= new CaughtError(q.Number, q.Message, q.Severity, q.State, q.LineNumber > 0 ? q.LineNumber : null, q.Procedure, q.ScriptLine);
                    yield return new DebugQueryEvent(q);
                    continue;
                case ResultSetStarted s:
                    yield return new DebugQueryEvent(s with { ResultSetIndex = s.ResultSetIndex + resultSetBase });
                    continue;
                case RowsReceived r:
                    yield return new DebugQueryEvent(r with { ResultSetIndex = r.ResultSetIndex + resultSetBase });
                    continue;
                case ResultSetTruncated t:
                    yield return new DebugQueryEvent(t with { ResultSetIndex = t.ResultSetIndex + resultSetBase });
                    continue;
                case ResultSetCompleted c:
                    yield return new DebugQueryEvent(c with { ResultSetIndex = c.ResultSetIndex + resultSetBase });
                    continue;
                default:
                    yield return new DebugQueryEvent(e);
                    continue;
            }
        }

        DebugOutcome outcome;
        if (cancelled)
            outcome = new DebugOutcome(false, ImmutableDictionary<string, object?>.Empty, Cancelled: true, TranCount: await TranCountAsync().ConfigureAwait(false));
        else if (request.Kind == DebugRequestKind.Resolve)
            outcome = new DebugOutcome(error is null, ImmutableDictionary<string, object?>.Empty, Error: error, TranCount: await TranCountAsync().ConfigureAwait(false))
            {
                Lookup = row is null ? null : DebugCalls.ReadLookup(row),
            };
        else if (request.Kind == DebugRequestKind.Raw)
            outcome = new DebugOutcome(true, ImmutableDictionary<string, object?>.Empty, Error: error, TranCount: await TranCountAsync().ConfigureAwait(false));
        else if (row is not null)
            outcome = DebugBatch.Read(request, row) with { Error = error };
        else
            // No capture row: an error ended the batch before it (or the connection died).
            outcome = new DebugOutcome(false, ImmutableDictionary<string, object?>.Empty,
                Error: error ?? new CaughtError(0, "The statement's batch ended before the debugger could read its values.", 16),
                TranCount: await TranCountAsync().ConfigureAwait(false));
        yield return new DebugCompleted(outcome);
    }

    /// <inheritdoc/>
    public async Task<WatchValue> WatchAsync(string expression, DebugRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Kind == DebugRequestKind.WatchRows) return await WatchRowsAsync(expression, request, cancellationToken).ConfigureAwait(false);
        var built = DebugBatch.Build(request);
        int? set = null;
        string type = "";
        object? value = null;
        string? error = null;
        await foreach (var e in new QueryRunner(session, options).RunAsync(built.Sql, built.StartLine, cancellationToken).ConfigureAwait(false))
        {
            switch (e)
            {
                case ResultSetStarted s when s.Columns.Count > 1 && s.Columns[0].Name == DebugBatch.WatchColumn:
                    set = s.ResultSetIndex;
                    type = s.Columns[1].TypeName;
                    break;
                case RowsReceived r when r.ResultSetIndex == set && r.Rows.Count > 0 && r.Rows[0].Length > 1:
                    value = r.Rows[0][1];
                    break;
                case QueryError q:
                    error ??= q.Message;
                    break;
                case QueryCancelled:
                    error ??= "Cancelled.";
                    break;
            }
        }
        if (error is not null) error = await WithLostWorkAsync(request, error).ConfigureAwait(false);
        return new WatchValue(expression, error is null ? value : null, type, error);
    }

    private async Task<WatchValue> WatchRowsAsync(string expression, DebugRequest request, CancellationToken cancellationToken)
    {
        var built = DebugBatch.Build(request);
        IReadOnlyList<ColumnInfo> columns = [];
        var rows = new List<object?[]>();
        var more = false;
        string? error = null;
        var limited = (options ?? new QueryRunOptions()) with { MaxRows = request.MaxRows };
        await foreach (var e in new QueryRunner(session, limited).RunAsync(built.Sql, built.StartLine, cancellationToken).ConfigureAwait(false))
        {
            switch (e)
            {
                case ResultSetStarted s:
                    columns = s.Columns;
                    break;
                case RowsReceived r:
                    rows.AddRange(r.Rows);
                    break;
                case ResultSetTruncated:
                    more = true;
                    break;
                case QueryError q:
                    error ??= q.Message;
                    break;
                case QueryCancelled:
                    error ??= "Cancelled.";
                    break;
            }
        }
        if (error is not null) error = await WithLostWorkAsync(request, error).ConfigureAwait(false);
        return new WatchValue(expression, null, "", error) { Rows = error is null ? new WatchRows(columns, rows, more) : null };
    }

    /// <summary>
    /// Ends a debug session: commits or rolls back every transaction open on the session (the debugger's and any the
    /// script left), then runs <paramref name="cleanupSql"/>, after the rollback so a rollback cannot bring back what it
    /// drops. Returns the transactions left open (normally 0).
    /// </summary>
    /// <param name="commit">Commit or roll back; null leaves an open transaction as it is.</param>
    /// <param name="cleanupSql">What removes the debugger's leftovers, or null.</param>
    /// <param name="cancellationToken">Cancels it.</param>
    /// <exception cref="InvalidOperationException">The server refused (a doomed transaction cannot be committed).</exception>
    public async Task<int?> EndAsync(bool? commit, string? cleanupSql, CancellationToken cancellationToken = default)
    {
        var left = commit is { } c
            ? await session.EndTransactionAsync(c, cancellationToken).ConfigureAwait(false)
            : await session.ReadTranCountAsync(cancellationToken).ConfigureAwait(false);
        if (cleanupSql is null) return left;
        await foreach (var _ in new QueryRunner(session, options).RunAsync(cleanupSql, 1, cancellationToken).ConfigureAwait(false)) { }
        // Under SET IMPLICIT_TRANSACTIONS ON the cleanup itself opens one.
        if (left == 0 && await session.ReadTranCountAsync(cancellationToken).ConfigureAwait(false) > 0)
            left = await session.EndTransactionAsync(commit: true, cancellationToken).ConfigureAwait(false);
        return left;
    }

    // Some errors (a failed conversion) roll the transaction back whatever the settings. Nothing can stop that, so it is said.
    private async Task<string> WithLostWorkAsync(DebugRequest request, string error) =>
        request.System.TranCount > 0 && await TranCountAsync().ConfigureAwait(false) == 0 ? "This watch's error rolled back the script's changes so far: " + error : error;

    private async Task<int?> TranCountAsync()
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        return await session.ReadTranCountAsync(limit.Token).ConfigureAwait(false);
    }
}
