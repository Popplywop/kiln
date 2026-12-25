using System.Collections.Immutable;
using System.Text.RegularExpressions;

using ConsoleForge.Core;

using Kiln.Activity;
using Kiln.Connection;
using Kiln.Data.Activity;
using Kiln.Data.Connections;
using Kiln.Data.Debugging;
using Kiln.Data.Execution;
using Kiln.Debugging;
using Kiln.Editor;
using Kiln.History;
using Kiln.Keys;
using Kiln.Results;
using Kiln.Settings;
using Kiln.Tests.Explorer;
using Kiln.Tests.Extras;
using Kiln.Tests.Plans;
using Kiln.Tests.Views;

using static Kiln.Tests.Buffers.BufferTests;
using static Kiln.Tests.Connections.BufferConnectionTests;
using static Kiln.Tests.Connections.ChangeConnectionTests;

namespace Kiln.Tests.Keymap;

/// <summary>Changed keys in the whole model: in every pane and dialog, with Vim, while running and debugging, and in what the screen says.</summary>
public partial class RemappedKeysTests
{
    private static KilnModel With(KilnModel m, string keys) => m with { StoredSettings = m.StoredSettings with { Keys = KeyOverrides.Parse(keys) } };

    private static KilnModel Press(KilnModel m, params string[] keys)
    {
        foreach (var key in keys)
        {
            Assert.True(KeyText.TryParse(key, out var chord, out var error), error);
            m = Send(m, chord.Press());
        }
        return m;
    }

    private static string Screen(KilnModel m) => string.Join('\n', TextScreen.Draw(m.View(), m.Width, m.Height));

    private static KilnModel Editing(string text = "SELECT 1;\nSELECT 2;\nSELECT 3;", bool vim = false)
    {
        var m = WithSession(out _);
        return m with
        {
            Editor = EditorState.Open(null, text).WithVim(vim), Opener = new SessionOpener(Local, "local", ConnectionEnvironment.None),
            StoredSettings = new KilnSettings { Autocomplete = false }, Width = 160, Height = 40,
        };
    }

    // ── The editor ───────────────────────────────────────────────────────────

    [Fact]
    public void The_new_key_runs_the_script_and_the_old_one_does_not()
    {
        var m = With(Editing(), """{ "run.script": "f13" }""");
        Assert.NotNull(Press(m, "f13").Run);
        foreach (var old in new[] { "f5", "ctrl+e", "ctrl+f5" })
        {
            var after = Press(m, old);
            Assert.Null(after.Run);
            Assert.Equal(m.Editor.FullText, after.Editor.FullText);
            Assert.Equal(m.Editor.CursorOffset, after.Editor.CursorOffset);
        }
    }

    // The text field has uses of its own for some chords (Ctrl+W deletes a word, Ctrl+Z undoes): taking a key from its command does not bring them out.
    [Theory]
    [InlineData("buffer.close", "ctrl+w")]
    [InlineData("edit.undo", "ctrl+z")]
    [InlineData("connection.switchDatabase", "ctrl+u")]
    [InlineData("edit.selectAll", "ctrl+a")]
    public void A_key_taken_from_its_command_does_nothing_to_the_text(string command, string key)
    {
        var m = Type(With(Editing("select one two"), $$"""{ "{{command}}": "f13" }"""), "x");
        m = m with { Editor = m.Editor.WithCursorAt(12) };
        var after = Press(m, key);
        Assert.Equal((m.Editor.FullText, m.Editor.CursorOffset), (after.Editor.FullText, after.Editor.CursorOffset));
        Assert.Single(after.Buffers);
        // The same in the find bar's field.
        var finding = Type(Press(m, "ctrl+f"), "one two");
        Assert.Equal(finding.Find!.Query.Value, Press(finding, key).Find!.Query.Value);
    }

    [Fact]
    public void Vim_users_get_vims_use_of_a_key_that_was_taken_away()
    {
        var m = With(Editing("select one two", vim: true), """{ "buffer.close": "f13", "run.script": "f14" }""");
        m = Press(m, "A", "ctrl+w");
        Assert.Equal("select one ", m.Editor.FullText);
        Assert.Null(Press(m, "f5").Run);
    }

