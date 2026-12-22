using ConsoleForge.Core;

using Kiln.History;

namespace Kiln;

/// <summary>
/// The query history picker: a filter line, the matching runs newest first, and the full text of the one
/// highlighted. The file is read by a command, so <paramref name="Entries"/> is null until it arrives.
/// </summary>
/// <param name="Query">The filter typed so far.</param>
/// <param name="Entries">Every run in the file, newest first; null while it is being read.</param>
/// <param name="Selection">The highlighted match.</param>
/// <param name="Error">Why the file could not be read.</param>
/// <param name="Skipped">Damaged lines left out.</param>
internal sealed record HistoryOverlay(
    TextInputState Query, IReadOnlyList<HistoryEntry>? Entries = null, ListState? Selection = null, string? Error = null, int Skipped = 0) : Overlay
{
    /// <summary>Runs listed at once; more scroll.</summary>
    public const int Rows = 8;

    /// <summary>The entries that match the filter.</summary>
    public IReadOnlyList<HistoryEntry> Matches => Entries is null ? [] : HistoryFilter.Apply(Entries, Query.Value);

    /// <summary>The highlighted run, if any.</summary>
    public HistoryEntry? Highlighted => Matches is { Count: > 0 } m ? m[Math.Clamp((Selection ?? new ListState()).SelectedIndex, 0, m.Count - 1)] : null;

    /// <summary>The overlay with its highlight put back on the first match of the current filter.</summary>
    public HistoryOverlay Refitted() => this with { Selection = new ListState(Matches.Count, 0, 0, Rows) };
}
