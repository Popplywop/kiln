using ConsoleForge.Core;

namespace Kiln;

// Messages of the editor's highlights.

/// <summary>Tint the editor's cursor line, or stop doing so; remembered.</summary>
internal sealed record ToggleCursorLineMsg : IMsg;
