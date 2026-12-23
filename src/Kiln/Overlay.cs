using ConsoleForge.Core;

using Kiln.Files;

namespace Kiln;

/// <summary>A dialog drawn over the main screen that takes the keyboard while it is open.</summary>
internal abstract record Overlay;

/// <summary>What to do once the unsaved buffer is dealt with: saved, or given up.</summary>
internal abstract record PendingAction;

/// <summary>Quit Kiln.</summary>
internal sealed record QuitAction : PendingAction;

/// <summary>Close buffer <paramref name="BufferId"/>.</summary>
internal sealed record CloseBufferAction(int BufferId) : PendingAction;

/// <summary>
/// Save every buffer with unsaved changes, one at a time (each one is switched to, so a buffer with
/// no file can be asked for a path), then do <paramref name="Then"/> if there is something to do.
/// </summary>
internal sealed record SaveAllAction(PendingAction? Then) : PendingAction;

/// <summary>Replace the buffer with a file that has already been read.</summary>
/// <param name="Path">Absolute path of the file.</param>
/// <param name="Text">What the file holds.</param>
internal sealed record OpenFileAction(string Path, string Text) : PendingAction;

/// <summary>The command palette, built from the keymap when it was opened.</summary>
internal sealed record PaletteOverlay(CommandPaletteState State) : Overlay;

/// <summary>"Save changes?" before an action that would drop an unsaved buffer: quitting, closing it, opening another file in its place.</summary>
/// <param name="Then">What happens after the buffer is saved or discarded.</param>
/// <param name="Dirty">
/// Ids of the buffers with unsaved changes when more than the active one has any (quitting): the prompt
/// then lists them and offers to save or discard all of them. Null for the one active buffer.
/// </param>
internal sealed record ConfirmUnsavedOverlay(PendingAction Then, IReadOnlyList<int>? Dirty = null) : Overlay;

/// <summary>"A query is running" before closing its buffer; yes cancels it.</summary>
/// <param name="BufferId">The buffer being closed.</param>
internal sealed record ConfirmRunningOverlay(int BufferId) : Overlay;

/// <summary>The list of open buffers, to switch to one.</summary>
/// <param name="Selection">The highlighted buffer.</param>
internal sealed record BuffersOverlay(ListState Selection) : Overlay
{
    /// <summary>Most buffers listed at once; more scroll.</summary>
    public const int Rows = 12;
}

/// <summary>A prompt for the path of a buffer that has none.</summary>
/// <param name="Path">The path typed so far.</param>
/// <param name="Then">What to do once it is written, if the save was asked for by one.</param>
internal sealed record SaveAsOverlay(TextInputState Path, PendingAction? Then = null) : Overlay;

/// <summary>A prompt for the name to save the current connection under.</summary>
/// <param name="Name">The name typed so far.</param>
/// <param name="Error">Why it cannot be used.</param>
internal sealed record SaveProfileOverlay(TextInputState Name, string? Error = null) : Overlay;

/// <summary>
/// The open-file prompt: a path being typed and the entries of the directory it points into.
/// The listing is read by a command and arrives as a message; what matches the typed name is
/// worked out from it when drawn.
/// </summary>
/// <param name="Path">The path typed so far.</param>
/// <param name="BaseDirectory">Where a relative path starts.</param>
/// <param name="ListedDirectory">The directory <paramref name="Entries"/> belong to, or null before the first listing arrives.</param>
/// <param name="Requested">The directory a listing is being read for, or null when none is in flight.</param>
/// <param name="Entries">Everything in <paramref name="ListedDirectory"/>.</param>
/// <param name="Selection">
/// The highlighted match. No row (-1) until the user moves the highlight: until then Enter opens the typed text, so no row
/// looks chosen.
/// </param>
/// <param name="Error">Why the last attempt to open failed, shown in the prompt.</param>
/// <param name="ListError">Why the directory could not be listed (it may just not exist yet while a path is half typed).</param>
/// <param name="Reading">The path being read once Enter was pressed, or null.</param>
/// <param name="Discard">Replace the buffer without asking even if it has unsaved changes (<c>:e!</c>).</param>
/// <param name="InPlace">Put the file in the current buffer instead of a new one (<c>:e</c>, as in Vim).</param>
internal sealed record OpenFileOverlay(
    TextInputState Path,
    string BaseDirectory,
    string? ListedDirectory = null,
    string? Requested = null,
    IReadOnlyList<DirEntry>? Entries = null,
    ListState? Selection = null,
    string? Error = null,
    string? ListError = null,
    string? Reading = null,
    bool Discard = false,
    bool InPlace = false) : Overlay
{
    /// <summary>Rows of matches shown.</summary>
    public const int Rows = 8;

    /// <summary>The entries that start with the typed name.</summary>
    public IReadOnlyList<DirEntry> Matches => Entries is null ? [] : PathPrompt.Matches(Entries, Path.Value);

    /// <summary>Whether the user moved the highlight, so Enter takes it rather than the typed text.</summary>
    public bool Picked => Selection is { HasSelection: true };

    /// <summary>The highlighted match, or the first while none is: what Tab completes to.</summary>
    public DirEntry? Highlighted => Matches is { Count: > 0 } m ? m[Math.Clamp(Selection?.SelectedIndex ?? 0, 0, m.Count - 1)] : null;

    /// <summary>The selection fitted to the current matches: on the first once picked, else on none.</summary>
    public OpenFileOverlay Refitted(bool resetPick) => this with
    {
        Selection = new ListState(Matches.Count, !resetPick && Picked ? 0 : -1, 0, Rows),
    };
}
