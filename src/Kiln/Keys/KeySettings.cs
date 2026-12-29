using System.Text.Json;

using Kiln.Settings;

namespace Kiln.Keys;

/// <summary>Reads the <c>keys</c> of the settings: which keys they give to which command, and what is wrong with them.</summary>
internal static class KeySettings
{
    /// <summary>The property of <c>settings.json</c>.</summary>
    public const string Property = "keys";

    /// <summary>
    /// What is wrong or doubtful in the settings' keys: names and keys that do not exist, keys a command cannot have, two commands
    /// for one key, and keys most terminals do not send. Pure.
    /// </summary>
    public static IReadOnlyList<SettingsProblem> Problems(KilnSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return settings.Keys.Problems(settings.Vim);
    }

    /// <summary>What the keys of <paramref name="table"/> do to each other, with Vim's keys on or off: that decides which commands can work at the same time.</summary>
    internal static IReadOnlyList<SettingsProblem> Clashes(KeyTable table, bool vim) =>
        !table.IsCustom ? [] : [.. Conflicts(table, vim), .. F1Kept(table, vim), .. vim ? VimProblems(table) : []];

    /// <summary>The table of the <c>keys</c> object <paramref name="json"/>, and what is wrong in how it is written; null is an absent one.</summary>
    internal static (KeyTable Table, IReadOnlyList<SettingsProblem> Problems) Read(string? json)
    {
        if (json is null) return (KeyTable.Default, []);
        var problems = new List<SettingsProblem>();
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
        {
            problems.Add(new([Property], "\"keys\" is an object with a command's name and its keys, such as { \"run.script\": \"f5\" }. The default keys are used."));
            return (KeyTable.Default, problems);
        }

        var keys = new Dictionary<string, IReadOnlyList<KeyChord>>(StringComparer.Ordinal);
        foreach (var property in root.EnumerateObject())
        {
            if (KeyCommands.Find(property.Name) is not { } command)
            {
                var near = ClosestName.To(property.Name, KeyCommands.All.Select(c => c.Name));
                problems.Add(new([Property, property.Name], $"There is no command called \"{property.Name}\"{(near is null ? "; kiln --keys lists them" : $"; did you mean \"{near}\"?")}{(near is null ? "." : "")} It is ignored."));
                continue;
            }
            // Written twice, the last one counts, as for any JSON property.
            if (Chords(command, property.Value, problems) is { } chords) keys[command.Name] = chords;
            else keys.Remove(command.Name);
        }

        return (keys.Count == 0 ? KeyTable.Default : new KeyTable(keys), problems);
    }

    // ── One command's keys ───────────────────────────────────────────────────

    // The keys written for a command, or null when none of them can be used, which leaves it the ones it had: a typo should
    // not take a command's key away.
    private static List<KeyChord>? Chords(KeyCommand command, JsonElement value, List<SettingsProblem> problems)
    {
        string[] path = [Property, command.Name];
        var written = new List<string>();
        switch (value.ValueKind)
        {
            case JsonValueKind.Null:
                return [];
            case JsonValueKind.String:
                written.Add(value.GetString()!); // A JSON string's value is never null.
                break;
            case JsonValueKind.Array:
                foreach (var item in value.EnumerateArray())
                {
                    if (item.ValueKind == JsonValueKind.String) written.Add(item.GetString()!);
                    else problems.Add(new(path, $"{item.GetRawText()} is not a key; keys are strings, such as \"f5\". It is ignored."));
                }
                if (written.Count == 0 && value.GetArrayLength() > 0) return null;
                break;
            default:
                problems.Add(new(path, $"The keys of {command.Name} are a string or a list of strings, such as \"f5\" or [\"f5\", \"ctrl+e\"]. {Keeps(command)}"));
                return null;
        }
        if (written.All(string.IsNullOrWhiteSpace)) return [];

        var chords = new List<KeyChord>();
        var refused = new List<string>();
        foreach (var text in written.Where(t => !string.IsNullOrWhiteSpace(t)).SelectMany(KeyText.Split))
        {
            if (!KeyText.TryParse(text, out var chord, out var error)) refused.Add($"\"{text}\" {error}");
            else if (Refusal(command, chord) is { } why) refused.Add($"\"{text}\" {why}");
            else if (!chords.Contains(chord))
            {
                chords.Add(chord);
                if (chord.ArrivesAs() is { } other && !(command.Defaults.Any(d => d.Chord == chord) && written.Count > 1))
                    problems.Add(new(path, $"\"{text}\" reaches Kiln as {other} in many terminals; it needs one with the Kitty keyboard protocol.", IsWarning: true));
                if ((EditingLost(command, chord) ?? ExpandingLost(command, chord)) is { } lost) problems.Add(new(path, lost, IsWarning: true));
            }
        }
        problems.AddRange(refused.Select(r => new SettingsProblem(path, $"{r}{(r[^1] is '?' ? "" : ".")} {(chords.Count > 0 ? "It is ignored." : Keeps(command))}")));
        return chords.Count > 0 ? chords : null;
    }

