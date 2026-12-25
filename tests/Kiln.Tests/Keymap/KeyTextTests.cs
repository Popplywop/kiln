using System.Globalization;

using ConsoleForge.Core;

using Kiln.Keys;

using Kiln.Settings;

namespace Kiln.Tests.Keymap;

/// <summary>Keys as text, and back.</summary>
public class KeyTextTests
{
    private static KeyChord Parse(string text)
    {
        Assert.True(KeyText.TryParse(text, out var chord, out var error), $"{text}: {error}");
        return chord;
    }

    private static string Error(string text)
    {
        Assert.False(KeyText.TryParse(text, out _, out var error), text);
        return error!;
    }

    /// <summary>Every key a command can be given, with every combination of modifiers that has a meaning.</summary>
    private static IEnumerable<KeyChord> EveryChord()
    {
        ConsoleKey[] named = [ConsoleKey.Enter, ConsoleKey.Escape, ConsoleKey.Tab, ConsoleKey.Spacebar, ConsoleKey.Backspace, ConsoleKey.Delete, ConsoleKey.Insert, ConsoleKey.Home, ConsoleKey.End,
            ConsoleKey.PageUp, ConsoleKey.PageDown, ConsoleKey.UpArrow, ConsoleKey.DownArrow, ConsoleKey.LeftArrow, ConsoleKey.RightArrow, .. Enumerable.Range(0, 24).Select(i => ConsoleKey.F1 + i)];
        for (var mods = 0; mods < 8; mods++)
        {
            var (ctrl, shift, alt) = ((mods & 1) != 0, (mods & 2) != 0, (mods & 4) != 0);
            foreach (var key in named) yield return new KeyChord(key, '\0', ctrl, shift, alt);
            for (var c = '!'; c <= '~'; c++)
            {
                if (char.IsAsciiLetterUpper(c)) continue;
                if (ctrl && !KeyChord.HasCtrl(c)) continue;
                // Shift with a digit or punctuation is the character it types, unless Ctrl keeps it from typing.
                if (shift && !ctrl && !char.IsAsciiLetter(c)) continue;
                yield return new KeyChord(default, c, ctrl, shift, alt);
            }
        }
    }

    [Fact]
    public void Every_key_reads_back_from_each_way_it_is_written()
    {
        var chords = EveryChord().ToList();
        Assert.Equal(chords.Count, chords.Distinct().Count());
        foreach (var chord in chords)
        {
            Assert.Equal(chord, Parse(KeyText.Setting(chord)));
            Assert.Equal(chord, Parse(KeyText.Label(chord)));
            Assert.Equal(chord, Parse(KeyText.Title(chord)));
        }
    }

    [Fact]
    public void Lists_of_keys_read_back_from_the_way_they_are_shown()
    {
        var chords = EveryChord().ToList();
        // Every key next to a slash and a comma, on either side, which are keys and separators both.
        foreach (var other in new[] { new KeyChord(default, '/'), new KeyChord(default, ',', Alt: true), new KeyChord(default, '+'), new KeyChord(default, '+', Alt: true), new KeyChord(ConsoleKey.F5) })
        {
            foreach (var chord in chords)
            {
                foreach (var pair in new[] { new[] { chord, other }, [other, chord] })
                {
                    Assert.Equal(pair, KeyText.ParseList(string.Join('/', pair.Select(KeyText.Label))));
                    Assert.Equal(pair, KeyText.ParseList(string.Join(", ", pair.Select(KeyText.Title))));
                }
            }
        }
    }

    [Fact]
    public void A_key_matches_its_own_press_and_no_other_keys()
    {
        var chords = EveryChord().ToList();
        // Two spellings of a chord some terminals have no code for: Ctrl+Space arrives as Ctrl+2 there, and Ctrl+/ as Ctrl+7.
        bool Aliased(KeyChord a, KeyChord b) => (KeyText.Setting(a).Replace("alt+", ""), KeyText.Setting(b).Replace("alt+", "")) is ("ctrl+space", "ctrl+2") or ("ctrl+/", "ctrl+7");
        foreach (var chord in chords)
        {
            var patterns = chord.Patterns();
            foreach (var other in chords)
            {
                var matches = patterns.Any(p => p.Matches(other.Press()));
                if (matches != (chord == other) && !Aliased(chord, other)) Assert.Fail($"{KeyText.Setting(chord)} and {KeyText.Setting(other)}");
            }
            Assert.Equal(chord, KeyChord.Of(patterns[0]));
        }
    }

