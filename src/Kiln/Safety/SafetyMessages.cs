using ConsoleForge.Core;

namespace Kiln;

/// <summary>Commit what is open on the active buffer's session.</summary>
internal sealed record CommitMsg : IMsg;

/// <summary>Roll back what is open on the active buffer's session.</summary>
internal sealed record RollbackMsg : IMsg;

/// <summary>Choose the active buffer's environment tag.</summary>
internal sealed record EnvironmentMsg : IMsg;

/// <summary>Tag the active buffer's connection for this session (it is saved only with the connection).</summary>
internal sealed record SetEnvironmentMsg(Data.Connections.ConnectionEnvironment Environment) : IMsg;

/// <summary>Go round the dangerous-statement guard's settings: prod, always, never.</summary>
internal sealed record CycleDangerGuardMsg : IMsg;

/// <summary>How ending the transactions of one buffer went.</summary>
/// <param name="BufferId">The buffer.</param>
/// <param name="Remaining">Transactions still open (normally 0), or null when it could not be done.</param>
/// <param name="Error">Why not.</param>
internal sealed record TransactionEnd(int BufferId, int? Remaining, string? Error);

/// <summary>Every buffer asked has been committed or rolled back, or has said why not; then <paramref name="Then"/> goes on if all did.</summary>
internal sealed record TransactionsEndedMsg(bool Commit, IReadOnlyList<TransactionEnd> Ends, PendingAction? Then) : IMsg;
