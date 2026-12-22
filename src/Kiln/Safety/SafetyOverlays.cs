using Kiln.Data.Scripting;

namespace Kiln;

/// <summary>Change the active buffer's connection to <paramref name="Target"/>, once its open transaction is dealt with.</summary>
internal sealed record SwitchConnectionAction(Connection.ConnectionTarget Target) : PendingAction;

/// <summary>
/// "A transaction is open" before an action that would leave it behind (quitting, closing the buffer, changing its
/// connection): commit, roll back, go on anyway (the session is closed, which rolls it back), or cancel.
/// </summary>
/// <param name="Then">What was asked for.</param>
/// <param name="BufferIds">The buffers with a transaction open that it concerns.</param>
internal sealed record ConfirmTransactionOverlay(PendingAction Then, IReadOnlyList<int> BufferIds) : Overlay;

/// <summary>"These statements can destroy data" before a run; run anyway or cancel.</summary>
/// <param name="Request">The run that was asked for.</param>
/// <param name="Statements">What was found, with lines in the buffer's script.</param>
internal sealed record ConfirmDangerousOverlay(KilnModel.RunRequest Request, IReadOnlyList<DangerousStatement> Statements) : Overlay;