    [Theory]
    [InlineData("ctrl+shift+f5", "ctrl+shift+f5")]
    [InlineData("SHIFT + Ctrl+ F5", "ctrl+shift+f5")]
    [InlineData("alt+ctrl+E", "ctrl+alt+e")]
    [InlineData("control+e", "ctrl+e")]
    [InlineData("option+e", "alt+e")]
    [InlineData("Ctrl+E", "ctrl+e")]
    [InlineData("Y", "Y")]
    [InlineData("shift+y", "Y")]
    [InlineData("y", "y")]
    [InlineData("É", "É")]
    [InlineData("ctrl+.", "ctrl+.")]
    [InlineData("alt+,", "alt+,")]
    [InlineData("alt+comma", "alt+,")]
    [InlineData("/", "/")]
    [InlineData("+", "+")]
    [InlineData("alt++", "alt++")]
    [InlineData("alt + +", "alt++")]
    [InlineData("alt+plus", "alt++")]
    [InlineData("return", "enter")]
    [InlineData("ESC", "esc")]
    [InlineData("escape", "esc")]
    [InlineData("ctrl+spacebar", "ctrl+space")]
    [InlineData("del", "delete")]
    [InlineData("ctrl+PgDn", "ctrl+pageDown")]
    [InlineData("ctrl+page_down", "ctrl+pageDown")]
    [InlineData("ctrl+page-down", "ctrl+pageDown")]
    [InlineData("ctrl+ArrowDown", "ctrl+down")]
    [InlineData("ctrl+↓", "ctrl+down")]
    [InlineData("F24", "f24")]
    [InlineData("ctrl+-", "ctrl+-")]
    public void Reads_the_ways_people_write_a_key(string text, string expected) => Assert.Equal(expected, KeyText.Setting(Parse(text)));

    [Theory]
    [InlineData("", "names no key")]
    [InlineData("ctrl+", "ends without a key")]
    [InlineData("ctrl", "is not a key")]
    [InlineData("f25", "is not a key")]
    [InlineData("ctrl+entr", "did you mean \"ctrl+enter\"?")]
    [InlineData("hyper+a", "hyper is no modifier")]
    [InlineData("cmd+s", "terminals keep for themselves")]
    [InlineData("ctrl+k ctrl+s", "more than one key")]
    [InlineData("g g", "more than one key")]
    [InlineData("ctrl-p", "write \"ctrl+p\"")]
    [InlineData("shift+/", "write the character it types")]
    [InlineData("shift+1", "write the character it types")]
    [InlineData("ctrl+;", "other punctuation")]
    [InlineData("ctrl+[", "sends for Esc")]
    public void Says_what_is_wrong(string text, string expected) => Assert.Contains(expected, Error(text));

    [Theory]
    [InlineData("ctrl+i", "Tab")]
    [InlineData("ctrl+m", "Enter")]
    [InlineData("ctrl+j", "Enter")]
    [InlineData("ctrl+h", "Backspace")]
    [InlineData("ctrl+alt+i", "Alt+Tab")]
    [InlineData("ctrl+shift+p", "Ctrl+P")]
    [InlineData("ctrl+shift+i", "Tab")]
    [InlineData("ctrl+enter", "Enter")]
    [InlineData("shift+enter", "Enter")]
    [InlineData("ctrl+tab", "Tab")]
    [InlineData("ctrl+shift+tab", "Shift+Tab")]
    [InlineData("ctrl+1", "1")]
    [InlineData("ctrl+2", null)]
    [InlineData("shift+alt+tab", "Esc, then Shift+Tab")]
    [InlineData("ctrl+.", ".")]
    [InlineData("f22", "nothing")]
    [InlineData("ctrl+e", null)]
    [InlineData("ctrl+space", null)]
    [InlineData("ctrl+/", null)]
    [InlineData("shift+tab", null)]
    [InlineData("alt+enter", null)]
    [InlineData("alt+shift+e", null)]
    [InlineData("ctrl+shift+f5", null)]
    [InlineData("ctrl+shift+down", null)]
    [InlineData("Y", null)]
    public void Knows_which_keys_a_plain_terminal_sends_as_another(string text, string? other) => Assert.Equal(other, Parse(text).ArrivesAs());