    private static string Keeps(KeyCommand command) =>
        command.Defaults.Count + command.Fixed.Count == 0 ? $"{command.Name} stays without a key." : $"{command.Name} keeps {List(command.Defaults.Select(d => d.Chord).Concat(command.Fixed))}.";

    // Why the command cannot have the key, or null. One it has by default it always can.
    private static string? Refusal(KeyCommand command, KeyChord chord)
    {
        if (command.Defaults.Any(d => d.Chord == chord) || command.Fixed.Contains(chord)) return null;
        // There has to be a way out before anything is connected.
        if (chord == new KeyChord(default, 'c', Ctrl: true) && KeyContexts.All.Any(c => c.Surface == KeySurface.Connections && command.Hears(chord, c)) && !ReferenceEquals(command, KeyCommands.Quit))
            return "leaves the connect screen";
        if (!chord.IsBare) return null;
        if (chord.IsMovement) return "moves the cursor";
        if (chord.Key == ConsoleKey.Escape) return "closes and cancels, and leaves Vim's modes";

        var heard = KeyContexts.All.Where(c => command.Hears(chord, c)).ToList();
        // Insert does nothing while typing, so nothing is lost by giving it away.
        if (heard.Any(c => c.Typing) && chord.Key != ConsoleKey.Insert)
            return $"is needed for typing where {command.Name} works; use it with ctrl or alt, or use a function key";
        if (chord.Key == ConsoleKey.Enter && heard.Count > 0 && heard.All(c => c.Surface is not (KeySurface.Window or KeySurface.WatchRows)))
            return "already has a meaning in that dialog";
        return null;
    }

    // ── Conflicts ────────────────────────────────────────────────────────────

    // For every key of every command: whether it does the command in each of the states it could, by asking the table what it
    // does. A default loses to a key that was given away; of two commands given the same one, the first in the list has it.
    private static IEnumerable<SettingsProblem> Conflicts(KeyTable table, bool vim)
    {
        var given = table.Given.ToList();
        var said = new HashSet<(KeyCommand Winner, KeyCommand Loser, KeyChord Key)>();
        foreach (var loser in KeyCommands.All)
        {
            foreach (var key in table.KeysOf(loser))
            {
                // Most keys were not given to anything else, and need no asking.
                foreach (var press in key.Chord.Presses().Where(p => given.Any(g => !ReferenceEquals(g.Key, key) && g.Key.Matches(p))))
                {
                    var exact = press == key.Chord.Press();
                    foreach (var c in KeyContexts.With(vim).Where(c => IsHeard(loser, key, c)))
                    {
                        if (table.Find(press, c) is not { } winner || ReferenceEquals(winner, loser)) continue;
                        var taken = given.FirstOrDefault(g => ReferenceEquals(g.Command, winner) && g.Key.Matches(press)).Key;
                        // Two defaults share a key by design, and F1 kept for the palette is said apart (F1Lost).
                        if (taken is null || !said.Add((winner, loser, key.Chord))) continue;

                        var name = KeyText.Title(key.Chord);
                        // Both are pressed the same way where there is no code to tell them apart.
                        if (table.IsSet(loser))
                            yield return Warning(loser, exact ? $"{name} is also given to {winner.Name}, which has it wherever both work."
                                : $"{name} is also given to {winner.Name}, as {KeyText.Title(taken.Chord)}: many terminals send the same for both.");
                        else
                            yield return Warning(winner, exact ? $"{name} is taken from {loser.Name} ({loser.About}), which {Left(table.InUse(loser, vim), key.Chord)}."
                                : $"{name} is taken from {loser.Name} ({loser.About}) in the many terminals that send the same for it as for {KeyText.Title(taken.Chord)}.");
                    }
                }
            }
        }
    }

    private static SettingsProblem Warning(KeyCommand command, string message) => new([Property, command.Name], message, IsWarning: true);

    private static bool IsHeard(KeyCommand command, BoundKey key, KeyContext c) =>
        command.Hears(key.Chord, c) && (command.DefaultsIn is null || command.DefaultsIn(c) || !command.Defaults.Any(d => ReferenceEquals(d, key)));

    // Where F1 opens the palette although the settings do not say so: that it does, and which commands do not get it.
    private static IEnumerable<SettingsProblem> F1Kept(KeyTable table, bool vim)
    {
        var kept = KeyContexts.With(vim).Where(table.KeepsF1).ToList();
        if (kept.Count == 0) yield break;
        yield return Warning(KeyCommands.Commands, table.KeysOf(KeyCommands.Commands).All(k => k.Chord == F1)
            ? "The list of commands cannot be left without a key, so F1 still opens it."
            : kept.All(c => c.VimEditing) ? "Vim has its other keys in some modes, so F1 opens the list of commands there."
            : "None of its keys is sure to open the list of commands everywhere, so F1 does too.");
        foreach (var (command, key) in table.Given)
        {
            if (key.Chord != F1 || ReferenceEquals(command, KeyCommands.Commands) || !kept.Any(c => command.Hears(F1, c))) continue;
            yield return Warning(command, $"F1 stays with {KeyCommands.Commands.Name}, which would have no key without it; {command.Name} {Left(table.InUse(command, vim), F1)}.");
        }
    }

