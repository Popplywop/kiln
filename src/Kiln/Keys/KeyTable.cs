using ConsoleForge.Core;

namespace Kiln.Keys;

/// <summary>
/// The keys in use: every command's defaults with those of the settings in their place. Immutable; made once for a
/// <c>keys</c> object (see <see cref="KeyOverrides"/>) and asked on every key and every frame.
/// </summary>
/// <remarks>
/// Who has a key where two commands work: one the user gave it to, before one that has it by default, and then the one that comes
/// first in <see cref="KeyCommands.All"/>. A default written out in the settings stays a default, so that adding a key to a
/// command (<c>["f5", "f13"]</c>) does not change what the first one does.
/// </remarks>
internal sealed class KeyTable
{
    /// <summary>Kiln's own keys, with nothing changed.</summary>
    public static KeyTable Default { get; } = new(new Dictionary<string, IReadOnlyList<KeyChord>>());

    private static readonly KeyChord F1 = new(ConsoleKey.F1);

    /// <summary>A command with its keys.</summary>
    private sealed class Entry(KeyCommand command, IReadOnlyList<BoundKey> keys, bool custom)
    {
        public readonly KeyCommand Command = command;
        public readonly BoundKey[] Keys = [.. keys];
        public readonly bool Custom = custom;

        // The binding for each set of keys that work, by a bit for each: made when first asked for, unless there are so many keys
        // that it is not worth keeping. The same value whoever makes it, so two threads doing so at once do no harm.
        private readonly KeyBinding?[] _bindings = new KeyBinding?[keys.Count <= 6 ? 1 << keys.Count : 0];
        private KeyBinding? _unkeyed;

        public bool IsDefault(int key) => Command.Defaults.Any(d => ReferenceEquals(d, Keys[key]));

        /// <summary>The binding with the keys that work in <paramref name="c"/>.</summary>
        public KeyBinding Binding(KeyTable table, KeyContext c)
        {
            if (_bindings.Length == 0) return Make([.. Keys.Where((_, i) => table.Works(this, i, c))]);
            var working = 0;
            for (var i = 0; i < Keys.Length; i++)
                if (table.Works(this, i, c)) working |= 1 << i;
            if (!Custom && working == _bindings.Length - 1) return Command.Binding;
            return _bindings[working] ??= Make([.. Keys.Where((_, i) => (working & (1 << i)) != 0)]);
        }

        /// <summary>The binding with no key and none shown.</summary>
        public KeyBinding Unkeyed => _unkeyed ??= Command.Binding with { Patterns = [], HelpKey = "" };

        private KeyBinding Make(IReadOnlyList<BoundKey> keys) =>
            Command.Binding with { Patterns = [.. keys.SelectMany(k => k.Patterns)], HelpKey = Label(keys.Select(k => k.Chord)) };

        // Of the defaults the palette shows some; of the user's own keys all.
        public string Label(IEnumerable<KeyChord> working)
        {
            var all = working.Concat(Command.Fixed).ToList();
            var chosen = all.Where(k => Command.Shown.Contains(k) || Command.Defaults.All(d => d.Chord != k)).ToList();
            return string.Join('/', (chosen.Count > 0 ? chosen : all).Select(KeyText.Label));
        }
    }

    private readonly Entry[] _entries;
    private readonly Dictionary<KeyCommand, Entry> _byCommand;

    // The keys the settings gave to a command that does not have them by default, in the order of the commands.
    private readonly (Entry Entry, BoundKey Key)[] _given;

    /// <summary>The table with <paramref name="keys"/> in place of the defaults of the commands they are for.</summary>
    /// <param name="keys">Keys by command name; an empty list for none. Every name is a command's.</param>
    public KeyTable(IReadOnlyDictionary<string, IReadOnlyList<KeyChord>> keys)
    {
        _entries =
        [
            .. KeyCommands.All.Select(c => keys.TryGetValue(c.Name, out var own)
                ? new Entry(c, [.. own.Where(k => !c.Fixed.Contains(k)).Distinct().Select(k => c.Defaults.FirstOrDefault(d => d.Chord == k) ?? BoundKey.Exactly(k))], custom: true)
                : new Entry(c, c.Defaults, custom: false)),
        ];
        _byCommand = _entries.ToDictionary(e => e.Command, ReferenceEqualityComparer.Instance as IEqualityComparer<KeyCommand>);
        _given = [.. _entries.Where(e => e.Custom).SelectMany(e => e.Keys.Where((_, i) => !e.IsDefault(i)).Select(k => (e, k)))];
        IsCustom = _entries.Any(e => e.Custom);
    }

