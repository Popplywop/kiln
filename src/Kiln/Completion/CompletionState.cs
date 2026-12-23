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
/// <param name="Needs">What the list is still waiting for, or shows an error for: answers about other databases and linked servers (see <see cref="CompletionResult.Needs"/>).</param>
internal sealed record CompletionState(
    int BufferId, int Version, int Row, int StartCol, int EndCol, int CursorCol, string Prefix,
    IReadOnlyList<CompletionItem> Items, ListState Pick, IReadOnlyList<RemoteKey>? Needs = null)
{
    /// <summary>
    /// How many of <see cref="Items"/> can be picked: the candidates come first and the status rows ("loading…") after
    /// them, and a status row is shown but never highlighted.
    /// </summary>
    public int Choices { get; } = CountChoices(Items);

    private static int CountChoices(IReadOnlyList<CompletionItem> items)
    {
        var n = 0;
        while (n < items.Count && items[n].Kind != CompletionKind.Status) n++;
        return n;
    }

    /// <summary>
    /// The pick a new list starts with: the first candidate, or no row at all when there are only status rows ("loading…"),
    /// which are shown but never highlighted.
    /// </summary>
    public static ListState PickFor(IReadOnlyList<CompletionItem> items) =>
        new(items.Count, CountChoices(items) == 0 ? -1 : 0, 0, Math.Min(items.Count, Rows));

    /// <summary>Rows the list shows at once.</summary>
    public const int Rows = 10;

    /// <summary>Columns the list is at most wide, border included.</summary>
    public const int MaxWidth = 50;

    /// <summary>The highlighted candidate.</summary>
    public CompletionItem Picked => Items[Math.Clamp(Pick.SelectedIndex, 0, Math.Max(0, Choices - 1))];
}

/// <summary>What is known of one database's schema: what was read, whether it is being read again, and why a reading failed.</summary>
/// <param name="Snapshot">The last schema read, or null before the first arrives.</param>
/// <param name="Loading">A read is in flight.</param>
/// <param name="Error">Why the last read failed; the schema is not asked for again until the user refreshes.</param>
/// <param name="Stale">A script run since may have changed it (DDL), so it is read again when next wanted.</param>
/// <param name="Announce">Say so when the read arrives (the user asked for it).</param>
internal sealed record SchemaEntry(SchemaSnapshot? Snapshot, bool Loading = false, string? Error = null, bool Stale = false, bool Announce = false);

/// <summary>
/// An answer about a linked server (databases, tables or columns), as read or as it failed. Kept in the window's
/// cache until "Refresh IntelliSense cache"; an entry that failed is not read again before that.
/// </summary>
/// <param name="Value">What was read: <c>IReadOnlyList&lt;string&gt;</c>, <c>IReadOnlyList&lt;RemoteTable&gt;</c> or <c>IReadOnlyList&lt;SchemaColumn&gt;</c>, by the kind of the key; null until it arrives.</param>
/// <param name="Loading">The read is in flight.</param>
/// <param name="Error">Why it failed.</param>
internal sealed record RemoteEntry(object? Value, bool Loading = false, string? Error = null);
