using ConsoleForge.Core;

using Kiln.Data.Debugging;

namespace Kiln.Debugging;

/// <summary>Start debugging the selection, or the whole buffer (Alt+F5).</summary>
/// <param name="Rollback">In a transaction that can be rolled back at the end; null asks on a prod connection and is no elsewhere.</param>
internal sealed record StartDebugMsg(bool? Rollback = null) : IMsg;

/// <summary>Move a paused debug session on: step over, into, out, or continue. With no session, the steps start one.</summary>
internal sealed record DebugGoMsg(DebugMode Mode) : IMsg;

/// <summary>Stop debugging; asks whether to commit or roll back when there is a transaction to answer for (Shift+F5).</summary>
internal sealed record StopDebugMsg : IMsg;

/// <summary>Set or clear the breakpoint on a line; the cursor's when <paramref name="Line"/> is null (F9).</summary>
internal sealed record ToggleBreakpointMsg(int? Line = null) : IMsg;

/// <summary>Clear every breakpoint of the buffer, and those in procedures and functions.</summary>
internal sealed record ClearBreakpointsMsg : IMsg;

/// <summary>Bring up the debugger's Call stack tab.</summary>
internal sealed record ShowCallStackMsg : IMsg;

/// <summary>Add a watch expression; the prompt opens when <paramref name="Expression"/> is null.</summary>
internal sealed record AddWatchMsg(string? Expression = null) : IMsg;

/// <summary>Remove the watch at <paramref name="Index"/> (0-based), or all of them when null.</summary>
internal sealed record RemoveWatchMsg(int? Index) : IMsg;

/// <summary>Remove the watch the Watch tab's cursor is on.</summary>
internal sealed record RemoveSelectedWatchMsg : IMsg;

/// <summary>Open the rows of the watch the Watch tab's cursor is on.</summary>
internal sealed record ShowWatchRowsMsg : IMsg;

/// <summary>Show the frame the Call stack tab's cursor is on.</summary>
internal sealed record ShowSelectedFrameMsg : IMsg;

/// <summary>A debug step's request has been answered. Found by its run id, like a run's other messages.</summary>
internal sealed record DebugStepDoneMsg(int RunId, DebugOutcome Outcome) : IMsg;

/// <summary>The watch expressions have been evaluated.</summary>
internal sealed record WatchesEvaluatedMsg(int RunId, IReadOnlyList<WatchValue> Values) : IMsg;

/// <summary>The debug session's transaction was committed or rolled back (or could not be: <paramref name="Error"/>); <paramref name="Commit"/> is null when there was none to end.</summary>
internal sealed record DebugEndedMsg(int BufferId, bool? Commit, int? Remaining, string? Error) : IMsg;

/// <summary>What a debug run sends to the server: a statement of the script, or the watches.</summary>
internal abstract record DebugWork;

/// <summary>One request of the interpreter.</summary>
/// <param name="Request">The request.</param>
/// <param name="ResultSetBase">Result sets already in the pane, so this step's are numbered after them.</param>
internal sealed record DebugStepWork(DebugRequest Request, int ResultSetBase) : DebugWork;

/// <summary>The watch expressions, each with its request or the reason it has none.</summary>
internal sealed record DebugWatchWork(IReadOnlyList<(string Expression, DebugRequest? Request, string? Error)> Watches) : DebugWork;

/// <summary>"Commit or roll back?" when a debug session ends.</summary>
/// <param name="Finished">The script ran to its end (otherwise the user stopped it).</param>
/// <param name="RollbackByDefault">Enter rolls back: the connection is tagged prod.</param>
internal sealed record DebugEndOverlay(bool Finished, bool RollbackByDefault) : Overlay;

/// <summary>"Debug on prod?": as it is, or in a transaction that can be rolled back.</summary>
/// <param name="Request">What was asked to be debugged.</param>
internal sealed record DebugProdOverlay(KilnModel.RunRequest Request) : Overlay;

/// <summary>The prompt for a watch expression.</summary>
internal sealed record WatchPromptOverlay(TextInputState Input) : Overlay;
