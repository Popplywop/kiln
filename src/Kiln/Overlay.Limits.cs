using ConsoleForge.Core;

namespace Kiln;

/// <summary>Which of the two run limits a <see cref="LimitOverlay"/> asks for.</summary>
internal enum RunLimit
{
    /// <summary>Seconds a batch may run.</summary>
    Timeout,

    /// <summary>Most rows kept per result set.</summary>
    MaxRows,
}

/// <summary>A prompt for a run limit of the active buffer (the same as <c>:set timeout=</c> and <c>:set maxrows=</c>).</summary>
/// <param name="Limit">Which one.</param>
/// <param name="Value">What is typed so far.</param>
/// <param name="Error">Why it cannot be used.</param>
internal sealed record LimitOverlay(RunLimit Limit, TextInputState Value, string? Error = null) : Overlay;
