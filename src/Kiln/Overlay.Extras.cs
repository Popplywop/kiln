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

/// <summary>
/// A filterable list that picks one thing and then runs its command, built on the palette's state: the
/// export format, the database to switch to.
/// </summary>
/// <param name="Title">The dialog's title.</param>
/// <param name="State">What is listed and how it is filtered.</param>
internal sealed record PickerOverlay(string Title, CommandPaletteState State) : Overlay;

/// <summary>The prompt for where an export goes: a path, then (when it exists) the question whether to replace it.</summary>
/// <param name="Format">What is being written.</param>
/// <param name="Path">The path typed so far.</param>
/// <param name="ConfirmOverwrite">The file at <paramref name="Path"/> exists and the user is being asked.</param>
/// <param name="Writing">The write is in flight.</param>
/// <param name="Error">Why the last attempt failed.</param>
internal sealed record ExportPathOverlay(Data.Export.ExportFormat Format, TextInputState Path, bool ConfirmOverwrite = false, bool Writing = false, string? Error = null) : Overlay;

/// <summary>
/// The password of a SQL login the active buffer is about to connect with. Typed here, held for the one attempt,
/// never stored; <paramref name="Target"/> has none.
/// </summary>
/// <param name="Target">Where to connect, without a password.</param>
/// <param name="Password">The password typed so far.</param>
internal sealed record ConnectPasswordOverlay(Connection.ConnectionTarget Target, TextInputState Password) : Overlay;
