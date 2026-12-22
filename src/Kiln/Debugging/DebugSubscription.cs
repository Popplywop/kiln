using System.Collections.Immutable;
using System.Runtime.CompilerServices;

using ConsoleForge.Core;

using Kiln.Data.Debugging;
using Kiln.Data.Execution;
using Kiln.Running;

namespace Kiln.Debugging;

/// <summary>
/// One debug step (or the watches) on the buffer's session, as a run: the model holds a <see cref="RunState"/> for it,
/// so Esc cancels it, the clock runs, and other runs wait, exactly as for F5. Its results and messages arrive as
/// <see cref="QueryEventMsg"/>s, folded into the pane like a run's; the last message is the outcome.
/// </summary>
internal static class DebugSubscription
{
    /// <summary>The subscription for <paramref name="work"/>.</summary>
    public static ISub Create(SqlSession session, DebugWork work, int runId, RunHandle handle, QueryRunOptions options) =>
        ct => Stream(session, work, runId, handle, options, ct);

    private static async IAsyncEnumerable<IMsg> Stream(
        SqlSession session, DebugWork work, int runId, RunHandle handle, QueryRunOptions options, [EnumeratorCancellation] CancellationToken ct)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, handle.Token);
        yield return new RunStartedMsg(runId, DateTimeOffset.UtcNow);
        var executor = new DebugExecutor(session, options);
        try
        {
            if (work is DebugWatchWork watches)
            {
                var values = new List<WatchValue>();
                foreach (var (expression, request, error) in watches.Watches)
                {
                    if (request is null) { values.Add(new WatchValue(expression, null, "", error)); continue; }
                    values.Add(await Watch(executor, expression, request, linked.Token).ConfigureAwait(false));
                }
                yield return new WatchesEvaluatedMsg(runId, values);
                yield break;
            }

            var step = (DebugStepWork)work;
            var events = executor.RunAsync(step.Request, step.ResultSetBase, linked.Token).GetAsyncEnumerator(CancellationToken.None);
            DebugOutcome? outcome = null;
            try
            {
                while (true)
                {
                    DebugEvent next;
                    try
                    {
                        if (!await events.MoveNextAsync().ConfigureAwait(false)) break;
                        next = events.Current;
                    }
                    catch (InvalidOperationException e)
                    {
                        // "A query is already running on this session": nothing ran.
                        outcome = new DebugOutcome(false, ImmutableDictionary<string, object?>.Empty, Error: new CaughtError(0, e.Message));
                        break;
                    }
                    if (next is DebugQueryEvent q) yield return new QueryEventMsg(runId, q.Event);
                    else if (next is DebugCompleted done) outcome = done.Outcome;
                }
            }
            finally
            {
                await events.DisposeAsync().ConfigureAwait(false);
            }
            yield return new DebugStepDoneMsg(runId, outcome ?? new DebugOutcome(false, ImmutableDictionary<string, object?>.Empty, Cancelled: true));
        }
        finally
        {
            handle.Dispose();
        }
    }

    private static async Task<WatchValue> Watch(DebugExecutor executor, string expression, DebugRequest request, CancellationToken ct)
    {
        try
        {
            return await executor.WatchAsync(expression, request, ct).ConfigureAwait(false);
        }
        catch (InvalidOperationException e)
        {
            return new WatchValue(expression, null, "", e.Message);
        }
    }
}

/// <summary>The debugger's one-shot commands.</summary>
internal static class DebugCommands
{
    /// <summary>Commits or rolls back the debug session's transaction, then removes what it left (cursors, table-variable stand-ins).</summary>
    public static ICmd End(SqlSession? session, bool commit, string? cleanupSql, int bufferId) => Cmd.Run(async ct =>
    {
        if (session is null) return (IMsg)new DebugEndedMsg(bufferId, commit, 0, null);
        try
        {
            var left = await new DebugExecutor(session).EndAsync(commit, cleanupSql, ct).ConfigureAwait(false);
            return new DebugEndedMsg(bufferId, commit, left, null);
        }
        catch (Exception e) when (e is InvalidOperationException or Microsoft.Data.SqlClient.SqlException or IOException)
        {
            return new DebugEndedMsg(bufferId, commit, null, e.Message);
        }
    });
}