    [Fact]
    public void A_changed_key_works_in_every_vim_mode_and_vims_own_stay()
    {
        var m = With(Editing(vim: true), """{ "run.script": ["f13", "ctrl+d"], "file.save": "f14", "run.cancel": ["esc", "alt+q"] }""");
        Assert.NotNull(Press(m, "f13").Run);
        Assert.NotNull(Press(m, "i", "f13").Run);
        Assert.NotNull(Press(m, "v", "f13").Run);
        // Ctrl+D is half a page down in Normal mode and nothing in Insert mode.
        Assert.Null(Press(m, "ctrl+d").Run);
        Assert.NotNull(Press(m, "i", "ctrl+d").Run);

        // While a query runs, Esc leaves Insert mode first and cancels then; the other key cancels at once.
        var running = Press(m, "f13", "i");
        var left = Press(running, "esc");
        Assert.Equal((VimMode.Normal, false), (left.Editor.Vim!.Mode, left.Run!.Cancelling));
        Assert.True(Press(left, "esc").Run!.Cancelling);
        Assert.True(Press(running, "alt+q").Run!.Cancelling);
        Assert.False(Press(running, "ctrl+c").Run!.Cancelling);
    }

    [Fact]
    public void Ctrl_C_copies_while_a_query_runs_once_cancelling_has_another_key()
    {
        var m = With(Editing(), """{ "run.cancel": "alt+q" }""");
        m = Press(m, "ctrl+a", "f5");
        Assert.False(Press(m, "ctrl+c").Run!.Cancelling);
        Assert.False(Press(m, "esc").Run!.Cancelling);
        Assert.True(Press(m, "alt+q").Run!.Cancelling);
    }

    [Fact]
    public void The_find_bar_copies_with_the_copy_key_and_leaves_with_a_given_one()
    {
        var m = With(Editing(), """{ "edit.copy": "ctrl+insert", "find.close": "alt+q", "find.toggleMatchCase": "f13" }""");
        m = Press(Type(Press(m, "ctrl+f"), "SEL"), "f13");
        Assert.True(m.Find!.Options.MatchCase);
        var (copied, cmd) = Step(Press(m, "shift+home"), new KeyMsg(ConsoleKey.Insert, null, Ctrl: true));
        Assert.NotNull(cmd);
        Assert.NotNull(copied.Find);
        Assert.Null(Step(Press(m, "shift+home"), new KeyMsg(ConsoleKey.C, '\x03', Ctrl: true)).Cmd);
        Assert.Null(Press(m, "alt+q").Find);
        Assert.Null(Press(m, "esc").Find);
    }

    // ── The panes ────────────────────────────────────────────────────────────

    [Fact]
    public void The_grid_takes_its_new_letters()
    {
        var m = With(Models.WithResults(), """{ "grid.sort": "o", "grid.filter": "f13", "pane.focusEditor": "f14", "results.export": "x" }""");
        m = Press(m, "right", "o");
        Assert.True(m.Results.CurrentSet!.View.SortColumn >= 0);
        Assert.True(Press(m with { Notice = null }, "s").Results.CurrentSet!.View == m.Results.CurrentSet.View);
        Assert.Equal(Pane.Results, Press(m, "tab").Focus);
        Assert.Equal(Pane.Editor, Press(m, "f14").Focus);
        // A letter for a command that works while typing was refused, so export keeps its key.
        Assert.NotNull(Press(m, "alt+e").Overlay);

        var filtering = Press(m, "f13");
        Assert.NotNull(filtering.Results.CurrentSet!.FilterInput);
        // Letters are the filter line's, whatever they do in the grid.
        Assert.Equal("o", Press(filtering, "o").Results.CurrentSet!.FilterInput!.Value);
        Assert.Equal(Pane.Editor, Press(filtering, "f14").Focus);
    }

    [Fact]
    public void The_explorer_takes_its_new_letters()
    {
        var m = With(KilnModelExplorerTests.WithTable(), """{ "explorer.insertName": "N", "explorer.newQuery": "alt+q", "explorer.clearFilter": "backspace" }""");
        Assert.Contains("[Sales].[Order]", Press(m, "N").Editor.FullText.Replace("Sales.[Order]", "[Sales].[Order]", StringComparison.Ordinal));
        Assert.Equal("", Press(m, "i").Editor.FullText);
        // There is no connection to open a query on here, which it says when it is reached.
        Assert.Null(Press(m, "n").Notice);
        Assert.Equal("Not connected to that server.", Press(m, "alt+q").Notice);

        var filtered = Press(m, "/", "o", "enter");
        Assert.Equal("o", filtered.Explorer.FilterText);
        Assert.Equal("o", Press(filtered, "esc").Explorer.FilterText);
        Assert.Equal("", Press(filtered, "backspace").Explorer.FilterText);
        Assert.Equal("", Press(With(filtered, "{}"), "esc").Explorer.FilterText);
    }

