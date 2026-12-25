using ConsoleForge.Core;

namespace Kiln.Keys;

/// <summary>What reads the keys: the window's panes, or one of the dialogs and screens that have commands of their own.</summary>
internal enum KeySurface
{
    /// <summary>The editor, the results and the explorer.</summary>
    Window,

    /// <summary>The popup with a watch's rows.</summary>
    WatchRows,

    /// <summary>The cell viewer.</summary>
    CellViewer,

    /// <summary>The activity monitor.</summary>
    Activity,

    /// <summary>The query history, whose filter line is typed in.</summary>
    History,

    /// <summary>The list of buffers.</summary>
    Buffers,

    /// <summary>The connect screen's list of saved connections.</summary>
    Connections,

    /// <summary>The rest of the connect screen: the form and the password, which are typed in, and what is said meanwhile.</summary>
    Connect,
}

/// <summary>A key a command has, with what matches it: a default matches more than its name says (F5 with any modifier), a key from the settings exactly itself.</summary>
/// <param name="Chord">What it is called.</param>
/// <param name="Patterns">The key presses it is.</param>
internal sealed record BoundKey(KeyChord Chord, KeyPattern[] Patterns)
{
    /// <summary>The key as the settings give it.</summary>
    public static BoundKey Exactly(KeyChord chord) => new(chord, chord.Patterns());

    /// <summary>Whether a key press is this key.</summary>
    public bool Matches(KeyMsg press)
    {
        foreach (var pattern in Patterns)
            if (pattern.Matches(press)) return true;
        return false;
    }
}

/// <summary>
/// Something a key can be given to, under the name <c>settings.json</c> uses. The name is a promise to everyone's settings files: it
/// is never changed once released. <see cref="KeyCommands.All"/> is the list of them.
/// </summary>
internal sealed record KeyCommand
{
    /// <summary>A command.</summary>
    /// <param name="name">Its name in the settings: <c>area.verb</c>, in camelCase.</param>
    /// <param name="binding">Its default keys, how the palette shows them and what it says.</param>
    /// <param name="message">What it sends.</param>
    public KeyCommand(string name, KeyBinding binding, IMsg message)
    {
        Name = name;
        Binding = binding;
        Message = _ => message;
        Defaults = [.. binding.Patterns.Select(p => new BoundKey(KeyChord.Of(p), [p]))];
        Shown = binding.HelpKey.Length == 0 ? [] : KeyText.ParseList(binding.HelpKey) ?? throw new ArgumentException($"{binding.HelpKey} names no keys.", nameof(binding));
    }

    /// <summary>The name in the settings.</summary>
    public string Name { get; }

    /// <summary>The default keys with their help text.</summary>
    public KeyBinding Binding { get; }

    /// <summary>What it sends, whatever the key.</summary>
    public Func<KeyMsg, IMsg> Message { get; }

    /// <summary>The keys it has when the settings say nothing.</summary>
    public IReadOnlyList<BoundKey> Defaults { get; init; }

    /// <summary>Those of <see cref="Defaults"/> the palette shows; the rest are for terminals that keep the first for themselves.</summary>
    public IReadOnlyList<KeyChord> Shown { get; }

    /// <summary>Keys that do it whatever the settings say, because a dialog reads them itself (Esc closes the find bar).</summary>
    public IReadOnlyList<KeyChord> Fixed
    {
        // What the palette shows and is no default: a key the binding names without a pattern, since its dialog has it.
        get => field ?? [.. Shown.Where(s => Defaults.All(d => d.Chord != s))];
        init;
    }

    /// <summary>The key the help bar shows when it is not the first (F2 for the explorer: Vim has Ctrl+B).</summary>
    public KeyChord? Hinted { get; init; }

    /// <summary>What it does, for the lists of keys; the palette's words when they say it already.</summary>
    public string About { get => field ?? Binding.HelpDescription; init; }

    /// <summary>Whether the window offers it now, in the palette and to its keys.</summary>
    public Func<KeyContext, bool> Offered { get; init; } = static _ => true;

    /// <summary>Whether its keys do it now, of the times it is offered; null for always. A command of a pane has keys only while the pane has the focus.</summary>
    public Func<KeyContext, bool>? KeysIn { get; init; }

    /// <summary>
    /// Where a bare key (a letter, Enter, Insert) does it, for a command whose other keys also work while text is typed; null
    /// for a command that has no such place.
    /// </summary>
    public Func<KeyContext, bool>? LettersIn { get; init; }

    /// <summary>Whether the default keys do it now, where another command has them in some states; null for always.</summary>
    public Func<KeyContext, bool>? DefaultsIn { get; init; }

    /// <summary>Whether its keys do it in a dialog or screen other than the window's panes; null for none.</summary>
    public Func<KeyContext, bool>? Elsewhere { get; init; }

    /// <summary>What the palette says now, for a command that says different things; null for the binding's words.</summary>
    public Func<KeyContext, string>? Words { get; init; }

    /// <summary>Whether the palette lists it. One that only makes sense as a key where it is read is left out.</summary>
    public bool InPalette { get; init; } = true;

    /// <summary>Whether the palette shows its keys also where they do not work, so that they can be learned there.</summary>
    public bool AlwaysLabelled { get; init; }

    /// <summary>The part of the name before the dot, which groups it.</summary>
    public string Area => Name[..Name.IndexOf('.', StringComparison.Ordinal)];

    /// <summary>Whether its keys (bare ones apart, see <see cref="LettersIn"/>) do it in <paramref name="c"/>.</summary>
    public bool HasKeysIn(KeyContext c) =>
        c.Surface == KeySurface.Window ? Offered(c) && (KeysIn is null || KeysIn(c)) : Elsewhere is not null && Elsewhere(c);

    /// <summary>Whether <paramref name="chord"/>, given to it, would do it in <paramref name="c"/>, if nothing else had the key.</summary>
    public bool Hears(KeyChord chord, KeyContext c) =>
        HasKeysIn(c) && (LettersIn is null || !chord.IsBare || LettersIn(c)) && !c.VimReads(chord);

    /// <inheritdoc/>
    public override string ToString() => Name;
}
