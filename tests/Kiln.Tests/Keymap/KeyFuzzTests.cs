using ConsoleForge.Core;

using Kiln.Keys;
using Kiln.Settings;

namespace Kiln.Tests.Keymap;

/// <summary>
/// Random keys in the settings: what the settings are said to do is what happens, in every state. A normal run tries the same
/// ones every time; <c>KILN_KEYS_FUZZ=1000</c> tries more.
/// </summary>
public class KeyFuzzTests
{
    private static int Rounds(int normal) => int.TryParse(Environment.GetEnvironmentVariable("KILN_KEYS_FUZZ"), out var n) ? n : normal;

    // Few enough to clash often: the defaults, and others that are close to one or that dialogs read themselves.
    private static readonly KeyChord[] Pool =
    [
        .. KeyCommands.All.SelectMany(c => c.Defaults).Select(d => d.Chord).Concat(new[]
        {
            "f13", "f14", "alt+q", "ctrl+g", "j", "J", "+", "space", "insert", "ctrl+2", "ctrl+7", "ctrl+/", "alt+?", "f1", "shift+f1", "ctrl+f1", "shift+f8", "ctrl+shift+e", "ctrl+f5", "ctrl+i", "ctrl+shift+p",
            "alt+enter", "ctrl+enter", "alt+esc", "ctrl+esc", "alt+up", "ctrl+down", "alt+tab", "ctrl+shift+c", "alt+backspace", "ctrl+d", "ctrl+r", "alt+y", "ctrl+home",
        }.SelectMany(t => KeyText.ParseList(t)!)).Distinct(),
    ];

    private static string RandomKeys(Random r) => "{" + string.Join(",", Enumerable.Range(0, r.Next(1, 9)).Select(_ => KeyCommands.All[r.Next(KeyCommands.All.Count)].Name).Distinct()
        .Select(name => $"\"{name}\": [{string.Join(",", Enumerable.Range(0, r.Next(0, 4)).Select(_ => System.Text.Json.JsonSerializer.Serialize(KeyText.Setting(Pool[r.Next(Pool.Length)]))))}]")) + "}";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Every_clash_is_said_and_nothing_else_is(bool vim)
    {
        var r = new Random(vim ? 1 : 2);
        var states = KeyContexts.With(vim).DistinctBy(c => (string.Join(' ', KeyCommands.All.Select(k => k.HasKeysIn(c))), c.VimEditing ? (c.Vim, c.VimBusy) : default, c.Surface)).ToList();
        for (var n = Rounds(60); n > 0; n--)
        {
            var json = RandomKeys(r);
            var settings = new KilnSettings { Keys = KeyOverrides.Parse(json), Vim = vim };
            var table = settings.Keys.Table;
            var problems = KeySettings.Problems(settings);
            var given = table.Given.ToList();
            var said = problems.Where(p => p.IsWarning).Select(p => p.Message.Split(" is taken from ") is [var key, var rest] ? (Winner: p.Path[1], Loser: rest.Split(' ')[0], Key: key)
                : p.Message.Split(" is also given to ") is [var key2, var rest2] ? (Winner: rest2.Split(',')[0], Loser: p.Path[1], Key: key2) : default).Where(s => s != default).ToHashSet();
            var happened = new HashSet<(string, string, string)>();
            void Fail(string what) => Assert.Fail($"{json}\n{what}\nsaid: {string.Join("\n      ", problems.Select(p => $"{string.Join('.', p.Path)}: {p.Message}"))}");

            var palettesF1 = false;
            var lostF1 = new HashSet<string>();
            var working = new HashSet<(KeyCommand, KeyChord)>();
            foreach (var c in states)
            {
                if (c.Surface == KeySurface.Window && !table.KeysOf(KeyCommands.Commands).Append(BoundKey.Exactly(new KeyChord(ConsoleKey.F1)))
                    .Any(k => k.Chord.ArrivesAs() is null && ReferenceEquals(table.Find(k.Chord.Press(), c), KeyCommands.Commands))) Fail($"nothing opens the palette in {c}");
                foreach (var command in KeyCommands.All)
                {
                    foreach (var key in table.KeysOf(command))
                    {
                        if (!command.Hears(key.Chord, c)) continue;
                        var isGiven = given.Any(g => ReferenceEquals(g.Key, key));
                        if (!isGiven && command.DefaultsIn is { } defaults && !defaults(c)) continue;
                        foreach (var press in key.Chord.Presses())
                        {
                            var does = table.Find(press, c);
                            if (ReferenceEquals(does, command)) { if (press == key.Chord.Press()) working.Add((command, key.Chord)); continue; }
                            if (does is null) { Fail($"{key.Chord} of {command} does nothing in {c}"); continue; }
                            if (given.Any(g => ReferenceEquals(g.Command, does) && g.Key.Matches(press))) happened.Add((does.Name, command.Name, KeyText.Title(key.Chord)));
                            else if (isGiven && ReferenceEquals(does, KeyCommands.Commands)) { palettesF1 = true; lostF1.Add(command.Name); }
                            else if (isGiven) Fail($"{key.Chord} of {command} does {does} in {c}");
                        }
                    }
                }
            }
            // Vim's keys are not clashes between commands: which of those there are is worked out for the editor without it.
            if (vim ? !happened.IsSubsetOf(said) : !happened.SetEquals(said)) Fail($"happened: {string.Join(" ", happened)}");
            if (palettesF1 && !problems.Any(p => p.Path[1] == KeyCommands.Commands.Name && p.Message.Contains("F1", StringComparison.Ordinal))) Fail("F1 is kept for the palette");
            foreach (var command in lostF1)
                if (!problems.Any(p => p.Path[1] == command && p.Message.Contains("F1 stays", StringComparison.Ordinal))) Fail($"{command} does not get F1");
            // What the list of keys has is what works.
            foreach (var command in KeyCommands.All)
            {
                var listed = table.InUse(command, vim).Except(command.Fixed).ToHashSet();
                var works = working.Where(w => ReferenceEquals(w.Item1, command)).Select(w => w.Item2).ToHashSet();
                if (ReferenceEquals(command, KeyCommands.Commands) && states.Any(table.KeepsF1)) works.Add(new KeyChord(ConsoleKey.F1));
                if (!listed.SetEquals(works)) Fail($"{command} is listed with {string.Join(", ", listed.Select(KeyText.Setting))} and works with {string.Join(", ", works.Select(KeyText.Setting))}");
            }
        }
    }

