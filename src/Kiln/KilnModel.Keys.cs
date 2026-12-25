using ConsoleForge.Core;

using Kiln.Keys;

namespace Kiln;

// The keys in use: the defaults with the settings' in their place. They are part of the stored settings, so a change to
// those is a change of keys with nothing else to do.
internal sealed partial record KilnModel
{
    /// <summary>The keys in use.</summary>
    internal KeyTable KeysInUse => StoredSettings.Keys.Table;

    // What a key does in the window as it is now, or null when it is the focused pane's own.
    private IMsg? CommandFor(KeyMsg key) => KilnKeys.For(KeyContext, KeysInUse).Handle(key);

    // Which command a key is in a dialog that does its own.
    private KeyCommand? On(KeySurface surface, KeyMsg key) => KeysInUse.Find(key, KeyContext with { Surface = surface });

    // Whether the settings gave this key to a command that can be done now, which then comes before what a line of text or a
    // dialog does with it: they take Enter and Esc with any modifier.
    private bool IsGiven(KeyMsg key, KeySurface surface = KeySurface.Window, bool typing = true) => KeysInUse.FindGiven(key, KeyContext with { Surface = surface }, typing) is not null;

    // Whether the settings took this key from its command and gave it to no other. It then does nothing: the plain editor has
    // uses of its own for some of them (Ctrl+W deletes a word), which nobody asked for by moving "close buffer". Vim does
    // read such keys: they are the ones its users expect.
    private bool IsTakenAway(KeyMsg key, KeySurface surface = KeySurface.Window)
    {
        var c = KeyContext with { Surface = surface };
        return KeysInUse.IsCustom && !c.VimEditing && KeyTable.Default.Find(key, c) is not null && KeysInUse.Find(key, c) is null;
    }

    /// <summary>What to press for <paramref name="command"/>, for a sentence: <c>Shift+F5</c>, or where to find it when it has no key.</summary>
    internal string Press(KeyCommand command) =>
        // Esc is named also while Vim would take it first: the sentence is about what comes after.
        KeysInUse.Best(command, KeyContext with { VimBusy = false }) is { } key ? KeyText.Title(key) : $"\"{command.Words?.Invoke(KeyContext) ?? command.Binding.HelpDescription}\" in the palette";

    /// <summary>How to get the plan's missing index as a script, for its details.</summary>
    internal string MissingIndexHint =>
        KeysInUse.Best(KeyCommands.MissingIndex, KeyContext) is { } key ? $"Press {KeyText.Title(key)} to put it in a new buffer." : Press(KeyCommands.MissingIndex) + " puts it there.";

    /// <summary>
    /// A line of keys and what they do: <c>s sort · / filter</c>. A command without a key is left out, and one with the key null
    /// is a key of the place itself, written as it is.
    /// </summary>
    internal string KeyLine(KeySurface surface, params (KeyCommand? Command, string Does)[] entries)
    {
        var c = KeyContext with { Surface = surface };
        return string.Join(" · ", entries
            .Select(e => e.Command is null ? e.Does : KeysInUse.Best(e.Command, c) is { } key ? $"{KeyText.Label(key)} {e.Does}" : null)
            .Where(e => !string.IsNullOrEmpty(e)));
    }

    // In a comment, since a buffer is a script: it can be searched and copied from, and run by accident without harm.
    private Step ListKeys()
    {
        // The list repeats what is wrong in the settings as it was written, which must not end the comment or open another.
        var list = KeyList.Text(StoredSettings with { Vim = Editor.Vim is not null }, SettingsPath).Replace("*/", "* /", StringComparison.Ordinal).Replace("/*", "/ *", StringComparison.Ordinal);
        return NewBuffer(text: "/*\n" + list + "*/\n", notice: "Every command and its keys, in a new buffer");
    }
}