    [Fact]
    public void The_plan_tab_takes_its_new_keys()
    {
        var m = With(PlanModelTests.WithEstimatedPlan("missing-index-implicit-convert"), """{ "plan.createMissingIndex": "i", "plan.scrollDown": "j" }""") with { Focus = Pane.Results };
        Assert.Equal(m.Buffers.Count, Press(m, "m").Buffers.Count);
        Assert.Equal(m.Buffers.Count + 1, Press(m, "i").Buffers.Count);
        Assert.IsType<ScrollPlanDetailsMsg>(KilnKeys.For(m.KeyContext, m.KeysInUse).Handle(new KeyMsg(ConsoleKey.J, 'j')));
    }

    // ── Debugging ────────────────────────────────────────────────────────────

    private const string DebugKeys = """{ "debug.start": "f13", "debug.stepOver": "f14", "debug.continue": "f6", "debug.addWatch": ["f15", "+"], "debug.removeWatch": "-", "debug.showWatchRows": "space", "debug.stop": "f16" }""";

    private static WatchValue Table => new("#t", null, "", null)
    {
        Rows = new WatchRows([new(0, "id", "int", 4, null, null, false)], [[2], [1]], false),
    };

    private static KilnModel Answer(KilnModel m) =>
        Send(m, new DebugStepDoneMsg(m.Run!.Id, new DebugOutcome(true, ImmutableDictionary<string, object?>.Empty, new SystemValues(RowCount: 1))));

    [Fact]
    public void The_debugger_is_driven_with_its_new_keys()
    {
        var m = With(Editing(), DebugKeys);
        Assert.False(Press(m, "alt+f5").Debugging);
        Assert.False(Press(m, "f10").Debugging);
        m = Press(m, "f13");
        Assert.True(m.Debugging);
        Assert.Null(Press(m, "f10").Run);
        var stepped = Answer(Press(m, "f14"));
        Assert.Equal(2, stepped.Debugger.Session!.State.CurrentSpan?.StartLine);
        // F6 goes to the next pane, except where it was given away: while debugging it continues.
        Assert.NotNull(Press(m, "f6").Run);
        Assert.Equal(Pane.Results, Press(With(Editing(), DebugKeys), "f6").Focus);
        // F5 is free then, and is run's again, which says what does what.
        Assert.Equal("Debugging: F6 continues, F16 stops.", Press(m, "f5").Notice);
        Assert.Equal("The editor is read-only while debugging; F16 stops.", Press(m, "x").Notice);
        Assert.False(Press(m, "f16").Debugger.Session is { Ending: false, StopRequested: false });
    }

    [Fact]
    public void The_watch_tab_and_its_popup_take_the_new_keys()
    {
        var m = With(Editing(), """{ "debug.addWatch": ["f15", "+"], "debug.removeWatch": "-", "debug.showWatchRows": "space", "debug.stepOver": "f14", "grid.sort": "o", "edit.copy": "ctrl+insert", "grid.viewCell": "f13" }""");
        m = Send(Press(m, "alt+f5"), new AddWatchMsg("#t"));
        m = Send(m, new WatchesEvaluatedMsg(m.Run!.Id, [Table])) with { Focus = Pane.Results };
        Assert.Equal(ResultsTab.Watch, m.Results.Tab);

        Assert.IsType<WatchPromptOverlay>(Press(m, "+").Overlay);
        Assert.IsType<WatchPromptOverlay>(Press(m, "f15").Overlay);
        Assert.Null(Press(m, "a").Overlay);
        Assert.Empty(Press(m, "-").Debugger.Watches);
        Assert.Single(Press(m, "d").Debugger.Watches);
        Assert.Null(Press(m, "enter").Overlay);
        Assert.Contains("space opens a table's rows · + adds · - removes", Screen(m));

        var popup = Press(m, "space");
        Assert.IsType<WatchRowsOverlay>(popup.Overlay);
        Assert.Contains("F14 step · F5 continue · o sort · / filter · y copy cell · F13 view cell · esc close", Screen(popup));
        Assert.True(((WatchRowsOverlay)Press(popup, "right", "o").Overlay!).Set.View.SortColumn >= 0);
        Assert.False(((WatchRowsOverlay)Press(popup, "right", "s").Overlay!).Set.View.SortColumn >= 0);
        Assert.IsType<CellViewerOverlay>(Press(popup, "right", "f13").Overlay);
        Assert.IsType<WatchRowsOverlay>(Press(popup, "right", "enter").Overlay);
        Assert.NotNull(Press(popup, "f14").Run);
        Assert.Null(Press(popup, "f10").Run);
        Assert.Equal("o", ((WatchRowsOverlay)Press(popup, "/", "o").Overlay!).Set.FilterInput!.Value);
    }

