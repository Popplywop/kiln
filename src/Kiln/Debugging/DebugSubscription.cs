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
        ct => Stream(new DebugExecutor(session, options), work, runId, handle, ct);

    /// <summary>
    /// The messages of one step or watch evaluation on <paramref name="executor"/>. It always ends in a
    /// <see cref="DebugStepDoneMsg"/> or <see cref="WatchesEvaluatedMsg"/>: the model's session waits for one, so an
    /// exception escaping here (a dropped connection, a disposed session) would leave it running for ever. A failure
    /// becomes an error in the Messages and an outcome that pauses the session on the statement.
    /// </summary>
    internal static async IAsyncEnumerable<IMsg> Stream(
        IDebugExecutor executor, DebugWork work, int runId, RunHandle handle, [EnumeratorCancellation] CancellationToken ct)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, handle.Token);
        yield return new RunStartedMsg(runId, DateTimeOffset.UtcNow);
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
            Exception? failure = null;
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
                    catch (OperationCanceledException) when (linked.IsCancellationRequested)
                    {
                        outcome = Cancelled;
                        break;
                    }
                    catch (Exception e)
                    {
                        failure = e;
                        break;
                    }
                    if (next is DebugQueryEvent q) yield return new QueryEventMsg(runId, q.Event);
                    else if (next is DebugCompleted done) outcome = done.Outcome;
                }
            }
            finally
            {
                await DisposeQuietly(events).ConfigureAwait(false);
            }
            if (failure is not null)
            {
                // Nothing came from the server to say so, so the error goes to the Messages here.
                yield return new QueryEventMsg(runId, new QueryError { BatchIndex = 0, Message = Describe(failure), Severity = 16 });
                outcome = new DebugOutcome(false, ImmutableDictionary<string, object?>.Empty, Error: new CaughtError(0, Describe(failure)));
            }
            yield return new DebugStepDoneMsg(runId, outcome ?? Cancelled);
        }
        finally
        {
            handle.Dispose();
        }
    }

    private static readonly DebugOutcome Cancelled = new(false, ImmutableDictionary<string, object?>.Empty, Cancelled: true);

    private static string Describe(Exception e) => e is InvalidOperationException ? e.Message : $"The statement failed: {e.Message}";

    private static async ValueTask DisposeQuietly(IAsyncEnumerator<DebugEvent> events)
    {
        try
        {
            await events.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception)
        {
            // The step's outcome is already decided; a reader that cannot close on a dead connection must not hide it.
        }
    }

    private static async Task<WatchValue> Watch(IDebugExecutor executor, string expression, DebugRequest request, CancellationToken ct)
    {
        try
        {
            return await executor.WatchAsync(expression, request, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return new WatchValue(expression, null, "", "Cancelled.");
        }
        catch (Exception e)
        {
            return new WatchValue(expression, null, "", e.Message);
        }
    }
}

/// <summary>The debugger's one-shot commands.</summary>
internal static class DebugCommands
{
    /// <summary>Commits or rolls back the open transaction (null leaves it alone), then removes what the session left (cursors, table-variable stand-ins).</summary>
    public static ICmd End(SqlSession? session, bool? commit, string? cleanupSql, int bufferId) => Cmd.Run(async ct =>
    {
        if (session is null) return (IMsg)new DebugEndedMsg(bufferId, commit, 0, null);
        try
        {
            var left = await new DebugExecutor(session).EndAsync(commit, cleanupSql, ct).ConfigureAwait(false);
            return new DebugEndedMsg(bufferId, commit, left, null);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return new DebugEndedMsg(bufferId, commit, null, e.Message);
        }
    });
}