    private static readonly KeyChord F1 = new(ConsoleKey.F1);

    // What the loser is left with: the key may still be its own in a pane where the other command does not work.
    private static string Left(IReadOnlyList<KeyChord> inUse, KeyChord lost)
    {
        var others = inUse.Where(k => k != lost).ToList();
        return (others.Count > 0, inUse.Contains(lost)) switch
        {
            (true, false) => "still has " + List(others),
            (true, true) => $"still has {List(others)}, and {KeyText.Title(lost)} where only it works",
            (false, true) => "keeps it only where the other does not work",
            _ => "now has no key",
        };
    }

    // Vim's keys are not Kiln's to give away: a command with one of them has it in the modes where Vim does not read it.
    private static IEnumerable<SettingsProblem> VimProblems(KeyTable table)
    {
        foreach (var (command, key) in table.Given)
        {
            if (!KeyContexts.All.Any(c => c.VimReads(key.Chord) && command.HasKeysIn(c))) continue;
            var never = KeyContexts.All.Where(c => c.VimEditing).All(c => !command.Hears(key.Chord, c));
            var others = KeyContexts.All.Where(c => c is { Vim: not null, Surface: KeySurface.Window, Focus: not Pane.Editor } && command.HasKeysIn(c)).ToList();
            var where = !others.Any(c => c.VimReads(key.Chord)) ? "in the editor" : others.All(c => c.VimReads(key.Chord)) ? "in every pane" : "in the editor and most of the other panes";
            yield return Warning(command, $"{KeyText.Title(key.Chord)} is one of Vim's keys, which come first {where}{(never ? "" : " (it works in Insert mode)")}.");
        }
    }

    // ── What a key did before ────────────────────────────────────────────────

    // Text with something before and after the cursor on its line and in the lines, so that whatever a key moves or erases shows.
    private static readonly Editor.EditorState Sample = Editor.EditorState.Open(null, "one two\nthree four five\nsix").WithCursorAt(14);

    // A key the plain editor has a use of its own for, which no command of Kiln's had before: it is lost by giving it away. Alt with
    // a key that moves the cursor is only that key to the editor, so nobody misses it.
    private static string? EditingLost(KeyCommand command, KeyChord chord)
    {
        if (chord.Ctrl == chord.Alt || (chord.Alt && chord.Key is not (ConsoleKey.Backspace or ConsoleKey.Delete))) return null;
        var editors = KeyContexts.All.Where(c => c is { Surface: KeySurface.Window, Focus: Pane.Editor, Finding: false } && command.Hears(chord, c)).ToList();
        var press = chord.Press();
        if (editors.Count == 0 || editors.Any(c => KeyTable.Default.Find(press, c) is not null)) return null;
        var after = Sample.HandleKey(press, out var changed);
        return changed ? $"{KeyText.Title(chord)} no longer erases text in the editor."
            : after.CursorOffset != Sample.CursorOffset ? $"{KeyText.Title(chord)} no longer moves the cursor in the editor." : null;
    }

    // The trees open and close with Enter and Space, which a command of their pane has before them.
    private static string? ExpandingLost(KeyCommand command, KeyChord chord)
    {
        if (chord.Ctrl || chord.Alt || chord.Key is not (ConsoleKey.Enter or ConsoleKey.Spacebar)) return null;
        var heard = KeyContexts.With(vim: false).Where(c => c.Surface == KeySurface.Window && command.Hears(chord, c)).ToList();
        string?[] places = [heard.Any(c => c is { Focus: Pane.Explorer, ExplorerFiltering: false }) ? "the explorer" : null, heard.Any(c => c is { Focus: Pane.Results, OnPlan: true }) ? "the plan" : null,
            heard.Any(c => c is { Focus: Pane.Results, OnReferences: true, ReferenceSelected: false }) ? "the references" : null];
        var trees = places.OfType<string>().ToList();
        var where = trees.Count > 2 ? $"{string.Join(", ", trees[..^1])} and {trees[^1]}" : string.Join(" and ", trees);
        return trees.Count == 0 ? null : $"{KeyText.Title(chord)} no longer opens and closes what the cursor is on in {where}; Right and Left still do.";
    }

    /// <summary>Keys as a sentence lists them: <c>F5 and Ctrl+E</c>.</summary>
    private static string List(IEnumerable<KeyChord> chords)
    {
        var names = chords.Select(KeyText.Title).ToList();
        return names.Count < 2 ? string.Concat(names) : string.Join(", ", names.Take(names.Count - 1)) + " and " + names[^1];
    }
}