    // ── Dialogs ──────────────────────────────────────────────────────────────

    [Fact]
    public void The_cell_viewer_takes_its_new_keys()
    {
        var m = Press(With(Models.WithResults(), """{ "cellViewer.toggleWrap": "z", "cellViewer.copy": "ctrl+insert", "cellViewer.close": "x" }"""), "right", "enter");
        var open = Assert.IsType<CellViewerOverlay>(m.Overlay);
        Assert.NotEqual(open.Viewer.Wrap, ((CellViewerOverlay)Press(m, "z").Overlay!).Viewer.Wrap);
        Assert.Equal(open.Viewer.Wrap, ((CellViewerOverlay)Press(m, "w").Overlay!).Viewer.Wrap);
        Assert.StartsWith("Copied value", ((CellViewerOverlay)Press(m, "ctrl+insert").Overlay!).Note);
        Assert.Null(((CellViewerOverlay)Press(m, "y").Overlay!).Note);
        Assert.NotNull(Press(m, "q").Overlay);
        foreach (var close in new[] { "x", "esc", "enter" }) Assert.Null(Press(m, close).Overlay);
        Assert.Contains("z wrap · ctrl+insert copy · Y copy raw · esc close", Screen(m));
    }

    [Fact]
    public void The_activity_monitor_takes_its_new_keys()
    {
        var m = With(PlanModelTests.InMain(), """{ "activity.kill": "K", "activity.toggleSleeping": "alt+s", "activity.back": [], "activity.refresh": "f5" }""");
        m = Send(m with { Width = 160 }, new ActivityMsg());
        var session = Tests.Activity.ActivityTreeTests.S(52, login: "alice");
        m = Send(m, new ActivityLoadedMsg(((ActivityOverlay)m.Overlay!).Key, new ActivitySnapshot([session]), DateTimeOffset.UnixEpoch));
        ActivityOverlay Now(params string[] keys) => Assert.IsType<ActivityOverlay>(Press(m, keys).Overlay);

        Assert.Null(Now("k").Confirm);
        Assert.NotNull(Now("K").Confirm);
        Assert.Equal(((ActivityOverlay)m.Overlay!).Filter, Now("s").Filter);
        Assert.NotEqual(((ActivityOverlay)m.Overlay!).Filter, Now("alt+s").Filter);
        Assert.True(Now("f5").Loading);
        Assert.False(Now("r").Loading);
        Assert.NotNull(Now("enter", "backspace").Detail);
        Assert.Null(Now("enter", "esc").Detail);
        Assert.Contains("enter details · K kill · F5 refresh · alt+s sleeping · x system · esc close", Screen(m));
    }

    [Fact]
    public void The_history_inserts_with_its_new_key()
    {
        var m = With(PlanModelTests.InMain(""), """{ "history.insert": "alt+enter", "history.open": "f13" }""");
        m = Send(Press(m, "f13"), new HistoryLoadedMsg([new HistoryEntry(DateTimeOffset.UnixEpoch, "s", "d", "select 7", 1, 1, HistoryStatus.Success)], 0, null));
        Assert.IsType<HistoryOverlay>(Press(m, "tab").Overlay);
        Assert.Contains("enter new buffer · alt+enter insert at cursor · esc cancels", Screen(m));
        var inserted = Press(m, "alt+enter");
        Assert.Equal((null, "select 7", 1), (inserted.Overlay, inserted.Editor.FullText, inserted.Buffers.Count));
        Assert.Equal(2, Press(m, "enter").Buffers.Count);
    }

    [Fact]
    public void The_list_of_buffers_goes_by_the_buffers_new_keys_and_by_digit()
    {
        var m = With(NewBuffer(NewBuffer(Editing())), """{ "buffer.goTo1": "f13", "buffer.list": "f14" }""");
        Assert.Equal(0, Press(m, "f13").ActiveIndex);
        Assert.Equal(2, Press(m, "alt+1").ActiveIndex);
        Assert.Equal(1, Press(m, "alt+2").ActiveIndex);
        m = Press(m, "f14");
        Assert.Equal(0, Press(m, "f13").ActiveIndex);
        Assert.Equal(0, Press(m, "1").ActiveIndex);
        Assert.Equal(2, Press(m, "alt+1").ActiveIndex);
        Assert.Equal(1, Press(m, "alt+2").ActiveIndex);
    }

