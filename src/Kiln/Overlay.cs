using ConsoleForge.Core;

namespace Kiln;

/// <summary>A dialog drawn over the main screen that takes the keyboard while it is open.</summary>
internal abstract record Overlay;

/// <summary>The command palette, built from the keymap when it was opened.</summary>
internal sealed record PaletteOverlay(CommandPaletteState State) : Overlay;

/// <summary>"Save changes?" before quitting with an unsaved buffer.</summary>
internal sealed record ConfirmQuitOverlay : Overlay;

/// <summary>A prompt for the path of a buffer that has none.</summary>
/// <param name="Path">The path typed so far.</param>
/// <param name="ThenQuit">Quit once it is written.</param>
internal sealed record SaveAsOverlay(TextInputState Path, bool ThenQuit) : Overlay;
