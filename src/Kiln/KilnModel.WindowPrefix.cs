using ConsoleForge.Core;

using Kiln.Keys;

namespace Kiln;

// Vim's window prefix: Ctrl+W and then a key, in the editor, the results and the explorer. Lines of text (the find bar, the
// filters, Vim's own : and / lines) take their keys before it is looked at, and there Ctrl+W deletes a word, as in Insert mode.
internal sealed partial record KilnModel
{
    /// <summary>Ctrl+W was pressed and the next key says what to do.</summary>
    internal bool WindowPrefix { get; init; }

    private bool IsWindowPrefix(KeyMsg key) =>
        key is { Ctrl: true, Alt: false, Key: ConsoleKey.W } && Editor.Vim is { } vim
        && (Focus != Pane.Editor || vim.Mode is VimMode.Normal or VimMode.Visual or VimMode.VisualLine);

    // What was half typed, such as the d of dw, is dropped.
    private KilnModel BeginWindowPrefix() => this with
    {
        WindowPrefix = true,
        PanePending = default,
        Editor = Editor.Vim is { PendingKeys.Length: > 0 } vim ? Editor with { Vim = vim with { PendingKeys = "" } } : Editor,
    };

    // Anything else than these is not a window command, and does nothing, as in Vim. Ctrl may still be held from the prefix.
    private Step WindowKey(KeyMsg key)
    {
        if (key.Alt) return this;
        var held = key is { Ctrl: true, Key: ConsoleKey.H or ConsoleKey.J or ConsoleKey.K or ConsoleKey.L or ConsoleKey.W };
        var letter = held ? (char)('a' + (key.Key - ConsoleKey.A)) : key.Ctrl ? null : key.Character;
        return (key.Key, letter) switch
        {
            (ConsoleKey.LeftArrow, _) or (_, 'h') => MoveFocus(Direction.Left),
            (ConsoleKey.DownArrow, _) or (_, 'j') => MoveFocus(Direction.Down),
            (ConsoleKey.UpArrow, _) or (_, 'k') => MoveFocus(Direction.Up),
            (ConsoleKey.RightArrow, _) or (_, 'l') => MoveFocus(Direction.Right),
            (_, 'w') => CycleFocus(),
            (_, 'o') => Focus == Pane.Explorer && Maximized is null ? Say("The explorer cannot be maximized.") : (this with { Maximized = Maximized is null ? Focus : null }).Relayout(),
            (_, '=') => (this with { Maximized = null, SplitEditorRows = null }).Relayout(),
            (_, 'q') => CloseRequested(),
            _ => this,
        };
    }

    // The prefix is for the next key only, in the place it was pressed: whatever comes between, a click or a dialog, ends it.
    private Step WithPrefixSettled(IMsg msg, Step step)
    {
        var (m, cmd) = step;
        var model = (KilnModel)m;
        if (!model.WindowPrefix) return step;
        var over = (WindowPrefix && msg is KeyMsg or PasteMsg or MouseMsg)
            || model.Overlay is not null || model.Screen != Screen.Main || model.Focus != Focus || model.ActiveId != ActiveId;
        return over ? (model with { WindowPrefix = false }, cmd) : step;
    }
}