    [Fact]
    public void The_connect_screen_takes_its_new_keys_and_can_always_be_left()
    {
        ConnectionProfile[] saved = [new("dev", "localhost")];
        var m = With(KilnModel.Start(ConnectState.Choose(saved), new EditorState()) with { Width = 120, Height = 30 }, """{ "connection.new": "+", "connection.delete": "delete", "app.quit": "f13" }""");
        Assert.Equal(ConnectPhase.EditingProfile, Press(m, "+").Connect.Phase);
        Assert.Equal(ConnectPhase.ChoosingProfile, Press(m, "n").Connect.Phase);
        Assert.Equal(ConnectPhase.ConfirmingDelete, Press(m, "delete").Connect.Phase);
        Assert.Contains("+ new", Screen(m));
        Assert.Contains("F13 quit", Screen(m));
        // The letters of the form are the form's.
        Assert.Equal("+", Press(m, "+", "+").Connect.Form!.Name.Value);
        Assert.NotNull(Step(m, new KeyMsg(ConsoleKey.F13, null)).Cmd);
        Assert.Null(Step(m, new KeyMsg(ConsoleKey.Q, '\x11', Ctrl: true)).Cmd);
        Assert.NotNull(Step(m, new KeyMsg(ConsoleKey.C, '\x03', Ctrl: true)).Cmd);
        Assert.Contains("ctrl+c quit", Screen(With(m, """{ "app.quit": [] }""")));

        var none = With(KilnModel.Start(ConnectState.Choose([]), new EditorState()) with { Width = 120, Height = 30 }, """{ "connection.new": [] }""");
        Assert.Contains("Start Kiln with", Screen(none));
        Assert.DoesNotContain("Press n", Screen(none));
    }

    [Fact]
    public void An_open_dialog_has_the_keys_whatever_they_were_given()
    {
        var m = With(Editing(), """{ "run.script": "f13", "palette.open": "f14" }""");
        var palette = Press(m, "f14");
        Assert.IsType<PaletteOverlay>(palette.Overlay);
        Assert.Null(Press(palette, "f13").Run);
        Assert.IsType<PaletteOverlay>(Press(palette, "f13").Overlay);
        Assert.Null(Press(palette, "esc").Overlay);
        Assert.Equal("F13", ((PaletteOverlay)palette.Overlay!).State.Entries.Single(e => e.Description == "run script or selection").Key);
    }

    // Vim reads these in the editor behind the dialog, which has the keyboard.
    [Theory]
    [InlineData("activity, vim", "activity.refresh", "ctrl+r")]
    [InlineData("activity, vim", "activity.kill", "ctrl+d")]
    [InlineData("history, vim", "history.insert", "ctrl+y")]
    [InlineData("history, vim", "history.insert", "ctrl+e")]
    [InlineData("connect list, vim", "connection.edit", "ctrl+e")]
    [InlineData("connect list, vim", "connection.delete", "ctrl+d")]
    [InlineData("connect list, vim", "app.quit", "ctrl+d")]
    [InlineData("buffers, vim", "buffer.goTo1", "ctrl+b")]
    // Fixed keys are the dialog's with any modifier, until one with a modifier is given to a command.
    [InlineData("connect list", "connection.edit", "alt+enter")]
    [InlineData("connect list", "connection.new", "alt+esc")]
    [InlineData("connect list", "connection.new", "ctrl+shift+c")]
    [InlineData("connect password", "app.quit", "alt+enter")]
    [InlineData("activity", "activity.refresh", "alt+esc")]
    [InlineData("activity", "activity.toggleSleeping", "alt+enter")]
    [InlineData("activity", "activity.toggleSystem", "ctrl+enter")]
    [InlineData("activity detail", "activity.refresh", "alt+esc")]
    [InlineData("cell", "cellViewer.copy", "alt+esc")]
    [InlineData("history", "history.insert", "alt+up")]
    [InlineData("buffers", "buffer.goTo1", "alt+enter")]
    [InlineData("watch rows", "grid.sort", "alt+esc")]
    [InlineData("watch rows", "grid.viewCell", "alt+enter")]
    [InlineData("watch rows filter", "grid.sort", "alt+enter")]
    // Lines of text.
    [InlineData("find", "find.toggleMatchCase", "alt+esc")]
    [InlineData("find", "find.next", "alt+up")]
    [InlineData("find", "run.script", "insert")]
    [InlineData("list open", "run.script", "insert")]
    [InlineData("grid filtering", "run.script", "insert")]
    [InlineData("grid filtering", "run.script", "alt+enter")]
    [InlineData("grid filtering", "palette.open", "ctrl+enter")]
    [InlineData("explorer filtering", "run.script", "insert")]
    [InlineData("explorer filtering", "palette.open", "alt+enter")]
    public void A_key_that_was_accepted_does_its_command(string state, string command, string key)
    {
        var m = WindowStates.All()[state];
        KilnModel Given(string k) => With(m, $$"""{ "{{command}}": "{{k}}" }""");
        Assert.DoesNotContain(KeySettings.Problems(Given(key).StoredSettings), p => !p.IsWarning);

        string Does(string k, string pressed) => KeyText.TryParse(pressed, out var chord, out _) && Given(k).Update(chord.Press()) is var (after, cmd) ? WindowStates.Digest((KilnModel)after, cmd) : "";
        var expected = Does("ctrl+shift+f22", "ctrl+shift+f22");
        Assert.NotEqual(Does("ctrl+shift+f22", "ctrl+shift+f21"), expected);
        Assert.Equal(expected, Does(key, key));
    }

