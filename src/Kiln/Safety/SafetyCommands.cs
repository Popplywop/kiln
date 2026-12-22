using ConsoleForge.Core;

using Kiln.Data.Execution;

namespace Kiln;

/// <summary>The commands of the safety features that touch a session.</summary>
internal static class SafetyCommands
{
    /// <summary>
    /// Commits or rolls back the transactions of each session in turn; replies with one <see cref="TransactionsEndedMsg"/>
    /// saying how each went, and carrying <paramref name="then"/> to do when all went well.
    /// </summary>
    public static ICmd EndTransactions(IReadOnlyList<(int BufferId, SqlSession? Session)> targets, bool commit, PendingAction? then) => Cmd.Run(async ct =>
    {
        var ends = new List<TransactionEnd>();
        foreach (var (id, session) in targets)
        {
            if (session is null)
            {
                ends.Add(new TransactionEnd(id, 0, null));
                continue;
            }
            try
            {
                ends.Add(new TransactionEnd(id, await session.EndTransactionAsync(commit, ct).ConfigureAwait(false), null));
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                ends.Add(new TransactionEnd(id, null, e.Message));
            }
        }
        return new TransactionsEndedMsg(commit, ends, then);
    });
}
