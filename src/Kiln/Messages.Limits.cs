using ConsoleForge.Core;

namespace Kiln;

// Messages of the run-limit feature (query timeout, row cap); the model handles them in KilnModel.Limits.cs.

/// <summary>Ask for the query timeout of the active buffer.</summary>
internal sealed record PromptTimeoutMsg : IMsg;

/// <summary>Ask for the most rows kept per result set in the active buffer.</summary>
internal sealed record PromptMaxRowsMsg : IMsg;