    /// <summary>Whether the settings changed anything.</summary>
    public bool IsCustom { get; }

    /// <summary>Whether the settings say what keys <paramref name="command"/> has.</summary>
    public bool IsSet(KeyCommand command) => _byCommand[command].Custom;

    /// <summary>The keys of <paramref name="command"/>, those another command has taken included.</summary>
    public IReadOnlyList<BoundKey> KeysOf(KeyCommand command) => _byCommand[command].Keys;

    /// <summary>The keys given to a command that does not have them by default.</summary>
    public IEnumerable<(KeyCommand Command, BoundKey Key)> Given => _given.Select(g => (g.Entry.Command, g.Key));

    // ── What a key does ──────────────────────────────────────────────────────

    /// <summary>The window's key map in <paramref name="c"/>, listing everything the palette offers.</summary>
    public KeyMap Map(KeyContext c)
    {
        var map = new KeyMap();
        if (IsCustom)
        {
            if (KeepsF1(c)) map.On(KeyPattern.Plain(ConsoleKey.F1), KeyCommands.Commands.Message);
            foreach (var (entry, key) in _given)
            {
                if (!entry.Command.Hears(key.Chord, c)) continue;
                foreach (var pattern in key.Patterns) map.On(pattern, entry.Command.Message);
            }
        }
        foreach (var entry in _entries)
        {
            var command = entry.Command;
            if (!command.Offered(c)) continue;
            var binding = Binding(entry, c);
            if (command.InPalette)
            {
                if (command.Words is { } words && words(c) is var said && said != binding.HelpDescription) binding = binding with { HelpDescription = said };
                map.On(binding, command.Message);
            }
            else
            {
                for (var i = 0; i < binding.Patterns.Count; i++) map.On(binding.Patterns[i], command.Message);
            }
        }
        return map;
    }

    /// <summary>The command <paramref name="press"/> is a key of in <paramref name="c"/>: what <see cref="Map"/> does with it, or what a dialog that does its commands itself has to.</summary>
    public KeyCommand? Find(KeyMsg press, KeyContext c)
    {
        if (press == F1.Press() && KeepsF1(c)) return KeyCommands.Commands;
        foreach (var (entry, key) in _given)
            if (key.Matches(press) && entry.Command.Hears(key.Chord, c)) return entry.Command;
        foreach (var entry in _entries)
        {
            for (var i = 0; i < entry.Keys.Length; i++)
                if (entry.Keys[i].Matches(press) && Works(entry, i, c)) return entry.Command;
        }
        return null;
    }

    /// <summary>
    /// The command the settings gave <paramref name="press"/> to in <paramref name="c"/>, or null. A bar or dialog has fixed uses for
    /// Enter, Esc and the arrows with any modifier; one that was given away, such as Alt+Enter, is the command's.
    /// </summary>
    /// <param name="press">The key.</param>
    /// <param name="c">Where it was pressed.</param>
    /// <param name="typing">A line of text has the keyboard, so a bare key is not a command, whatever it is elsewhere in the pane; Insert, which types nothing, may be.</param>
    public KeyCommand? FindGiven(KeyMsg press, KeyContext c, bool typing)
    {
        foreach (var (entry, key) in _given)
            if (key.Matches(press) && !(typing && key.Chord.IsBare && key.Chord.Key != ConsoleKey.Insert) && entry.Command.Hears(key.Chord, c)) return entry.Command;
        return null;
    }

    /// <summary>Whether <paramref name="press"/> is a key of <paramref name="command"/>, wherever that works now: for a text field that copies with the same key.</summary>
    public bool IsKeyOf(KeyCommand command, KeyMsg press) => _byCommand[command].Keys.Any(k => k.Matches(press));

    private KeyBinding Binding(Entry entry, KeyContext c)
    {
        var command = entry.Command;
        // Not where its keys work. Some are shown nevertheless, to be learned; the palette only shows the rest without one.
        if (!command.HasKeysIn(c)) return command.AlwaysLabelled ? entry.Unkeyed with { HelpKey = entry.Label(Chords(entry, c)) } : entry.Unkeyed;

        var binding = entry.Binding(this, c);
        if (!IsCustom || !ReferenceEquals(command, KeyCommands.Commands) || !KeepsF1(c)) return binding;
        var label = entry.Label(Chords(entry, c).Where(k => k != F1));
        return binding with { HelpKey = label.Length == 0 ? KeyText.Label(F1) : label + "/" + KeyText.Label(F1) };
    }

