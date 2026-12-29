using System.Reflection;
using System.Text.RegularExpressions;

using ConsoleForge.Core;

using Kiln.Explorer;
using Kiln.Keys;
using Kiln.Settings;

namespace Kiln.Tests.Keymap;

/// <summary>The list of commands, its documentation, and the states conflicts are worked out from.</summary>
public partial class KeyCommandsTests
{
    [Fact]
    public void Names_are_an_area_and_a_verb_and_no_two_are_the_same()
    {
        Assert.All(KeyCommands.All, c => Assert.Matches("^[a-z][a-zA-Z]*\\.[a-z][a-zA-Z]*[0-9]?$", c.Name));
        Assert.Equal(KeyCommands.All.Count, KeyCommands.All.Select(c => c.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Equal(KeyList.Areas.Select(a => a.Area).Order(StringComparer.Ordinal), KeyCommands.All.Select(c => c.Area).Distinct().Order(StringComparer.Ordinal));
        Assert.All(KeyCommands.All, c => Assert.False(string.IsNullOrWhiteSpace(c.About)));
    }

    [Fact]
    public void Every_binding_is_a_command()
    {
        var used = KeyCommands.All.Select(c => c.Binding).ToHashSet(ReferenceEqualityComparer.Instance);
        var bindings = typeof(KilnKeys).GetFields(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic).Where(f => f.FieldType == typeof(KeyBinding)).ToList();
        Assert.True(bindings.Count > 80);
        Assert.All(bindings, f => Assert.True(used.Contains(f.GetValue(null)!), f.Name + " has no name in the settings."));
    }

    [Fact]
    public void Everything_the_palette_offers_is_a_command()
    {
        var described = KeyContexts.All.SelectMany(c => KilnKeys.For(c).Bindings).Select(b => b.HelpDescription).ToHashSet();
        var known = KeyContexts.All.SelectMany(c => KeyCommands.All.Where(k => k.InPalette).Select(k => k.Words?.Invoke(c) ?? k.Binding.HelpDescription)).ToHashSet();
        Assert.Subset(known, described);
        Assert.All(KeyCommands.All.Where(k => k.InPalette && k.Words is null), k => Assert.Contains(k.Binding.HelpDescription, described));
    }

    // A context left out of the list would hide a conflict, so every pair that works together in any state at all has to in one of the list.
    [Fact]
    public void Commands_that_work_together_do_so_in_a_state_that_is_looked_at()
    {
        // With a function key, a letter and Esc, which are heard in different places.
        var chords = new[] { new KeyChord(ConsoleKey.F19), new KeyChord(default, 'j'), new KeyChord(ConsoleKey.Escape) };
        var together = new bool[chords.Length, KeyCommands.All.Count, KeyCommands.All.Count];
        foreach (var c in KeyContexts.All) Look(c, (k, a, b) => together[k, a, b] = true);
        var random = new Random(20261225);
        for (var i = 0; i < 5_000; i++)
        {
            var state = Any(random);
            Look(state, (k, a, b) =>
            {
                if (!together[k, a, b]) Assert.Fail($"{KeyCommands.All[a]} and {KeyCommands.All[b]} with {chords[k]} in {state}");
            });
        }

        void Look(KeyContext c, Action<int, int, int> pair)
        {
            for (var k = 0; k < chords.Length; k++)
            {
                var heard = Enumerable.Range(0, KeyCommands.All.Count).Where(i => KeyCommands.All[i].Hears(chords[k], c)).ToList();
                foreach (var a in heard)
                    foreach (var b in heard) pair(k, a, b);
            }
        }
    }

    // Any state the model can produce (KilnModel.KeyContext): what depends on something else only with it.
    private static KeyContext Any(Random random)
    {
        bool Maybe() => random.Next(2) == 0;
        var focus = (Pane)random.Next(3);
        var tab = random.Next(7);
        VimMode? vim = random.Next(3) == 0 ? null : (VimMode)random.Next(6);
        var finding = focus == Pane.Editor && Maybe();
        var errors = Maybe();
        var surface = Maybe() ? KeySurface.Window : (KeySurface)random.Next(8);
        return new KeyContext(focus, Maybe(), Maybe(), Maybe(), Maybe(), Maybe(), finding, Maybe(), vim, vim is not null && (vim != VimMode.Normal || Maybe()),
            focus == Pane.Explorer || Maybe(), Maybe() ? null : (ExplorerKind)random.Next(Enum.GetValues<ExplorerKind>().Length), focus == Pane.Explorer && Maybe(),
            tab == 1 || Maybe(), tab == 1, Maybe(), Maybe(), !finding && focus == Pane.Editor && Maybe(), Maybe(), errors, errors && focus == Pane.Results && tab == 2, tab == 0 && Maybe(), tab == 0,
            Maybe(), Maybe(), Maybe(), Maybe(), Maybe(), tab == 4, tab == 5, tab == 6, tab == 6 && Maybe(), Maybe(), surface);
    }

    // ── The documentation ────────────────────────────────────────────────────

    [GeneratedRegex("^\\| (?<keys>.*?) ?\\| .+ \\| (?<names>`[a-z][a-zA-Z]*\\.[a-zA-Z]+[0-9]?`( to `[^`]+`)?) \\|$", RegexOptions.Multiline)]
    private static partial Regex Row();

    private static string Docs(string file, [System.Runtime.CompilerServices.CallerFilePath] string path = "") =>
        File.ReadAllText(Path.Combine(Path.GetDirectoryName(path)!, "..", "..", "..", "docs", file)).ReplaceLineEndings("\n");

    [Fact]
    public void The_documentation_has_every_command_with_its_default_keys()
    {
        var documented = new Dictionary<string, string>();
        foreach (Match row in Row().Matches(Docs("keys.md")))
        {
            var keys = row.Groups["keys"].Value.Replace("`", "", StringComparison.Ordinal);
            var name = row.Groups["names"].Value;
            if (name == "`buffer.goTo1` to `buffer.goTo9`")
            {
                Assert.Equal("Alt+1 to Alt+9", keys);
                for (var i = 1; i <= 9; i++) documented.Add("buffer.goTo" + i, "Alt+" + i);
            }
            else
            {
                documented.Add(name.Trim('`'), keys);
            }
        }

        Assert.Equal(KeyCommands.All.Select(c => c.Name).Order(StringComparer.Ordinal), documented.Keys.Order(StringComparer.Ordinal));
        Assert.All(KeyCommands.All, c =>
        {
            var written = documented[c.Name].Length == 0 ? [] : KeyText.ParseList(documented[c.Name]);
            Assert.Equal(KeyTable.Default.InUse(c).Select(KeyText.Setting), written!.Select(KeyText.Setting));
        });
    }

    [Fact]
    public void The_example_in_the_documentation_has_nothing_wrong_in_it_but_a_key_few_terminals_send()
    {
        var json = Docs("keys.md").Split("```json\n")[1].Split("```")[0];
        using var document = System.Text.Json.JsonDocument.Parse(json);
        var problems = KeySettings.Problems(new KilnSettings { Keys = KeyOverrides.Of(document.RootElement.GetProperty("keys")) });
        Assert.All(problems, p => Assert.True(p.IsWarning, p.Message));
        Assert.Contains("\"keys\": {}", Docs("settings.md"));
    }
}