    // ── What is said ─────────────────────────────────────────────────────────

    [Fact]
    public void The_help_bar_shows_the_keys_in_use()
    {
        var m = With(Editing(), """{ "run.script": ["ctrl+g", "f5"], "run.statement": [], "pane.next": "alt+q", "explorer.toggle": "f13" }""");
        Assert.Equal(["ctrl+g run", "ctrl+s save", "alt+q pane", "F13 hide explorer", "ctrl+F9 maximize", "ctrl+p commands", "ctrl+q quit"],
            KilnKeys.Help(m.KeyContext with { CanUndo = false, ExplorerAvailable = true, ExplorerShown = true }, m.KeysInUse).Select(b => $"{b.HelpKey} {b.HelpDescription}"));
        Assert.Contains("ctrl+g run", Screen(m));
    }

    [Fact]
    public void A_command_without_a_key_is_said_to_be_in_the_palette()
    {
        var m = With(Editing(), """{ "debug.stop": [], "debug.continue": "alt+q" }""");
        m = Press(m, "alt+f5");
        Assert.Equal("The editor is read-only while debugging; \"debug: stop\" in the palette stops.", Press(m, "x").Notice);
        Assert.Equal("Debugging: Alt+Q continues, \"debug: stop\" in the palette stops.", Press(m, "f5").Notice);
        Assert.Contains(((PaletteOverlay)Press(m, "ctrl+p").Overlay!).State.Entries, e => e.Description == "debug: stop" && e.Key == "");
    }

    [Fact]
    public void A_toggle_without_a_key_is_quoted_as_the_palette_has_it_now()
    {
        var m = With(Editing(), """{ "run.toggleActualPlan": [], "run.toggleStatistics": [] }""");
        Assert.Equal("No statistics yet: \"include statistics IO/TIME (off)\" in the palette includes them with every run.", Send(m, new ShowStatsMsg()).Notice);
        m = Send(Send(m, new ToggleStatisticsMsg()), new ToggleActualPlanMsg());
        Assert.Equal("No statistics yet: \"include statistics IO/TIME (on)\" in the palette includes them with every run.", Send(m, new ShowStatsMsg()).Notice);
        Assert.Equal("\"include actual plan (on)\" in the palette", m.Press(KeyCommands.ToggleActualPlan));
    }

    [Fact]
    public void The_plans_details_name_the_key_in_use()
    {
        var m = PlanModelTests.WithEstimatedPlan("missing-index-implicit-convert") with { Focus = Pane.Results };
        Assert.Contains("Press m to put it in a new buffer.", Screen(m));
        Assert.Contains("Press i to put it in a new buffer.", Screen(With(m, """{ "plan.createMissingIndex": "i" }""")));
        Assert.Equal("\"plan: missing index in new buffer\" in the palette puts it there.", With(m, """{ "plan.createMissingIndex": [] }""").MissingIndexHint);
    }

    // A chord or function key anywhere; a letter where one is said to do something: after "press", or at the start of an entry in a line of keys.
    [GeneratedRegex("(?i)\\b(ctrl|alt|shift)\\+(?!enter)\\S+|\\bF[0-9]+\\b|\\bpress (?!enter|esc)\\S+|(?<=^ ?|│ ?|· |\\()(?:[b-z/+-]|a(?= (?:adds|opens|removes|puts|shows|inserts|copies)\\b)) [a-z]{2,}", RegexOptions.Multiline)]
    private static partial Regex Key();

    [GeneratedRegex("\"(?:[^\"\\\\]|\\\\.)*\"")]
    private static partial Regex Literal();