    // Whether the key does its command now: it works here, and nobody was given it.
    private bool Works(Entry entry, int key, KeyContext c) => entry.Command.Hears(entry.Keys[key].Chord, c) && IsFree(entry, key, c);

    // Whether nothing that works now comes before the command for this key.
    private bool IsFree(Entry entry, int key, KeyContext c)
    {
        var bound = entry.Keys[key];
        if (_given.Length == 0 && entry.Command.DefaultsIn is null) return true;
        var isDefault = entry.IsDefault(key);
        if (isDefault && entry.Command.DefaultsIn is { } defaults && !defaults(c)) return false;
        if (_given.Length == 0) return true;
        var press = bound.Chord.Press();
        foreach (var (other, taken) in _given)
        {
            if (ReferenceEquals(other, entry))
            {
                // What comes after in the list comes after in rank, unless this is a default, which all of them go before.
                if (isDefault) continue;
                break;
            }
            if (taken.Matches(press) && other.Command.Hears(taken.Chord, c)) return false;
        }
        return bound.Chord != F1 || ReferenceEquals(entry.Command, KeyCommands.Commands) || !KeepsF1(c);
    }

    /// <summary>
    /// Whether F1 opens the palette in <paramref name="c"/> although the settings do not say so: nothing else that every terminal
    /// can send would, and without the palette there is no way to a command that has no key.
    /// </summary>
    public bool KeepsF1(KeyContext c)
    {
        if (!IsCustom || c.Surface != KeySurface.Window) return false;
        var palette = _byCommand[KeyCommands.Commands];
        foreach (var key in palette.Keys)
        {
            if (key.Chord.ArrivesAs() is not null || c.VimReads(key.Chord)) continue;
            var press = key.Chord.Press();
            var taken = false;
            foreach (var (other, given) in _given)
            {
                if (ReferenceEquals(other, palette)) continue;
                if (given.Matches(press) && other.Command.Hears(given.Chord, c)) { taken = true; break; }
            }
            if (!taken) return false;
        }
        return true;
    }

    // ── What a command's keys are called ─────────────────────────────────────

    // The command's keys that would do it here if it could be done now, the best one to show first.
    private IEnumerable<KeyChord> Chords(Entry entry, KeyContext c)
    {
        var command = entry.Command;
        for (var i = 0; i < entry.Keys.Length; i++)
        {
            var chord = entry.Keys[i].Chord;
            if (chord.IsBare && command.LettersIn is { } letters && !letters(c)) continue;
            if (!c.VimReads(chord) && IsFree(entry, i, c) && !(chord == F1 && ReferenceEquals(command, KeyCommands.Commands) && KeepsF1(c))) yield return chord;
        }
        if (ReferenceEquals(command, KeyCommands.Commands) && KeepsF1(c)) yield return F1;
    }

    /// <summary>The one key to name for <paramref name="command"/> in <paramref name="c"/>, whether or not it can be done just now, or null when it has none.</summary>
    public KeyChord? Best(KeyCommand command, KeyContext c, Func<KeyChord, bool>? where = null)
    {
        KeyChord? first = null, shown = null;
        var own = IsSet(command);
        foreach (var chord in Chords(_byCommand[command], c))
        {
            if (where is not null && !where(chord)) continue;
            if (!own && chord == command.Hinted) return chord;
            first ??= chord;
            if (shown is null && command.Shown.Contains(chord)) shown = chord;
        }
        // The user's first key is the one they want to see; of the defaults, the one that is shown everywhere.
        return own ? first ?? FixedOf(command) : shown ?? first ?? FixedOf(command);
    }

    private static KeyChord? FixedOf(KeyCommand command) => command.Fixed.Count > 0 ? command.Fixed[0] : null;

    /// <summary>
    /// The keys of <paramref name="command"/> that do it in at least one of the states the window can be in, for the lists of keys. A
    /// key that was given to something else wherever the command works is not one, nor is one that only works without Vim while
    /// <paramref name="vim"/> says its keys are on.
    /// </summary>
    public IReadOnlyList<KeyChord> InUse(KeyCommand command, bool vim = false)
    {
        var entry = _byCommand[command];
        var states = KeyContexts.With(vim);
        var keys = entry.Keys.Where(k => (!IsCustom && !vim) || states.Any(c => command.Hears(k.Chord, c) && ReferenceEquals(Find(k.Chord.Press(), c), command))).Select(k => k.Chord).ToList();
        if (ReferenceEquals(command, KeyCommands.Commands) && !keys.Contains(F1) && states.Any(KeepsF1)) keys.Add(F1);
        return [.. keys, .. command.Fixed];
    }
}
