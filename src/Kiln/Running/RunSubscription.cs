using System.Runtime.CompilerServices;

using ConsoleForge.Core;

using Kiln.Data.Execution;

namespace Kiln.Running;

/// <summary>
/// Turns one run of <see cref="QueryRunner"/> into messages. A subscription, not a command: a
/// command yields one message, and a run is hundreds (row batches, server messages) that must
/// reach <c>Update</c> as they arrive so the UI keeps moving while a large result streams in.
/// The model keeps the subscription alive for as long as it holds a run, so removing the run
/// from the model stops it.
/// </summary>
internal static class RunSubscription
{
    /// <summary>The subscription key for a run.</summary>
    public static string Key(int runId) => $"kiln/run/{runId}";

    /// <summary>The subscription for one run of <paramref name="script"/> on <paramref name="session"/>.</summary>
    /// <param name="session">Open session; runs on one session do not overlap.</param>
    /// <param name="script">Text to run (may contain GO).</param>
    /// <param name="startLine">Script line of its first line, so messages point into the editor.</param>
    /// <param name="runId">Identifies this run in every message.</param>
    /// <param name="handle">Cancels it.</param>
    /// <param name="options">Batching of rows; the runner's default when null.</param>
    public static ISub Create(SqlSession session, string script, int startLine, int runId, RunHandle handle, QueryRunOptions? options = null) =>
        ct => Stream(session, script, startLine, runId, handle, options, ct);

    private static async IAsyncEnumerable<IMsg> Stream(
        SqlSession session, string script, int startLine, int runId, RunHandle handle, QueryRunOptions? options,
        [EnumeratorCancellation] CancellationToken ct)
    {
        // The framework's token (the model dropped the run, or the app is quitting) and the user's
        // cancel both stop the query.
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, handle.Token);
        yield return new RunStartedMsg(runId, DateTimeOffset.UtcNow);

        var events = new QueryRunner(session, options).RunAsync(script, startLine, linked.Token).GetAsyncEnumerator(CancellationToken.None);
        string? failure = null;
        try
        {
            while (true)
            {
                QueryEvent next;
                try
                {
                    if (!await events.MoveNextAsync().ConfigureAwait(false)) break;
                    next = events.Current;
                }
                catch (InvalidOperationException e)
                {
                    // "A query is already running on this session": nothing ran.
                    failure = e.Message;
                    break;
                }
                yield return new QueryEventMsg(runId, next);
            }
        }
        finally
        {
            await events.DisposeAsync().ConfigureAwait(false);
            handle.Dispose();
        }
        if (failure is not null) yield return new RunFailedMsg(runId, failure);
        yield return new RunFinishedMsg(runId, session.Database, await TranCountAsync(session, ct).ConfigureAwait(false));
    }

    // Asked on the session itself, after its last event: outside the run's results and messages, and also after a cancel.
    // Not when the app is quitting, and never for long: a server that does not answer must not hold the run open.
    private static async Task<int?> TranCountAsync(SqlSession session, CancellationToken ct)
    {
        if (ct.IsCancellationRequested) return null;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(5));
        return await session.ReadTranCountAsync(limit.Token).ConfigureAwait(false);
    }
}
