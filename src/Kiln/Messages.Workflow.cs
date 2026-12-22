using ConsoleForge.Core;

namespace Kiln;

// Messages of the error-jumping and session features; the model handles them in KilnModel.Errors.cs and KilnModel.Session.cs.

/// <summary>Go to the line of the error under the Messages cursor, or of the next error when the cursor is not on one.</summary>
internal sealed record JumpToErrorMsg : IMsg;

/// <summary>Go to the next (<paramref name="Delta"/> 1) or previous (-1) error of the last run, wrapping.</summary>
internal sealed record StepErrorMsg(int Delta) : IMsg;

/// <summary>Go to the <paramref name="Number"/>th error of the last run (1-based), as <c>:cc N</c>.</summary>
internal sealed record GoToErrorMsg(int Number) : IMsg;

/// <summary>Turn the restoring of the last session (open buffers and unsaved text) on or off.</summary>
internal sealed record ToggleRestoreSessionMsg : IMsg;

/// <summary>The session's turn to be written has come: <paramref name="At"/> is when the delay since the first change ended.</summary>
internal sealed record SessionDueMsg(DateTimeOffset At) : IMsg;

/// <summary>The session was written.</summary>
internal sealed record SessionSavedMsg : IMsg;

/// <summary>The session could not be written.</summary>
internal sealed record SessionSaveFailedMsg(string Error) : IMsg;