    // A key that was accepted does its command wherever another would, whatever a dialog or a line of text does with it otherwise.
    [Fact]
    public void Any_key_that_is_accepted_does_what_any_other_would()
    {
        const string Neutral = "ctrl+shift+f22";
        var r = new Random(3);
        var states = WindowStates.All();
        // Any key takes a notice away, also one that nothing has.
        var nothing = states.ToDictionary(s => s.Key, s => Press(s.Value, KeyOverrides.None, new KeyChord(ConsoleKey.F21, Ctrl: true, Shift: true)));
        var tried = 0;
        for (var n = Rounds(250); n > 0; n--)
        {
            var command = KeyCommands.All[r.Next(KeyCommands.All.Count)];
            var chord = Pool[r.Next(Pool.Length)];
            var with = KeyOverrides.Parse($$"""{ "{{command.Name}}": {{System.Text.Json.JsonSerializer.Serialize(KeyText.Setting(chord))}} }""");
            if (with.Table.Given.All(g => g.Key.Chord != chord)) continue;
            var other = KeyOverrides.Parse($$"""{ "{{command.Name}}": "{{Neutral}}" }""");
            Assert.True(KeyText.TryParse(Neutral, out var neutral, out _));
            foreach (var (name, state) in states)
            {
                var c = state.KeyContext;
                // Letters are typed where there is a line for them, and Vim has the keys it reads.
                if (chord.IsBare && chord.Key != ConsoleKey.Insert && (c.Typing || name.Contains("filter", StringComparison.Ordinal))) continue;
                var here = state.Overlay is null && state.Screen == Kiln.Screen.Main ? c : c with { Surface = KeySurface.Buffers };
                if (here.VimReads(chord) || (here.Surface == KeySurface.Window && !command.Hears(chord, here))) continue;

                var expected = Press(state, other, neutral);
                if (expected == nothing[name]) continue;
                var actual = Press(state, with, chord);
                tried++;
                if (actual != expected) Assert.Fail($"{name}: {KeyText.Setting(chord)} for {command}\n{string.Join("\n", expected.Split('\n').Zip(actual.Split('\n')).Where(p => p.First != p.Second).Select(p => $"expected {p.First}\nactual   {p.Second}"))}");
            }
        }
        Assert.True(tried > 200, $"only {tried} were tried");

        static string Press(KilnModel state, KeyOverrides keys, KeyChord chord)
        {
            var m = state with { StoredSettings = state.StoredSettings with { Keys = keys } };
            var (after, cmd) = m.Update(chord.Press());
            // The list of keys says which there are, and so do some notices, after their first word.
            var model = (KilnModel)after;
            return model.Notice?.StartsWith("Every command", StringComparison.Ordinal) == true ? "listed" : WindowStates.Digest(model with { Notice = model.Notice?.Split(' ')[0] }, cmd);
        }
    }
}
