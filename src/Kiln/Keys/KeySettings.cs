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
        return settings.Vim ? [.. settings.Keys.Problems, .. VimProblems(settings.Keys.Table)] : settings.Keys.Problems;
    }

    /// <summary>The table and the problems of the <c>keys</c> object <paramref name="json"/>; null is an absent one.</summary>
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

        var table = keys.Count == 0 ? KeyTable.Default : new KeyTable(keys);
        problems.AddRange(Conflicts(table));
        // Where only Vim has the palette's key, VimProblems says so.
        if (KeyContexts.All.Any(c => c.Vim is null && table.KeepsF1(c)))
        {
            problems.Add(new([Property, KeyCommands.Commands.Name], table.KeysOf(KeyCommands.Commands).Count == 0
                ? "The list of commands cannot be left without a key, so F1 still opens it."
                : "None of its keys is sure to open the list of commands everywhere, so F1 does too.", IsWarning: true));
        }
        return (table, problems);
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
                if (chord is { Ctrl: true, Alt: false, Key: ConsoleKey.LeftArrow or ConsoleKey.RightArrow or ConsoleKey.Home or ConsoleKey.End or ConsoleKey.Backspace or ConsoleKey.Delete }
                    && KeyContexts.All.Any(c => c.Typing && command.Hears(chord, c)))
                    problems.Add(new(path, $"{KeyText.Title(chord)} no longer {(chord.Key is ConsoleKey.Backspace or ConsoleKey.Delete ? "erases a word" : "moves the cursor")} in the editor.", IsWarning: true));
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
        if (command.Defaults.Any(d => d.Chord == chord) || command.Fixed.Contains(chord) || !chord.IsBare) return null;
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

    // For every key given to a command: who else has it where both work. A default loses it, and of two that were both given
    // it the first in the list of commands keeps it.
    private static IEnumerable<SettingsProblem> Conflicts(KeyTable table)
    {
        var given = table.Given.ToList();
        if (given.Count == 0) yield break;
        var order = KeyCommands.All.Select((c, i) => (c, i)).ToDictionary(x => x.c, x => x.i, ReferenceEqualityComparer.Instance as IEqualityComparer<KeyCommand>);
        foreach (var (winner, taken) in given)
        {
            foreach (var loser in KeyCommands.All)
            {
                if (ReferenceEquals(loser, winner)) continue;
                foreach (var key in table.KeysOf(loser))
                {
                    if (!taken.Matches(key.Chord.Press())) continue;
                    var isDefault = loser.Defaults.Any(d => ReferenceEquals(d, key));
                    if (!isDefault && order[loser] < order[winner]) continue;
                    if (!KeyContexts.All.Any(c => winner.Hears(taken.Chord, c) && loser.Hears(key.Chord, c) && (!isDefault || loser.DefaultsIn is null || loser.DefaultsIn(c)))) continue;

                    var name = KeyText.Title(key.Chord);
                    if (table.IsSet(loser))
                        yield return new([Property, loser.Name], $"{name} is also given to {winner.Name}, which has it wherever both work.", IsWarning: true);
                    else
                        yield return new([Property, winner.Name], $"{name} is taken from {loser.Name} ({loser.About}), which {Left(table.InUse(loser), key.Chord)}.", IsWarning: true);
                }
            }
        }
    }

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
            var read = KeyContexts.All.Where(c => c.VimReads(key.Chord) && command.HasKeysIn(c)).ToList();
            if (read.Count == 0) continue;
            var never = KeyContexts.All.Where(c => c.VimEditing).All(c => !command.Hears(key.Chord, c));
            yield return new([Property, command.Name], $"{KeyText.Title(key.Chord)} is one of Vim's keys, which come first in the editor{(never ? "" : " (it works in Insert mode)")}.", IsWarning: true);
        }
    }

    /// <summary>Keys as a sentence lists them: <c>F5 and Ctrl+E</c>.</summary>
    private static string List(IEnumerable<KeyChord> chords)
    {
        var names = chords.Select(KeyText.Title).ToList();
        return names.Count < 2 ? string.Concat(names) : string.Join(", ", names.Take(names.Count - 1)) + " and " + names[^1];
    }
}
