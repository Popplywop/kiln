using System.Globalization;
using System.Text;

using Kiln.Settings;

namespace Kiln.Keys;

/// <summary>
/// Keys as text: what <c>settings.json</c>, the palette, the help bar and the messages say, and the way back. Everything one of
/// the writers here produces is something <see cref="ParseList"/> reads, so a key can be copied from where it is shown.
/// </summary>
internal static class KeyText
{
    // Each key's names: first the one written to settings, then as the palette and help bar show it, then as a sentence does, then the synonyms.
    private static readonly (ConsoleKey Key, string[] Names)[] Named =
    [
        (ConsoleKey.Enter, ["enter", "enter", "Enter", "return"]),
        (ConsoleKey.Escape, ["esc", "esc", "Esc", "escape"]),
        (ConsoleKey.Tab, ["tab", "tab", "Tab"]),
        (ConsoleKey.Spacebar, ["space", "space", "Space", "spacebar"]),
        (ConsoleKey.Backspace, ["backspace", "backspace", "Backspace", "bksp", "bs"]),
        (ConsoleKey.Delete, ["delete", "delete", "Delete", "del"]),
        (ConsoleKey.Insert, ["insert", "insert", "Insert", "ins"]),
        (ConsoleKey.Home, ["home", "home", "Home"]),
        (ConsoleKey.End, ["end", "end", "End"]),
        (ConsoleKey.PageUp, ["pageUp", "pgup", "PageUp", "prior"]),
        (ConsoleKey.PageDown, ["pageDown", "pgdn", "PageDown", "pgdown", "next"]),
        (ConsoleKey.UpArrow, ["up", "↑", "Up", "upArrow", "arrowUp"]),
        (ConsoleKey.DownArrow, ["down", "↓", "Down", "downArrow", "arrowDown"]),
        (ConsoleKey.LeftArrow, ["left", "←", "Left", "leftArrow", "arrowLeft"]),
        (ConsoleKey.RightArrow, ["right", "→", "Right", "rightArrow", "arrowRight"]),
    ];

    private static readonly Dictionary<string, char> Punctuation = new(StringComparer.OrdinalIgnoreCase)
    {
        ["plus"] = '+', ["minus"] = '-', ["hyphen"] = '-', ["comma"] = ',', ["period"] = '.', ["dot"] = '.', ["slash"] = '/', ["backslash"] = '\\',
        ["semicolon"] = ';', ["colon"] = ':', ["quote"] = '\'', ["backtick"] = '`', ["backquote"] = '`', ["equals"] = '=', ["equal"] = '=',
        ["leftBracket"] = '[', ["bracketLeft"] = '[', ["rightBracket"] = ']', ["bracketRight"] = ']', ["asterisk"] = '*', ["star"] = '*',
    };

    private static readonly Dictionary<string, ConsoleKey> Keys = Named
        .SelectMany(k => k.Names.Select(n => (Name: n, k.Key)))
        .Concat(Enumerable.Range(1, 24).Select(i => (Name: "f" + i.ToString(CultureInfo.InvariantCulture), Key: ConsoleKey.F1 + (i - 1))))
        .DistinctBy(k => k.Name.ToUpperInvariant())
        .ToDictionary(k => k.Name, k => k.Key, StringComparer.OrdinalIgnoreCase);

    /// <summary>As <c>settings.json</c> would have it: <c>ctrl+down</c>, <c>f5</c>, <c>Y</c>.</summary>
    public static string Setting(KeyChord chord) => Write(chord, 0, "ctrl+", "shift+", "alt+");

    /// <summary>As the palette and the help bar show it: <c>ctrl+↓</c>, <c>F5</c>.</summary>
    public static string Label(KeyChord chord) => Write(chord, 1, "ctrl+", "shift+", "alt+");

    /// <summary>As a sentence has it: <c>Ctrl+Down</c>, <c>F5</c>.</summary>
    public static string Title(KeyChord chord) => Write(chord, 2, "Ctrl+", "Shift+", "Alt+");

    private static string Write(KeyChord chord, int style, string ctrl, string shift, string alt)
    {
        if (chord == default) return "";
        var text = new StringBuilder();
        var bareCapital = chord is { Character: not '\0', Shift: true, Ctrl: false, Alt: false };
        if (chord.Ctrl) text.Append(ctrl);
        if (chord.Shift && !bareCapital) text.Append(shift);
        if (chord.Alt) text.Append(alt);
        if (chord.Character != '\0')
        {
            // A letter alone keeps its case, which means something; with modifiers a sentence writes it large.
            var large = bareCapital || (style == 2 && (chord.Ctrl || chord.Alt));
            return text.Append(large ? char.ToUpperInvariant(chord.Character) : chord.Character).ToString();
        }
        if (chord.IsFunctionKey) return text.Append(style == 0 ? 'f' : 'F').Append((chord.Key - ConsoleKey.F1 + 1).ToString(CultureInfo.InvariantCulture)).ToString();
        foreach (var (key, names) in Named)
            if (key == chord.Key) return text.Append(names[style]).ToString();
        return text.Append(chord.Key).ToString();
    }

