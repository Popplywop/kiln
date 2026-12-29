using ConsoleForge.Core;

using Kiln.Keys;
using Kiln.Settings;

namespace Kiln.Tests.Keymap;

/// <summary>The <c>keys</c> of the settings: what they change, what is refused, and who wins.</summary>
public sealed class KeySettingsTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("kiln-keys-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    internal static KilnSettings Settings(string keys) => new() { Keys = KeyOverrides.Parse(keys) };

    private static KeyTable Table(string keys) => Settings(keys).Keys.Table;

    private static SettingsProblem Problem(string keys, bool vim = false) => Assert.Single(KeySettings.Problems(Settings(keys) with { Vim = vim }));

    private static KeyMsg Press(string key)
    {
        Assert.True(KeyText.TryParse(key, out var chord, out var error), error);
        return chord.Press();
    }

    private static string InUse(KeyTable table, string command) => string.Join(", ", table.InUse(KeyCommands.Find(command)!).Select(KeyText.Setting));

    private static readonly KeyContext Editor = new(Pane.Editor, false, true, true, CanUndo: true, CanRedo: true);
    private static readonly KeyContext Grid = new(Pane.Results, false, false, true, OnGrid: true);

    // ── What a value does ────────────────────────────────────────────────────

    [Theory]
    [InlineData("""{ "run.script": "f13" }""", "f13")]
    [InlineData("""{ "run.script": ["f13", "ctrl+g"] }""", "f13, ctrl+g")]
    [InlineData("""{ "run.script": "F13/ctrl+g" }""", "f13, ctrl+g")]
    [InlineData("""{ "run.script": ["f13", "F13", " f13 "] }""", "f13")]
    [InlineData("""{ "run.script": [] }""", "")]
    [InlineData("""{ "run.script": "" }""", "")]
    [InlineData("""{ "run.script": [""] }""", "")]
    [InlineData("""{ "run.script": null }""", "")]
    [InlineData("""{ "run.script": "f13", "run.script": "f14" }""", "f14")]
    [InlineData("""{ }""", "f5, ctrl+e")]
    [InlineData("null", "f5, ctrl+e")]
    public void A_value_replaces_the_default_keys(string json, string expected)
    {
        var settings = Settings(json);
        Assert.Empty(KeySettings.Problems(settings));
        Assert.Equal(expected, InUse(settings.Keys.Table, "run.script"));
        Assert.Equal("f8, ctrl+enter", InUse(settings.Keys.Table, "run.statement"));

        var map = KilnKeys.For(Editor, settings.Keys.Table);
        foreach (var key in new[] { "f5", "ctrl+e", "f13", "f14", "ctrl+g" })
            Assert.Equal(expected.Split(", ").Contains(key), map.Handle(Press(key)) is RunScriptMsg);
    }

    // For every command: a key nothing else has does it wherever its keys do, its old ones do not, and nothing else changes.
    [Fact]
    public void Any_command_can_be_moved_without_touching_another()
    {
        var presses = KeyCommands.All.SelectMany(c => c.Defaults).Select(d => d.Chord).Distinct().Select(c => c.Press()).ToList();
        var f19 = Press("f19");
        var turn = 0;
        // Many states differ only in what no key depends on: one of each is enough.
        var states = KeyContexts.All.DistinctBy(c => string.Join(' ', KeyCommands.All.Select(k => k.HasKeysIn(c))) + string.Join(' ', Does(KeyTable.Default, c))).ToList();
        var before = states.Select(c => Does(KeyTable.Default, c)).ToList();
        foreach (var command in KeyCommands.All)
        {
            var settings = Settings($$"""{ "{{command.Name}}": "f19" }""");
            Assert.All(KeySettings.Problems(settings), p => Assert.True(command.Name == "palette.open" && p.IsWarning, p.Message));
            var table = settings.Keys.Table;
            turn++;
            // All its own keys, and some of the others, another few for each command.
            var looked = Enumerable.Range(0, presses.Count).Where(p => (p + turn) % 8 == 0 || command.Defaults.Any(d => d.Matches(presses[p]))).ToList();
            for (var i = 0; i < states.Count; i++)
            {
                var c = states[i];
                Assert.Equal(command.HasKeysIn(c) ? command.Name : null, table.Find(f19, c)?.Name);
                var after = Does(table, c, looked);
                foreach (var p in looked)
                {
                    // Where the command had the key, the next one that wants it may have it now (Ctrl+C copies when it no longer cancels).
                    if (before[i][p] == command.Name) Assert.NotEqual(command.Name, after[p]);
                    else if (before[i][p] != after[p]) Assert.Fail($"{command} moved: {presses[p]} was {before[i][p]} and is {after[p]} in {c}");
                }
            }
        }

        List<string?> Does(KeyTable table, KeyContext c, List<int>? only = null) => [.. presses.Select((p, i) => only is null || only.Contains(i) ? table.Find(p, c)?.Name : null)];
    }

    // The window asks the map and the dialogs ask Find: they have to say the same.
    [Theory]
    [InlineData("{}")]
    [InlineData("""{ "run.script": "f9", "debug.stepOver": "f5", "grid.sort": "f10", "edit.copy": "ctrl+p", "results.nextSet": ["n", "alt+n"], "palette.open": [], "buffer.close": "ctrl+u", "pane.next": "alt+c" }""")]
    public void The_map_and_the_lookup_agree(string json)
    {
        var table = Table(json);
        var presses = KeyCommands.All.SelectMany(c => table.KeysOf(c)).Select(d => d.Chord).Append(new KeyChord(ConsoleKey.F1)).Distinct().Select(c => c.Press()).ToList();
        foreach (var c in KeyContexts.All.Where(c => c.Surface == KeySurface.Window))
        {
            var map = table.Map(c);
            foreach (var press in presses)
            {
                if (press.Key == ConsoleKey.F1 && table.KeepsF1(c)) { Assert.IsType<OpenPaletteMsg>(map.Handle(press)); continue; }
                Assert.Equal(table.Find(press, c)?.Message(press), map.Handle(press));
            }
        }
    }

    [Fact]
    public void A_letter_of_a_pane_is_only_that_letter()
    {
        var map = KilnKeys.For(Grid, Table("""{ "grid.sort": "Y", "grid.copyRowWithHeaders": "o" }"""));
        Assert.IsType<SortGridMsg>(map.Handle(Press("Y")));
        Assert.IsType<CopyCellMsg>(map.Handle(Press("y")));
        Assert.IsType<CopyRowMsg>(map.Handle(Press("o")));
        Assert.Null(map.Handle(Press("s")));
    }

    [Fact]
    public void A_letter_of_a_command_that_also_works_in_the_editor_stays_in_its_pane()
    {
        var settings = Settings("""{ "results.nextSet": ["n", "alt+shift+n"], "debug.addWatch": ["w", "f12"] }""");
        Assert.All(KeySettings.Problems(settings), p => Assert.Contains("F12", p.Message));
        var table = settings.Keys.Table;
        Assert.Null(KilnKeys.For(Editor, table).Handle(Press("n")));
        Assert.IsType<MoveResultSetMsg>(KilnKeys.For(Editor, table).Handle(Press("alt+shift+n")));
        Assert.IsType<MoveResultSetMsg>(KilnKeys.For(Grid, table).Handle(Press("n")));
        Assert.Null(KilnKeys.For(Grid, table).Handle(Press("w")));
        Assert.IsType<Kiln.Debugging.AddWatchMsg>(KilnKeys.For(Grid with { OnGrid = false, OnWatch = true }, table).Handle(Press("w")));
    }

    [Theory]
    [InlineData("ctrl+space")]
    [InlineData("ctrl+/")]
    public void A_key_that_has_no_code_works_with_what_terminals_send_for_it(string key)
    {
        var map = KilnKeys.For(Editor, Table($$"""{ "run.script": "{{key}}" }"""));
        // NUL reads as Ctrl+2 and 0x1F as Ctrl+7.
        Assert.IsType<RunScriptMsg>(map.Handle(Press(key == "ctrl+space" ? "ctrl+2" : "ctrl+7")));
        Assert.IsType<RunScriptMsg>(map.Handle(Press(key)));
    }

    // ── What is refused ──────────────────────────────────────────────────────

    [Fact]
    public void An_unknown_command_is_ignored_and_the_nearest_named()
    {
        var problem = Problem("""{ "run.scirpt": "f13", "file.save": "f14" }""");
        Assert.Equal(["keys", "run.scirpt"], problem.Path);
        Assert.False(problem.IsWarning);
        Assert.Contains("did you mean \"run.script\"?", problem.Message);
        Assert.Equal("f14", InUse(Table("""{ "run.scirpt": "f13", "file.save": "f14" }"""), "file.save"));

        Assert.DoesNotContain("did you mean", Problem("""{ "qwertyuiop": "f13" }""").Message);
    }

    [Theory]
    [InlineData("\"f55\"", "is not a key")]
    [InlineData("\"ctrl+entr\"", "did you mean \"ctrl+enter\"?")]
    [InlineData("\"e\"", "needed for typing")]
    [InlineData("\"E\"", "needed for typing")]
    [InlineData("\"7\"", "needed for typing")]
    [InlineData("\";\"", "needed for typing")]
    [InlineData("\"enter\"", "needed for typing")]
    [InlineData("\"shift+enter\"", "needed for typing")]
    [InlineData("\"tab\"", "needed for typing")]
    [InlineData("\"shift+tab\"", "needed for typing")]
    [InlineData("\"space\"", "needed for typing")]
    [InlineData("\"backspace\"", "needed for typing")]
    [InlineData("\"delete\"", "needed for typing")]
    [InlineData("\"up\"", "moves the cursor")]
    [InlineData("\"shift+home\"", "moves the cursor")]
    [InlineData("\"esc\"", "closes and cancels")]
    [InlineData("5", "a string or a list of strings")]
    [InlineData("true", "a string or a list of strings")]
    [InlineData("{}", "a string or a list of strings")]
    [InlineData("[5]", "keys are strings")]
    public void A_key_that_cannot_be_used_leaves_the_command_its_own(string value, string message)
    {
        var problem = Problem($$"""{ "run.script": {{value}} }""");
        Assert.Equal(["keys", "run.script"], problem.Path);
        Assert.False(problem.IsWarning);
        Assert.Contains(message, problem.Message);
        Assert.Equal("f5, ctrl+e", InUse(Table($$"""{ "run.script": {{value}} }"""), "run.script"));
    }

    [Fact]
    public void The_usable_keys_of_a_list_are_used()
    {
        const string Json = """{ "run.script": ["f13", "e", 5, "f99"] }""";
        Assert.Equal("f13", InUse(Table(Json), "run.script"));
        Assert.Equal(3, KeySettings.Problems(Settings(Json)).Count);
        Assert.All(KeySettings.Problems(Settings(Json)), p => Assert.EndsWith("It is ignored.", p.Message));
    }

    // Whatever types, erases or moves in a text field stays its own, for every command that works while one has the keyboard.
    [Fact]
    public void Nothing_that_types_can_be_given_to_a_command_that_works_while_typing()
    {
        string[] typing = ["a", "Z", "1", "/", "space", "enter", "shift+enter", "tab", "shift+tab", "backspace", "delete", "up", "left", "home", "end", "pageUp", "esc", "shift+down"];
        var typed = KeyContexts.All.Where(c => c.Typing && !c.Completing).ToList();
        foreach (var command in KeyCommands.All)
        {
            foreach (var key in typing)
            {
                var table = Table($$"""{ "{{command.Name}}": "{{key}}" }""");
                foreach (var c in typed)
                {
                    var does = table.Find(Press(key), c);
                    // Esc cancels, as it does without any settings.
                    if (does is not null && !does.Defaults.Any(d => d.Matches(Press(key)))) Assert.Fail($"{key} is {does} while typing.");
                }
            }
        }
    }

    [Theory]
    [InlineData("run.cancel", "esc")]
    [InlineData("grid.viewCell", "enter")]
    [InlineData("pane.focusEditor", "tab")]
    [InlineData("history.insert", "tab")]
    [InlineData("activity.back", "backspace")]
    [InlineData("results.previousSet", "[")]
    [InlineData("find.close", "esc")]
    [InlineData("find.replaceOne", "enter")]
    [InlineData("debug.removeWatch", "delete")]
    [InlineData("explorer.refresh", "space")]
    [InlineData("grid.sort", "insert")]
    [InlineData("run.script", "insert")]
    public void A_pane_takes_letters_and_a_default_can_always_be_written(string command, string key)
    {
        var settings = Settings($$"""{ "{{command}}": "{{key}}" }""");
        Assert.DoesNotContain(KeySettings.Problems(settings), p => !p.IsWarning);
        Assert.Contains(key, InUse(settings.Keys.Table, command));
    }

    [Fact]
    public void Keys_that_are_no_object_are_a_problem_and_change_nothing()
    {
        foreach (var json in new[] { "5", "[]", "\"f5\"", "true" })
        {
            var problem = Problem(json);
            Assert.Equal(["keys"], problem.Path);
            Assert.False(Table(json).IsCustom);
        }
    }

    // ── Conflicts ────────────────────────────────────────────────────────────

    [Fact]
    public void A_given_key_is_taken_from_the_command_that_has_it_by_default()
    {
        const string Json = """{ "edit.format": "f8" }""";
        var problem = Problem(Json);
        Assert.True(problem.IsWarning);
        Assert.Equal(["keys", "edit.format"], problem.Path);
        Assert.Contains("F8 is taken from run.statement (run statement)", problem.Message);
        Assert.Contains("still has Ctrl+Enter, and F8 where only it works", problem.Message);

        var table = Table(Json);
        Assert.IsType<FormatMsg>(KilnKeys.For(Editor, table).Handle(Press("f8")));
        // Shift+F8 ran the statement too, by nobody's intention: it goes with the key.
        Assert.Null(KilnKeys.For(Editor, table).Handle(Press("shift+f8")));
        Assert.IsType<RunStatementMsg>(KilnKeys.For(Editor, table).Handle(Press("ctrl+enter")));
        // Formatting is only for the editor, so elsewhere the key is what it was.
        Assert.IsType<RunStatementMsg>(KilnKeys.For(Grid, table).Handle(Press("f8")));
        Assert.Equal("ctrl+enter", Shown(KilnKeys.For(Editor, table), "run statement"));
        Assert.Equal("F8", Shown(KilnKeys.For(Grid, table), "run statement"));
    }

    private static string Shown(KeyMap map, string description) => map.Bindings.Single(b => b.HelpDescription == description).HelpKey;

    [Fact]
    public void A_key_two_commands_were_given_is_the_first_ones_in_the_list()
    {
        foreach (var json in new[] { """{ "file.save": "f13", "run.script": "f13" }""", """{ "run.script": "f13", "file.save": "f13" }""" })
        {
            var problem = Problem(json);
            Assert.True(problem.IsWarning);
            Assert.Equal(["keys", "file.save"], problem.Path);
            Assert.Contains("F13 is also given to run.script", problem.Message);
            var map = KilnKeys.For(Editor, Table(json));
            Assert.IsType<RunScriptMsg>(map.Handle(Press("f13")));
            Assert.Equal("", Shown(map, "save"));
        }
    }

    [Theory]
    // The grid and the explorer never have the keys at once, and F5 continues only while debugging.
    [InlineData("""{ "grid.sort": "j", "explorer.refresh": "j", "activity.refresh": "j" }""")]
    [InlineData("""{ "run.script": "f13", "debug.continue": "f13" }""", "run.script")]
    [InlineData("""{ "find.toggleWholeWord": "alt+c", "find.toggleMatchCase": "alt+w" }""")]
    // Written as they are, the defaults still share what they share.
    [InlineData("""{ "run.cancel": ["esc", "ctrl+c"], "edit.copy": "ctrl+c" }""")]
    [InlineData("""{ "debug.continue": "f5", "run.script": "f5" }""")]
    public void Only_commands_that_work_together_conflict(string json, string? loser = null)
    {
        var problems = KeySettings.Problems(Settings(json));
        if (loser is null) Assert.Empty(problems);
        else Assert.Equal(loser, Assert.Single(problems).Path[1]);
    }

    [Fact]
    public void Writing_out_the_defaults_changes_nothing()
    {
        var all = string.Join(", ", KeyCommands.All.Select(c => $"\"{c.Name}\": [{string.Join(", ", KeyTable.Default.InUse(c).Select(k => System.Text.Json.JsonSerializer.Serialize(KeyText.Setting(k))))}]"));
        var settings = Settings("{" + all + "}");
        Assert.DoesNotContain(KeySettings.Problems(settings), p => !p.Message.Contains("Kitty", StringComparison.Ordinal));
        foreach (var c in KeyContexts.All.Where(c => c.Surface == KeySurface.Window))
        {
            var (before, after) = (KilnKeys.For(c), KilnKeys.For(c, settings.Keys.Table));
            foreach (var command in KeyCommands.All)
                foreach (var key in command.Defaults) Assert.Equal(before.Handle(key.Chord.Press()), after.Handle(key.Chord.Press()));
        }
    }

    // ── The palette ──────────────────────────────────────────────────────────

    [Theory]
    [InlineData("""{ "palette.open": [] }""", "F1")]
    [InlineData("""{ "palette.open": "ctrl+shift+p" }""", "ctrl+shift+p/F1")]
    [InlineData("""{ "palette.open": [], "run.script": "f1" }""", "F1")]
    [InlineData("""{ "run.script": "f1", "file.save": "ctrl+p" }""", "F1")]
    public void The_palette_always_has_a_key(string json, string label)
    {
        var settings = Settings(json);
        Assert.Contains(KeySettings.Problems(settings), p => p.IsWarning && p.Path[1] == "palette.open" && p.Message.Contains("F1", StringComparison.Ordinal));
        foreach (var c in KeyContexts.All.Where(c => c.Surface == KeySurface.Window))
        {
            var map = KilnKeys.For(c, settings.Keys.Table);
            Assert.IsType<OpenPaletteMsg>(map.Handle(Press("f1")));
            Assert.Equal(label, Shown(map, "commands"));
        }
    }

    [Fact]
    public void F1_can_be_given_away_while_the_palette_has_another_key()
    {
        var table = Table("""{ "run.script": "f1" }""");
        Assert.IsType<RunScriptMsg>(KilnKeys.For(Editor, table).Handle(Press("f1")));
        Assert.IsType<OpenPaletteMsg>(KilnKeys.For(Editor, table).Handle(Press("ctrl+p")));
        Assert.IsType<RunScriptMsg>(KilnKeys.For(Editor, Table("""{ "run.script": "f1", "palette.open": "f13" }""")).Handle(Press("f1")));
    }

    [Theory]
    [InlineData("shift+f1")]
    [InlineData("ctrl+f1")]
    [InlineData("alt+f1")]
    public void Only_F1_itself_is_kept_for_the_palette(string key)
    {
        var settings = Settings($$"""{ "palette.open": "ctrl+shift+p", "run.script": "{{key}}" }""");
        Assert.IsType<RunScriptMsg>(KilnKeys.For(Editor, settings.Keys.Table).Handle(Press(key)));
        Assert.IsType<OpenPaletteMsg>(KilnKeys.For(Editor, settings.Keys.Table).Handle(Press("f1")));
        Assert.Equal(key, InUse(settings.Keys.Table, "run.script"));
        Assert.DoesNotContain(KeySettings.Problems(settings), p => p.Path[1] == "run.script");
    }

    [Fact]
    public void A_command_that_does_not_get_F1_is_told_so_and_is_not_listed_with_it()
    {
        var settings = Settings("""{ "palette.open": [], "run.script": "f1", "connection.switchDatabase": ["ctrl+p", "f1"] }""");
        var messages = KeySettings.Problems(settings).Select(p => $"{p.Path[1]}: {p.Message}").ToList();
        Assert.Contains("run.script: F1 stays with palette.open, which would have no key without it; run.script now has no key.", messages);
        Assert.Contains("connection.switchDatabase: F1 stays with palette.open, which would have no key without it; connection.switchDatabase still has Ctrl+P.", messages);
        Assert.DoesNotContain(messages, m => m.Contains("F1 is", StringComparison.Ordinal));
        Assert.Equal(("", "ctrl+p", "f1"), (InUse(settings.Keys.Table, "run.script"), InUse(settings.Keys.Table, "connection.switchDatabase"), InUse(settings.Keys.Table, "palette.open")));

        // Ctrl+P was all that was taken from the palette, which says nothing of F1 twice.
        var one = KeySettings.Problems(Settings("""{ "connection.switchDatabase": "ctrl+p" }"""));
        Assert.Contains("Ctrl+P is taken from palette.open", Assert.Single(one).Message);
    }

    [Fact]
    public void F1_opens_the_palette_where_vim_has_its_key()
    {
        var settings = Settings("""{ "palette.open": "ctrl+f", "find.open": "f1" }""") with { Vim = true };
        var problems = KeySettings.Problems(settings);
        Assert.Contains(problems, p => p.Path[1] == "palette.open" && p.Message.Contains("F1 opens the list of commands there", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.Path[1] == "find.open" && p.Message.Contains("F1 stays with palette.open", StringComparison.Ordinal));
        Assert.DoesNotContain(KeySettings.Problems(settings with { Vim = false }), p => p.Message.Contains("F1", StringComparison.Ordinal));
        var table = settings.Keys.Table;
        Assert.IsType<OpenPaletteMsg>(KilnKeys.For(Editor with { Vim = VimMode.Normal }, table).Handle(Press("f1")));
        Assert.IsType<FindMsg>(KilnKeys.For(Editor with { Vim = VimMode.Insert, VimBusy = true }, table).Handle(Press("f1")));
        Assert.Contains(new KeyChord(ConsoleKey.F1), table.InUse(KeyCommands.Commands, vim: true));
        Assert.DoesNotContain(new KeyChord(ConsoleKey.F1), table.InUse(KeyCommands.Commands));
    }

    // Select all is not there with Vim, so what it was given is the next command's, which then takes it from another.
    [Fact]
    public void What_clashes_with_vim_on_is_worked_out_with_vim_on()
    {
        var settings = Settings("""{ "edit.selectAll": "alt+6", "edit.insertSnippet": "alt+6" }""");
        Assert.Contains(KeySettings.Problems(settings), p => p.Path[1] == "edit.insertSnippet" && p.Message.StartsWith("Alt+6 is also given to edit.selectAll", StringComparison.Ordinal));
        Assert.Contains(KeySettings.Problems(settings with { Vim = true }), p => p.Path[1] == "edit.insertSnippet" && p.Message.StartsWith("Alt+6 is taken from buffer.goTo6", StringComparison.Ordinal));
        Assert.DoesNotContain(KeySettings.Problems(settings with { Vim = true }), p => p.Message.Contains("edit.selectAll", StringComparison.Ordinal));
    }

    // Most terminals send the same for Ctrl+/ and Ctrl+7, and for Ctrl+Space and Ctrl+2: whichever is written first.
    [Theory]
    [InlineData("""{ "run.script": "ctrl+/", "file.save": "ctrl+7" }""", "Ctrl+7 is also given to run.script")]
    [InlineData("""{ "run.script": "ctrl+7", "file.save": "ctrl+/" }""", "Ctrl+/ is also given to run.script, as Ctrl+7")]
    [InlineData("""{ "run.script": "ctrl+space", "file.save": "ctrl+2" }""", "Ctrl+2 is also given to run.script")]
    [InlineData("""{ "run.script": "ctrl+2", "file.save": "ctrl+space" }""", "Ctrl+Space is also given to run.script, as Ctrl+2")]
    [InlineData("""{ "run.script": "ctrl+2" }""", "Ctrl+Space is taken from edit.complete (complete) in the many terminals that send the same for it as for Ctrl+2")]
    public void Keys_that_terminals_send_alike_clash_whichever_way_round(string json, string message) =>
        Assert.Contains(KeySettings.Problems(Settings(json)), p => p.IsWarning && p.Message.StartsWith(message, StringComparison.Ordinal));

    [Fact]
    public void A_command_can_have_any_number_of_keys()
    {
        var many = Enumerable.Range(0, 26).Select(i => $"alt+shift+{(char)('a' + i)}").Concat(Enumerable.Range(1, 12).Select(i => $"ctrl+alt+f{i}")).ToList();
        var table = Table($$"""{ "run.script": [{{string.Join(",", many.Select(k => $"\"{k}\""))}}] }""");
        var map = KilnKeys.For(Editor, table);
        Assert.All(many, k => Assert.IsType<RunScriptMsg>(map.Handle(Press(k))));
        Assert.Equal(many.Count, table.InUse(KeyCommands.Run).Count);
        Assert.EndsWith("/ctrl+alt+F12", Shown(map, "run script or selection"));
    }

    // ── Terminals and Vim ────────────────────────────────────────────────────

    [Theory]
    [InlineData("ctrl+i", "Tab")]
    [InlineData("ctrl+shift+g", "Ctrl+G")]
    [InlineData("shift+enter", null)]
    [InlineData("ctrl+g", null)]
    public void A_key_few_terminals_send_is_used_with_a_warning(string key, string? arrivesAs)
    {
        if (key == "shift+enter") key = "alt+enter";
        var problems = KeySettings.Problems(Settings($$"""{ "file.save": "{{key}}" }"""));
        if (arrivesAs is null) { Assert.Empty(problems); return; }
        var problem = Assert.Single(problems);
        Assert.True(problem.IsWarning);
        Assert.Contains($"reaches Kiln as {arrivesAs} ", problem.Message);
        Assert.IsType<SaveMsg>(KilnKeys.For(Editor, Table($$"""{ "file.save": "{{key}}" }""")).Handle(Press(key)));
    }

    [Theory]
    [InlineData("ctrl+left", "moves the cursor")]
    [InlineData("ctrl+shift+home", "moves the cursor")]
    [InlineData("ctrl+k", "erases text")]
    [InlineData("alt+backspace", "erases text")]
    [InlineData("alt+delete", "erases text")]
    [InlineData("ctrl+delete", "erases text")]
    public void A_key_the_editor_moves_or_erases_with_is_used_with_a_warning(string key, string what)
    {
        var problem = Assert.Single(KeySettings.Problems(Settings($$"""{ "file.save": "{{key}}" }""")), p => p.Path[1] == "file.save" && p.Message.Contains("in the editor", StringComparison.Ordinal));
        Assert.True(problem.IsWarning);
        Assert.Contains($"no longer {what}", problem.Message);
        Assert.IsType<SaveMsg>(KilnKeys.For(Editor, Table($$"""{ "file.save": "{{key}}" }""")).Handle(Press(key)));
        Assert.DoesNotContain(KeySettings.Problems(Settings($$"""{ "explorer.refresh": "{{key}}" }""")), p => p.Message.Contains("in the editor", StringComparison.Ordinal));
    }

    // Alt with a key that moves the cursor is only that key to the editor: nobody misses it.
    [Theory]
    [InlineData("alt+home")]
    [InlineData("alt+q")]
    [InlineData("ctrl+g")]
    public void A_key_the_editor_has_no_use_of_its_own_for_is_no_loss(string key) => Assert.Empty(KeySettings.Problems(Settings($$"""{ "file.save": "{{key}}" }""")));

    [Theory]
    [InlineData("explorer.refresh", "enter", "Enter no longer opens and closes what the cursor is on in the explorer;")]
    [InlineData("explorer.selectTop", "shift+space", "Shift+Space no longer opens and closes what the cursor is on in the explorer;")]
    [InlineData("plan.scriptMissingIndex", "space", "Space no longer opens and closes what the cursor is on in the plan;")]
    [InlineData("pane.focusEditor", "enter", "Enter no longer opens and closes what the cursor is on in the explorer, the plan and the references;")]
    [InlineData("grid.sort", "space", null)]
    [InlineData("explorer.refresh", "alt+enter", null)]
    public void Taking_the_trees_enter_or_space_is_used_with_a_warning(string command, string key, string? message)
    {
        var problems = KeySettings.Problems(Settings($$"""{ "{{command}}": "{{key}}" }""")).Where(p => p.Message.Contains("no longer", StringComparison.Ordinal)).ToList();
        if (message is null) { Assert.Empty(problems); return; }
        Assert.StartsWith(message, Assert.Single(problems).Message);
        Assert.All(problems, p => Assert.True(p.IsWarning));
    }

    [Fact]
    public void Ctrl_C_always_leaves_the_connect_screen()
    {
        Assert.Contains("\"ctrl+c\" leaves the connect screen. connection.new keeps n.", Problem("""{ "connection.new": "ctrl+c" }""").Message);
        Assert.DoesNotContain(KeySettings.Problems(Settings("""{ "app.quit": "ctrl+c" }""")), p => !p.IsWarning);
    }

    // A dialog in front of the editor has the keyboard, and Vim nothing to read there.
    [Fact]
    public void Vims_keys_are_free_in_every_dialog()
    {
        foreach (var command in KeyCommands.All.Where(c => c.Elsewhere is not null))
        {
            foreach (var key in new[] { "ctrl+r", "ctrl+d", "ctrl+e", "ctrl+y", "ctrl+u", "ctrl+f", "ctrl+b" })
            {
                var table = Table($$"""{ "{{command.Name}}": "{{key}}" }""");
                foreach (var c in KeyContexts.All.Where(c => c.Surface != KeySurface.Window && command.HasKeysIn(c))) Assert.Same(command, table.Find(Press(key), c));
            }
        }
        Assert.Contains(KeyContexts.All, c => c is { Surface: KeySurface.Activity, Focus: Pane.Editor, Vim: VimMode.Normal });
        Assert.Empty(KeySettings.Problems(Settings("""{ "activity.refresh": "ctrl+r" }""") with { Vim = true }));
    }

    [Fact]
    public void Vim_keeps_its_keys_where_it_reads_them()
    {
        const string Json = """{ "file.save": "ctrl+d" }""";
        Assert.DoesNotContain(KeySettings.Problems(Settings(Json)), p => p.Message.Contains("Vim", StringComparison.Ordinal));
        Assert.Contains(KeySettings.Problems(Settings(Json) with { Vim = true }), p => p.IsWarning && p.Message.Contains("one of Vim's keys", StringComparison.Ordinal) && p.Path[1] == "file.save");
        var table = Table(Json);
        Assert.Null(KilnKeys.For(Editor with { Vim = VimMode.Normal }, table).Handle(Press("ctrl+d")));
        Assert.IsType<SaveMsg>(KilnKeys.For(Editor with { Vim = VimMode.Insert, VimBusy = true }, table).Handle(Press("ctrl+d")));
        Assert.IsType<SaveMsg>(KilnKeys.For(Editor, table).Handle(Press("ctrl+d")));
    }

    // ── The file ─────────────────────────────────────────────────────────────

    [Fact]
    public void Another_setting_saved_keeps_the_keys_as_they_were_written()
    {
        var store = new SettingsStore(Path.Combine(_dir, "settings.json"));
        File.WriteAllText(store.Path, """{ "vim": true, "keys": { "run.script": ["f13", 5], "run.scirpt": "x", "app.quit": null } }""");
        var loaded = store.Load(out var problem);
        Assert.Contains("line 1: 5 is not a key", problem, StringComparison.Ordinal);
        Assert.Equal("f13", InUse(loaded.Keys.Table, "run.script"));
        Assert.Equal("", InUse(loaded.Keys.Table, "app.quit"));

        store.Save(loaded with { Vim = false });
        var again = store.Load(out _);
        Assert.False(again.Vim);
        Assert.Contains("\"run.scirpt\": \"x\"", File.ReadAllText(store.Path));
        Assert.Equal(KeySettings.Problems(loaded), KeySettings.Problems(again), (a, b) => a.Message == b.Message && a.Path.SequenceEqual(b.Path));
    }

    [Theory]
    [InlineData("""{ "vim": true, "keys": null }""", null)]
    [InlineData("""{ "vim": true, "keys": 5 }""", "\"keys\" is an object")]
    [InlineData("""{ "vim": true, "keys": { "run.script": { "a": [] } } }""", "run.script")]
    public void Nothing_in_keys_costs_the_rest_of_the_file(string json, string? reported)
    {
        var store = new SettingsStore(Path.Combine(_dir, "settings.json"));
        File.WriteAllText(store.Path, json);
        var loaded = store.Load(out var problem);
        if (reported is null) Assert.Null(problem);
        else Assert.Contains(reported, problem, StringComparison.Ordinal);
        Assert.True(loaded.Vim);
        Assert.Equal("f5, ctrl+e", InUse(loaded.Keys.Table, "run.script"));
    }

    [Fact]
    public void Comments_and_trailing_commas_do_no_harm_where_the_file_may_have_them()
    {
        var options = new System.Text.Json.JsonSerializerOptions { ReadCommentHandling = System.Text.Json.JsonCommentHandling.Skip, AllowTrailingCommas = true };
        var keys = System.Text.Json.JsonSerializer.Deserialize<KeyOverrides>("""{ /* mine */ "run.script": ["f13", /* or */ "f14",], } // end""", options)!;
        Assert.Empty(keys.Problems(vim: false));
        Assert.Equal("f13, f14", InUse(keys.Table, "run.script"));
    }

    [Fact]
    public void The_keys_are_worked_out_once_however_often_the_settings_are_copied()
    {
        var settings = Settings("""{ "run.script": "f13" }""");
        Assert.Same(settings.Keys.Table, (settings with { Vim = true, MaxRows = 5 }).Keys.Table);
        Assert.Equal(settings, Settings("""{ "run.script": "f13" }""") with { Snippets = settings.Snippets });
    }

    [Fact]
    public void The_list_has_every_command_the_keys_in_use_and_what_is_wrong()
    {
        var text = KeyList.Text(Settings("""{ "run.script": "f13", "run.scirpt": "f5", "app.quit": [] }"""), "/x/settings.json");
        Assert.All(KeyCommands.All, c => Assert.Contains($" {c.Name} ", text));
        Assert.Matches("(?m)^\\* run\\.script +f13 +run script or selection$", text);
        Assert.Matches("(?m)^\\* app\\.quit +quit$", text);
        Assert.Matches("(?m)^  file\\.save +ctrl\\+s +save$", text);
        Assert.Contains("run.scirpt: There is no command", text);
        Assert.Contains("/x/settings.json", text);
        Assert.DoesNotContain("To look at", KeyList.Text(new KilnSettings(), "x"));

        // With Vim on, a key it always reads is not the command's, and undo is Vim's own.
        var vim = KeyList.Text(Settings("""{ "file.save": "ctrl+u" }""") with { Vim = true }, "x");
        Assert.Matches("(?m)^  edit\\.undo +undo$", vim);
        Assert.Contains("Ctrl+U is one of Vim's keys", vim);
    }
}
