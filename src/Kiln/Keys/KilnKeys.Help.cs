using ConsoleForge.Core;

namespace Kiln.Keys;

// The key map and the help bar of a state of the window.
internal static partial class KilnKeys
{
    /// <summary>The keymap for <paramref name="c"/>, listing everything the palette offers, with the keys of <paramref name="keys"/> or Kiln's own.</summary>
    public static KeyMap For(KeyContext c, KeyTable? keys = null) => (keys ?? KeyTable.Default).Map(c);

    /// <summary>The short list the help bar shows: what is useful right now, most important first, in few words. A command left without a key is not in it.</summary>
    public static IReadOnlyList<KeyBinding> Help(KeyContext c, KeyTable? keys = null) => KeyHints.For(c, keys ?? KeyTable.Default);
}

/// <summary>The help bar's choice of commands. Which of them work when is in <see cref="KeyCommands"/>, and which key each has in <see cref="KeyTable"/>.</summary>
internal static class KeyHints
{
    /// <summary>What to show in <paramref name="c"/>.</summary>
    public static IReadOnlyList<KeyBinding> For(KeyContext c, KeyTable keys) => [.. Hints(c, keys).OfType<KeyBinding>()];

    // A command with the key to show for it, or null when it has none to show.
    private static KeyBinding? Hint(KeyTable keys, KeyContext c, KeyCommand command, string does) =>
        keys.Best(command, c) is { } key ? new KeyBinding(KeyText.Label(key), does) : null;