    // Of the texts no test gets on the screen: a letter that is said to do something is the same mistake in the source.
    [Fact]
    public void No_text_in_the_source_names_a_key_of_a_command()
    {
        var source = Path.Combine(SourceDirectory(), "..", "..", "..", "src");
        var found = new List<string>();
        foreach (var file in Directory.EnumerateFiles(source, "*.cs", SearchOption.AllDirectories))
        {
            var name = Path.GetRelativePath(source, file).Replace('\\', '/');
            // Kiln's keys are written down in Keys; the check runs SQL of its own.
            if (name.Contains("/obj/", StringComparison.Ordinal) || name.StartsWith("Kiln/Keys/", StringComparison.Ordinal) || name == "Kiln/Cli/SelfCheck.cs") continue;
            foreach (var line in File.ReadLines(file).Where(l => !l.TrimStart().StartsWith("//", StringComparison.Ordinal)))
                foreach (System.Text.RegularExpressions.Match literal in Literal().Matches(line))
                {
                    var text = Placeholder().Replace(literal.Value[1..^1], "…");
                    if (SourceKey().Match(text) is { Success: true } key && !text.Contains("shift+enter", StringComparison.Ordinal)) found.Add($"{name}: {key.Value} in {text}");
                }
        }
        // A number format, and the way out of the connect screen that is always there.
        Assert.Equal(["Kiln.Data/Execution/CellFormatter.cs: F4 in F4", "Kiln/Views/ConnectView.cs: ctrl+c in ctrl+c"], found.Order(StringComparer.Ordinal));
        Assert.Matches(SourceKey(), "Press m to put it in a new buffer.");
        Assert.Matches(SourceKey(), "not this buffer's server (n opens a query there).");
        Assert.Matches(SourceKey(), " enter details · k kill");
    }

    private static string SourceDirectory([System.Runtime.CompilerServices.CallerFilePath] string path = "") => Path.GetDirectoryName(path)!;

    [GeneratedRegex("\\{[^{}]*\\}")]
    private static partial Regex Placeholder();

    [GeneratedRegex("(?i)\\b(ctrl|alt|shift)\\+[a-z0-9/.,]|\\bF[0-9]{1,2}\\b(?!,)|\\b(press|hit) (?!enter|esc|…)[a-z/]\\b|(?<=^ ?|· |\\()(?:[b-z/]|a(?= (?:adds|opens|removes|puts|shows|inserts|copies)\\b)) [a-z]{2,}")]
    private static partial Regex SourceKey();

    // With every key taken away, a key that is still named somewhere is one that is written into the text.
    [Fact]
    public void No_screen_and_no_notice_names_a_key_that_nothing_has()
    {
        var none = "{" + string.Join(", ", KeyCommands.All.Select(c => $"\"{c.Name}\": []")) + "}";
        var debugging = Send(Editing(), new StartDebugMsg());
        var watching = Send(debugging, new AddWatchMsg("#t"));
        watching = Send(watching, new WatchesEvaluatedMsg(watching.Run!.Id, [Table])) with { Focus = Pane.Results };
        var plain = Editing();
        var grid = Models.WithResults(width: 160);
        var states = new Dictionary<string, KilnModel>(WindowStates.All().Where(s => !s.Key.StartsWith("vim", StringComparison.Ordinal)))
        {
            ["editor"] = plain, ["vim"] = Editing(vim: true), ["results"] = Editing() with { Focus = Pane.Results }, ["grid"] = grid, ["running"] = Press(plain, "f5"),
            ["finding"] = Press(plain, "ctrl+f"), ["replacing"] = Press(plain, "ctrl+r"), ["explorer"] = KilnModelExplorerTests.WithTable(), ["plan"] = PlanModelTests.WithEstimatedPlan() with { Focus = Pane.Results },
            ["no plan"] = plain with { Results = plain.Results.WithTab(ResultsTab.Plan) }, ["locals"] = debugging, ["watch"] = watching, ["popup"] = Send(watching, new ShowWatchRowsMsg()),
            ["no watches"] = debugging with { Results = debugging.Results.WithTab(ResultsTab.Watch) }, ["call stack"] = Send(debugging, new ShowCallStackMsg()),
            ["cell"] = Press(grid, "right", "enter"), ["history"] = Send(plain, new HistoryMsg()), ["activity"] = Send(plain, new ActivityMsg()), ["buffers"] = Send(NewBuffer(plain), new BuffersMsg()),
            ["connect"] = KilnModel.Start(ConnectState.Choose([]), new EditorState()), ["connect list"] = KilnModel.Start(ConnectState.Choose([new("dev", "localhost")]), new EditorState()),
            ["switching"] = plain with { Switching = new KilnModel.ConnectionSwitch(1, "other") },
            ["not debugging"] = plain with { Results = plain.Results.WithTab(ResultsTab.Locals) },
        };
        IMsg[] messages =
        [
            new RunScriptMsg(), new StartDebugMsg(), new ShowPlanMsg(), new ShowStatsMsg(), new DebugGoMsg(DebugMode.StepOver), new StopDebugMsg(), new FormatMsg(), new NewConnectionMsg(), new CommitMsg(),
            new ConnectBufferMsg(Other()), new KeyMsg(ConsoleKey.X, 'x'), new KeyMsg(ConsoleKey.Enter, '\r'), new ShowWatchRowsMsg(), new ExportChosenMsg(Data.Export.ExportFormat.Tsv, false), new HoverMsg(),
        ];
        foreach (var (name, state) in states)
        {
            var m = With(state, none);
            Check(name, m);
            foreach (var message in messages) Check($"{name}, {message}", Send(m, message));
            foreach (var command in KeyCommands.All) CheckText($"{name}, {command}", Send(m, command.Message(new KeyMsg(ConsoleKey.NoName, null))).Notice ?? "");
        }

        static void Check(string what, KilnModel m)
        {
            CheckText(what, Screen(m));
            CheckText(what, m.Notice ?? "");
        }

        static void CheckText(string what, string text)
        {
            // F1 opens the palette when nothing else does, and Ctrl+C always leaves the connect screen. The rest is Vim's, and names of things.
            var known = new[] { "ctrl+c quit", "i insert", ": command", "/ search", "u undo", "d delete", "y yank", "filter /" };
            foreach (var k in known) text = text.Replace(k, "", StringComparison.Ordinal);
            var named = Key().Matches(text).Select(k => k.Value).Where(k => k != "F1").ToList();
            if (named.Count > 0) Assert.Fail($"{what} names {string.Join(", ", named)}:\n{text}");
        }
    }