    [Theory]
    [InlineData("run.scirpt", "run.script")]
    [InlineData("debug.stepover", "debug.stepOver")]
    [InlineData("quit", null)]
    [InlineData("something.else.entirely", null)]
    public void Finds_the_name_that_was_meant(string text, string? expected) => Assert.Equal(expected, ClosestName.To(text, KeyCommands.All.Select(c => c.Name)));

    // ── In any culture, and any text ─────────────────────────────────────────

    // Turkish has another capital for i, and Arabic other digits.
    [Theory]
    [InlineData("en-US")]
    [InlineData("tr-TR")]
    [InlineData("ar-SA")]
    [InlineData("")]
    public void What_is_shown_is_read_back_in_any_culture(string culture)
    {
        var (before, beforeUI) = (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture);
        CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = new CultureInfo(culture);
        try
        {
            var chords = EveryChord().Concat("éßñжiı".SelectMany(c => new[] { new KeyChord(default, c), new KeyChord(default, c, Alt: true) })).Distinct().ToList();
            foreach (var chord in chords)
            {
                Assert.Equal(chord, Parse(KeyText.Label(chord)));
                if (chord.Ctrl || chord.Alt) Assert.Equal(chord, Parse(KeyText.Label(chord).ToUpperInvariant()));
            }
            var r = new Random(1);
            for (var i = 0; i < 2000; i++)
            {
                var some = Enumerable.Range(0, r.Next(2, 5)).Select(_ => chords[r.Next(chords.Count)]).ToList();
                Assert.Equal(some, KeyText.ParseList(string.Join('/', some.Select(KeyText.Label))));
                Assert.Equal(some, KeyText.ParseList(string.Join(", ", some.Select(KeyText.Title))));
            }
        }
        finally { (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture) = (before, beforeUI); }
    }

    [Fact]
    public void Odd_text_is_a_key_that_reads_back_or_has_a_reason()
    {
        string[] bits = ["ctrl", "alt", "shift", "+", "+", " ", "/", ",", "f5", "f0", "f25", "f05", "f 5", "-", "_", "é", "\u200b", "\ud83d", "😀", "\0", "\n", "\t", "cmd", "", "esc", "↑", "K", "İ", "ı", "ﬁ", "[", "ctrl-", "^c", "<C-x>", "¨"];
        var r = new Random(5);
        for (var i = 0; i < 20_000; i++)
        {
            var text = string.Concat(Enumerable.Range(0, r.Next(1, 7)).Select(_ => bits[r.Next(bits.Length)]));
            // Shift with a letter that has no capital is that letter.
            if (!KeyText.TryParse(text, out var chord, out var error)) Assert.False(string.IsNullOrEmpty(error), text);
            else if (chord.Character == '\0' || char.ToUpperInvariant(chord.Character) != chord.Character) Assert.Equal(chord, Parse(KeyText.Setting(chord)));
        }
    }

    // ── What terminals send ──────────────────────────────────────────────────

    [Fact]
    public void A_key_matches_what_terminals_send_or_says_that_it_does_not()
    {
        foreach (var chord in EveryChord())
        {
            var patterns = chord.Patterns();
            bool Matches(string bytes) => TerminalKeys.Decode(bytes) is [var key] && patterns.Any(p => p.Matches(key));

            Assert.True(Matches(ChordBytes.Kitty(chord)), $"{KeyText.Setting(chord)} from a terminal with the Kitty keyboard protocol");
            var legacy = ChordBytes.Legacy(chord) is { } bytes && Matches(bytes);
            Assert.True(legacy == (chord.ArrivesAs() is null), $"{KeyText.Setting(chord)} from another one: matches {legacy}, said to arrive as {chord.ArrivesAs() ?? "itself"}");
        }
    }
}
