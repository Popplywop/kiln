using ConsoleForge.Core;

using Kiln.Data.Completion;

namespace Kiln.Completion;

/// <summary>
/// The completion list that is open: what it offers, which row is picked, and the span of the line it
/// replaces. It records the buffer, text version and cursor it was made for, and the model treats it as
/// open only while all three still hold (<see cref="KilnModel.ActiveCompletion"/>), so a key that moves the
/// cursor, a switch of buffer, an undo or a format closes it without anyone having to remember to.
/// </summary>
/// <param name="BufferId">The buffer it belongs to.</param>
/// <param name="Version">The buffer's text version it was computed for.</param>
/// <param name="Row">The line (0-based) the word is on.</param>
/// <param name="StartCol">Column where the replaced text starts.</param>
/// <param name="EndCol">Column where it ends.</param>
/// <param name="CursorCol">Where the cursor was.</param>
/// <param name="Prefix">What had been typed of the word.</param>
/// <param name="Items">The candidates, best first.</param>
/// <param name="Pick">The highlighted row and scroll.</param>
internal sealed record CompletionState(
    int BufferId, int Version, int Row, int StartCol, int EndCol, int CursorCol, string Prefix,
    IReadOnlyList<CompletionItem> Items, ListState Pick)
{
    /// <summary>Rows the list shows at once.</summary>
    public const int Rows = 10;

    /// <summary>Columns the list is at most wide, border included.</summary>
    public const int MaxWidth = 50;

    /// <summary>The highlighted candidate.</summary>
    public CompletionItem Picked => Items[Math.Clamp(Pick.SelectedIndex, 0, Items.Count - 1)];
}

/// <summary>What is known of one database's schema: what was read, whether it is being read again, and why a reading failed.</summary>
/// <param name="Snapshot">The last schema read, or null before the first arrives.</param>
/// <param name="Loading">A read is in flight.</param>
/// <param name="Error">Why the last read failed; the schema is not asked for again until the user refreshes.</param>
/// <param name="Stale">A script run since may have changed it (DDL), so it is read again when next wanted.</param>
/// <param name="Announce">Say so when the read arrives (the user asked for it).</param>
internal sealed record SchemaEntry(SchemaSnapshot? Snapshot, bool Loading = false, string? Error = null, bool Stale = false, bool Announce = false);