    // The same texts with the default keys are what they always were.
    [Fact]
    public void Without_settings_the_texts_name_the_default_keys()
    {
        var m = Editing();
        Assert.Contains("No result sets. Run a query with F5, or F8 for the statement under the cursor.", Screen(m));
        var debugging = Press(m, "alt+f5");
        Assert.Equal("Debugging: F5 continues, Shift+F5 stops.", Send(debugging, new RunScriptMsg()).Notice);
        Assert.Equal("Already debugging: F5 continues, Shift+F5 stops.", Send(debugging, new StartDebugMsg()).Notice);
        Assert.Contains("No watches. Shift+F9 (or a here) adds a T-SQL expression", Screen(debugging with { Results = debugging.Results.WithTab(ResultsTab.Watch), Width = 200 }));
        Assert.Equal("The statement is still running; Esc cancels it.", Press(Press(debugging, "f10"), "f10").Notice);
        Assert.Contains("(esc cancels)", Screen(m with { Switching = new KilnModel.ConnectionSwitch(1, "other") }));
        Assert.Contains("No plan. Ctrl+L shows the estimated plan; Alt+M includes the actual plan with every run.", string.Join('\n', TextScreen.Draw(Kiln.Views.PlanView.Body(m, new(), false, 120, 10), 120, 10)));
    }

    // ── The list of keys ─────────────────────────────────────────────────────

    [Fact]
    public async Task The_list_of_keys_opens_in_a_buffer_as_a_comment()
    {
        var m = With(Editing(vim: true), """{ "run.script": "f13", "nothing */ here /*": "f14" }""");
        var viaEx = Send(Type(Press(m, ":"), "keys"), new KeyMsg(ConsoleKey.Enter, '\r'));
        var viaPalette = Send(m, (await ((PaletteOverlay)Press(m, "f1").Overlay!).State.Entries.Single(e => e.Description == "list every key").Command!())!);
        foreach (var listed in new[] { viaEx, viaPalette })
        {
            Assert.Equal(2, listed.Buffers.Count);
            var text = listed.Editor.FullText;
            Assert.Matches("(?m)^\\* run\\.script +f13 ", text);
            Assert.StartsWith("/*", text);
            Assert.EndsWith("*/", text.TrimEnd());
            Assert.Equal(text.TrimEnd().Length - 2, text.IndexOf("*/", StringComparison.Ordinal));
            Assert.Equal(0, text.LastIndexOf("/*", StringComparison.Ordinal));
            Assert.Empty(Kiln.Data.Scripting.ScriptAnalyzer.GetErrors(text));
        }
    }
}
