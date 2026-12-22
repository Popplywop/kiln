using ConsoleForge.Core;

using Kiln.Files;

namespace Kiln;

/// <summary>A dialog drawn over the main screen that takes the keyboard while it is open.</summary>
internal abstract record Overlay;

/// <summary>What to do once the unsaved buffer is dealt with: saved, or given up.</summary>
internal abstract record PendingAction;

/// <summary>Quit Kiln.</summary>
internal sealed record QuitAction : PendingAction;

/// <summary>Replace the buffer with an empty one.</summary>
internal sealed record NewFileAction : PendingAction;

/// <summary>Replace the buffer with a file that has already been read.</summary>
/// <param name="Path">Absolute path of the file.</param>
/// <param name="Text">What the file holds.</param>
internal sealed record OpenFileAction(string Path, string Text) : PendingAction;

/// <summary>The command palette, built from the keymap when it was opened.</summary>
internal sealed record PaletteOverlay(CommandPaletteState State) : Overlay;

/// <summary>"Save changes?" before an action that would drop an unsaved buffer: quitting, a new file, opening another.</summary>
/// <param name="Then">What happens after the buffer is saved or discarded.</param>
internal sealed record ConfirmUnsavedOverlay(PendingAction Then) : Overlay;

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
/// <param name="Selection">The highlighted match.</param>
/// <param name="Picked">Whether the user moved the highlight, so Enter takes it rather than the typed text.</param>
/// <param name="Error">Why the last attempt to open failed, shown in the prompt.</param>
/// <param name="ListError">Why the directory could not be listed (it may just not exist yet while a path is half typed).</param>
/// <param name="Reading">The path being read once Enter was pressed, or null.</param>
/// <param name="Discard">Replace the buffer without asking even if it has unsaved changes (<c>:e!</c>).</param>
internal sealed record OpenFileOverlay(
    TextInputState Path,
    string BaseDirectory,
    string? ListedDirectory = null,
    string? Requested = null,
    IReadOnlyList<DirEntry>? Entries = null,
    ListState? Selection = null,
    bool Picked = false,
    string? Error = null,
    string? ListError = null,
    string? Reading = null,
    bool Discard = false) : Overlay
{
    /// <summary>Rows of matches shown.</summary>
    public const int Rows = 8;

    /// <summary>The entries that start with the typed name.</summary>
    public IReadOnlyList<DirEntry> Matches => Entries is null ? [] : PathPrompt.Matches(Entries, Path.Value);

    /// <summary>The highlighted match, if any.</summary>
    public DirEntry? Highlighted => Matches is { Count: > 0 } m ? m[Math.Clamp((Selection ?? new ListState()).SelectedIndex, 0, m.Count - 1)] : null;

    /// <summary>The selection fitted to the current matches.</summary>
    public OpenFileOverlay Refitted(bool resetPick) => this with
    {
        Selection = new ListState(Matches.Count, 0, 0, Rows),
        Picked = !resetPick && Picked,
    };
}