    private static IEnumerable<KeyBinding?> Hints(KeyContext c, KeyTable keys)
    {
        KeyBinding? Key(KeyCommand command, string does) => Hint(keys, c, command, does);
        // Only while it could be done.
        KeyBinding? KeyIf(bool can, KeyCommand command, string does) => can ? Key(command, does) : null;
        // A pane's own commands are named without a key while another tab or its filter line has the keys.
        KeyBinding? PaneKey(KeyCommand command, string does) => !command.Offered(c) ? null : command.HasKeysIn(c) ? Key(command, does) : new KeyBinding("", does);

        var results = c.Focus == Pane.Results;
        // The bar reads its own keys, so while it is open the help bar lists those.
        if (c.Finding && !results)
        {
            return
            [
                new("enter", "next"), new("shift+enter", "previous"),
                Key(KeyCommands.MatchCase, "case"), Key(KeyCommands.WholeWord, "word"), KeyIf(c.Replacing, KeyCommands.ReplaceAll, "all"), Key(KeyCommands.CloseFind, "close"),
            ];
        }
        // The list reads these itself.
        if (c.Completing && !results) return [new("↑/↓", "choose"), new("enter/tab", "accept"), new("esc", "close list")];
        // While debugging the help bar is the debugger's: these are the keys that matter, and the editor is read-only.
        if (c.Debugging)
        {
            return
            [
                Key(KeyCommands.Continue, "continue"), Key(KeyCommands.StepOver, "step"), Key(KeyCommands.StepInto, "into"), Key(KeyCommands.StepOut, "out"), Key(KeyCommands.StopDebugging, "stop"),
                KeyIf(c.Focus == Pane.Editor, KeyCommands.ToggleBreakpoint, "breakpoint"), Key(KeyCommands.AddWatch, "watch"),
                c.Running ? Hint(keys, c with { VimBusy = false }, KeyCommands.Cancel, "cancel step") : null, Key(KeyCommands.NextPane, "pane"), Key(KeyCommands.NextTab, "tab"),
            ];
        }

        var cancel = KeyIf(c.Running || (results && c is { OnReferences: true, Searching: true }), KeyCommands.Cancel, "cancel");
        var explorer = KeyIf(c.ExplorerAvailable, KeyCommands.ToggleExplorer, c.ExplorerShown ? "hide explorer" : "explorer");
        var (palette, quit) = (Key(KeyCommands.Commands, "commands"), Key(KeyCommands.Quit, "quit"));
        if (c.VimEditing)
        {
            // What a Vim mode reads, in few words. The Vim keys are not Kiln's (VimState reads them), so these are text only.
            KeyBinding[] mode = c.Vim switch
            {
                VimMode.Insert => [new("esc", "normal")],
                VimMode.Visual or VimMode.VisualLine => [new("esc", "normal"), new("d", "delete"), new("y", "yank")],
                // The `:` line itself is drawn in place of the help bar, so this is not shown for it.
                VimMode.CommandLine or VimMode.Search => [new("esc", "normal")],
                _ => [new("i", "insert"), new(":", "command"), new("/", "search"), new("u", "undo")],
            };
            return [cancel, .. mode, KeyIf(!c.Json, KeyCommands.Run, "run"), Key(KeyCommands.Save, "save"), Key(KeyCommands.NextPane, "pane"), explorer, palette, quit];
        }
        if (c.Focus == Pane.Explorer)
        {
            return
            [
                cancel,
                .. ExplorerHints.Select(h => PaneKey(h.Command, h.Does)),
                Key(KeyCommands.NextPane, "pane"), quit,
            ];
        }

        // What the grid's own keys are called in the help bar: only while the grid has the keys, where they are the useful ones.
        return
        [
            cancel,
            .. results ? new[] { PaneKey(KeyCommands.ViewCell, "view cell"), PaneKey(KeyCommands.Sort, "sort"), PaneKey(KeyCommands.FilterRows, "filter") } : [],
            KeyIf(!c.Json, KeyCommands.Run, "run"),
            KeyIf(!c.Json, KeyCommands.RunStatement, "run statement"),
            Key(KeyCommands.Save, "save"),
            KeyIf(c.Focus == Pane.Editor && c.CanUndo, KeyCommands.Undo, "undo"),
            Key(KeyCommands.NextPane, "pane"),
            // The explorer's key is in the palette, but a user who never opened the palette would not know the pane is there to be
            // shown: so the help bar says it wherever the window has room for the pane.
            explorer,
            KeyIf(results && c.ReferenceSelected, KeyCommands.OpenReference, "open"),
            KeyIf(results && c.OnPlan && c.MissingIndex, KeyCommands.MissingIndex, "index script"),
            KeyIf(results && c.ErrorSelected, KeyCommands.GoToError, "go to line"),
            KeyIf(c.Errors && !results, KeyCommands.NextError, "next error"),
            .. results ? [Key(KeyCommands.NextTab, c.OnPlan || c.OnReferences ? "tab" : "messages"), Sets(c, keys)] : new[] { Key(KeyCommands.Maximize, "maximize") },
            palette, quit,
        ];
    }

    // Both ways in one entry: "[ ]".
    private static KeyBinding? Sets(KeyContext c, KeyTable keys)
    {
        var both = new[] { keys.Best(KeyCommands.PreviousSet, c), keys.Best(KeyCommands.NextSet, c) }.Where(k => k is not null).Select(k => KeyText.Label(k!.Value)).ToList(); // Filtered to those that are not null.
        return both.Count == 0 ? null : new KeyBinding(string.Join(' ', both), "set");
    }

    private static readonly (KeyCommand Command, string Does)[] ExplorerHints =
    [
        .. new[]
        {
            ("explorer.selectTop", "select"), ("explorer.selectTopAndRun", "select + run"), ("explorer.scriptCreate", "script"), ("explorer.modify", "modify"), ("explorer.findReferences", "references"),
            ("explorer.newQuery", "new query"), ("explorer.insertName", "insert name"), ("explorer.useDatabase", "use"), ("explorer.refresh", "refresh"), ("explorer.filter", "filter"),
        }.Select(h => (KeyCommands.Find(h.Item1)!, h.Item2)), // Each is in the list; the tests go through them.
    ];
}