    /// <summary>
    /// The keys <paramref name="text"/> names: one, or several as the palette (<c>F12/alt+g</c>) and the lists of keys
    /// (<c>F12, Alt+G</c>) show them. A slash or comma is a separator only after a whole key, so <c>/</c> and <c>alt+,</c> are keys.
    /// </summary>
    public static IEnumerable<string> Split(string text)
    {
        var start = 0;
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] is not ('/' or ',')) continue;
            var before = text.AsSpan(start, i - start).Trim();
            // "alt+" is still waiting for its key, which this is; "alt++" is not.
            if (before.Length == 0 || (before.Length > 1 && before[^1] == '+' && before[^2] != '+')) continue;
            yield return text[start..i].Trim();
            start = i + 1;
        }
        yield return text[start..].Trim();
    }

    /// <summary>Reads every key of <paramref name="text"/>; null when one of them is not a key.</summary>
    public static IReadOnlyList<KeyChord>? ParseList(string text)
    {
        var chords = new List<KeyChord>();
        foreach (var part in Split(text))
        {
            if (!TryParse(part, out var chord, out _)) return null;
            chords.Add(chord);
        }
        return chords;
    }

    /// <summary>
    /// Reads one key: modifiers in any order and case, joined by <c>+</c> with or without spaces, then the key by name or by its
    /// character. A capital by itself is that letter with Shift. <paramref name="error"/> says what is wrong, as the end of a sentence
    /// that starts with the text.
    /// </summary>
    public static bool TryParse(string text, out KeyChord chord, out string? error)
    {
        chord = default;
        error = null;
        var rest = text.Trim();
        if (rest.Length == 0) { error = "names no key"; return false; }

        bool ctrl = false, shift = false, alt = false;
        // A + that starts what is left is the key itself, as in "ctrl++".
        for (int plus; (plus = rest.IndexOf('+')) > 0;)
        {
            var name = rest[..plus].Trim();
            if (name.Any(char.IsWhiteSpace)) { error = Several; return false; }
            switch (name.ToUpperInvariant())
            {
                case "CTRL" or "CONTROL" or "CTL": ctrl = true; break;
                case "SHIFT": shift = true; break;
                case "ALT" or "OPTION" or "OPT": alt = true; break;
                case "CMD" or "COMMAND" or "WIN" or "WINDOWS" or "SUPER" or "META":
                    error = $"uses {name}, which terminals keep for themselves; ctrl, alt and shift are the ones to use";
                    return false;
                default:
                    error = $"is not a key: {name} is no modifier (ctrl, alt and shift are)";
                    return false;
            }
            rest = rest[(plus + 1)..].Trim();
            if (rest.Length == 0) { error = "ends without a key"; return false; }
        }

        if (rest.Any(char.IsWhiteSpace)) { error = Several; return false; }

        if (rest.Length == 1 || Punctuation.ContainsKey(rest)) return TryCharacter(Punctuation.TryGetValue(rest, out var named) ? named : rest[0], rest, ctrl, shift, alt, out chord, out error);

        if (!Keys.TryGetValue(rest, out var key) && !Keys.TryGetValue(rest.Replace("-", "", StringComparison.Ordinal).Replace("_", "", StringComparison.Ordinal), out key))
        {
            // "ctrl-f5" is how some write it.
            if (rest.Contains('-', StringComparison.Ordinal) && TryParse(text.Replace('-', '+'), out var dashed, out _)) error = $"is not a key; write \"{Setting(dashed)}\"";
            else error = "is not a key" + (ClosestName.To(rest, Keys.Keys) is { } near ? $"; did you mean \"{Setting(new KeyChord(Keys[near], '\0', ctrl, shift, alt))}\"?" : "");
            return false;
        }
        chord = new KeyChord(key, '\0', ctrl, shift, alt);
        return true;
    }

    // One after the other is not a key here, as it is in some editors.
    private const string Several = "is more than one key; give one, or a list such as [\"f5\", \"ctrl+e\"]";

    private static bool TryCharacter(char c, string written, bool ctrl, bool shift, bool alt, out KeyChord chord, out string? error)
    {
        chord = default;
        error = null;
        // The arrows the help bar draws.
        if (Keys.TryGetValue(c.ToString(), out var arrow)) { chord = new KeyChord(arrow, '\0', ctrl, shift, alt); return true; }
        if (char.IsControl(c) || char.IsSurrogate(c)) { error = "is not a key"; return false; }

        var lower = char.ToLowerInvariant(c);
        if (char.IsLetter(c))
        {
            // With modifiers the case says nothing ("Ctrl+E" is how people write it); alone it is all there is.
            if (!ctrl && !alt && lower != c) shift = true;
        }
        else if (shift && !ctrl)
        {
            error = $"depends on the keyboard; write the character it types instead of shift+{written}";
            return false;
        }

        if (ctrl && !KeyChord.HasCtrl(lower))
        {
            error = lower == '[' ? "is what a terminal sends for Esc" : $"cannot be told from other punctuation with Ctrl; alt+{written} would do";
            return false;
        }
        chord = new KeyChord(default, lower, ctrl, shift, alt);
        return true;
    }
}
