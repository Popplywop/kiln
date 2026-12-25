using ConsoleForge.Core;

using Kiln.Data.Scripting;
using Kiln.Editor;
using Kiln.Keys;
using Kiln.Running;
using Kiln.Session;
using Kiln.Settings;
using Kiln.Views;

using static Kiln.Tests.Extras.Models;

namespace Kiln.Tests.Settings;

/// <summary>settings.json in the editor: opening it, applying it when it is saved, and Kiln changing it while it is open.</summary>
public sealed class SettingsFileModelTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("kiln-settings-model-").FullName;

    private string SettingsPath => Path.Combine(_dir, "settings.json");

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private KilnModel InMain(string text = "select 1", string? path = null, int width = 90) =>
        (KilnModel.Start(new Connection.ConnectState(), EditorState.Open(path, text)) with
        {
            Screen = Screen.Main,
            Info = new SessionInfo("srv", "Sales", 55),
            Width = width,
            Height = 30,
            WorkingDirectory = _dir,
            HomeDirectory = _dir,
            SettingsPath = SettingsPath,
            StoredSettings = new SettingsStore(SettingsPath).Load(out _),
        }).Relayout();

    // The loop: the message, then what its commands reply with, and so on. What waits for a pause in typing never comes.
    private static async Task<KilnModel> Play(KilnModel m, IMsg msg)
    {
        var (next, cmd) = Step(m, msg);
        return await Run(next, cmd);
    }

    private static async Task<KilnModel> Run(KilnModel m, ICmd? cmd)
    {
        if (cmd is null) return m;
        var reply = await cmd();
        if (reply.GetType().GetProperty("Cmds")?.GetValue(reply) is IEnumerable<ICmd> inner)
        {
            foreach (var c in inner) m = await Run(m, c);
            return m;
        }
        return reply.GetType().Name == "RateLimitDispatchMsg" ? m : await Play(m, reply);
    }

    private static Task<KilnModel> Ex(KilnModel m, string command) =>
        Play(Type(Send(m with { Editor = m.Editor.WithVim(true) }, Key(ConsoleKey.Oem1, ':')), command[1..]), Key(ConsoleKey.Enter, '\r'));

    private Task<KilnModel> Opened(KilnModel? m = null) => Play(m ?? InMain(), new OpenSettingsMsg());

    private static KilnModel WithText(KilnModel m, string text) => m with { Editor = m.Editor.With(m.Editor.Text.SelectAll().Insert(text), out _) };

    private static Task<KilnModel> Save(KilnModel m) => Play(m, new SaveMsg());

    // ── Opening ──────────────────────────────────────────────────────────────

    [Fact]
    public async Task Opening_makes_a_missing_file_with_the_defaults_in_a_new_buffer()
    {
        var m = await Opened();
        Assert.Equal(2, m.Buffers.Count);
        Assert.Equal(SettingsPath, m.Editor.Path);
        Assert.Equal(SettingsText.Default.ReplaceLineEndings("\n"), m.Editor.FullText);
        Assert.Equal(SettingsText.Default, File.ReadAllText(SettingsPath));
        Assert.False(m.Editor.IsDirty);
        Assert.Empty(m.Editor.Errors);
        Assert.Contains("defaults", m.Notice);
    }

    [Fact]
    public async Task Opening_again_goes_to_the_buffer_that_has_it()
    {
        var m = await Opened();
        m = Type(m, "x");
        m = Send(Send(m, new SwitchBufferMsg(0)), new FocusPaneMsg(Pane.Results));
        m = await Ex(m with { Focus = Pane.Editor }, ":settings");
        Assert.Equal((2, 1), (m.Buffers.Count, m.ActiveIndex));
        Assert.StartsWith("x", m.Editor.FullText);
    }

    // Ctrl+O and Enter on a typed path, with what the file says once it has been read and coloured.
    private static async Task<KilnModel> OpenedByPath(KilnModel m, string path)
    {
        var before = m.AllBuffers.Select(b => b.Id).ToHashSet();
        m = m with { Overlay = new OpenFileOverlay(new TextInputState(path), Path.GetDirectoryName(path)!, Reading: path) };
        m = await Play(m, new FileReadMsg(path, File.ReadAllText(path)));
        return before.Contains(m.ActiveId) ? m : await Play(m, new HighlightDueMsg(m.Editor.Version, m.ActiveId));
    }

    private string Link()
    {
        var link = Path.Combine(_dir, "link.json");
        File.CreateSymbolicLink(link, SettingsPath);
        return link;
    }

    [Fact]
    public async Task Opening_twice_before_it_has_been_read_makes_one_buffer()
    {
        var (first, one) = Step(InMain(), new OpenSettingsMsg());
        var (second, two) = Step(first, new OpenSettingsMsg());
        var m = await Run(await Run(second, one), two);
        Assert.Equal(2, m.Buffers.Count);
        Assert.Equal(SettingsPath, m.Editor.Path);
    }

    [Fact]
    public async Task Opening_it_as_any_file_goes_to_the_buffer_that_has_it()
    {
        var m = Send(await Opened(), new SwitchBufferMsg(0));
        m = await OpenedByPath(m, SettingsPath);
        Assert.Equal((2, 1), (m.Buffers.Count, m.ActiveIndex));
    }

    [Fact]
    public async Task Opening_a_link_to_it_goes_to_the_buffer_that_has_it()
    {
        if (OperatingSystem.IsWindows()) return; // Making a link needs a privilege there.
        var m = Type(await Opened(), "x");
        m = await OpenedByPath(Send(m, new SwitchBufferMsg(0)), Link());
        Assert.Equal((2, 1), (m.Buffers.Count, m.ActiveIndex));
        Assert.Equal(SettingsPath, m.Editor.Path);
        Assert.StartsWith("x", m.Editor.FullText);
        Assert.Contains("open already", m.Notice);
    }

    [Fact]
    public async Task Opening_the_settings_goes_to_a_link_that_is_open()
    {
        if (OperatingSystem.IsWindows()) return; // Making a link needs a privilege there.
        File.WriteAllText(SettingsPath, "{ }");
        var m = Send(await OpenedByPath(InMain(), Link()), new SwitchBufferMsg(0));
        m = await OpenedByPath(m, SettingsPath);
        Assert.Equal((2, 1), (m.Buffers.Count, m.ActiveIndex));
        Assert.Equal(2, (await Opened(Send(m, new SwitchBufferMsg(0)))).Buffers.Count);
    }

    [Fact]
    public async Task Another_buffer_cannot_be_saved_over_it_while_it_is_open()
    {
        var m = Send(await Opened(), new SwitchBufferMsg(0));
        m = await Ex(m, ":w! " + SettingsPath);
        Assert.True(m.NoticeIsError);
        Assert.Contains("open in another buffer", m.Notice);
        Assert.Equal(SettingsText.Default, File.ReadAllText(SettingsPath));
    }

    [Fact]
    public async Task Two_with_unsaved_changes_both_stay_until_one_is_saved()
    {
        if (OperatingSystem.IsWindows()) return; // Making a link needs a privilege there.
        // As a session brings them back: under two names, both changed.
        File.WriteAllText(SettingsPath, "{ }");
        var m = await Opened();
        m = WithText(m, "{ \"maxRows\": 1 }");
        m = Send(m, new NewBufferMsg());
        m = m with { Editor = EditorState.Open(Link(), "{ }") };
        m = WithText(m, "{ \"maxRows\": 2 }");
        m = await Play(m, new HighlightDueMsg(m.Editor.Version, m.ActiveId));
        Assert.Equal(3, m.Buffers.Count);
        Assert.Contains("open twice", m.Notice);
    }

    [Fact]
    public async Task It_is_in_the_palette_and_takes_over_an_unused_buffer()
    {
        var entry = CommandPaletteState.From(KilnKeys.For(InMain("").KeyContext)).Entries.Single(e => e.Description == "open settings (settings.json)");
        Assert.NotNull(entry);
        var m = await Opened(InMain(""));
        Assert.Single(m.Buffers);
        Assert.Equal(SettingsPath, m.Editor.Path);
    }

    [Fact]
    public async Task A_broken_file_opens_on_the_line_that_is_wrong()
    {
        File.WriteAllText(SettingsPath, "{\n  \"vim\": true\n  \"mouse\": false\n}");
        var m = await Opened();
        Assert.Equal(2, m.Editor.Text.CursorRow);
        Assert.True(m.NoticeIsError);
        Assert.Contains("line 3", m.Notice);
        Assert.Equal(3, Assert.Single(m.Editor.Errors).Line);
    }

    [Fact]
    public async Task A_file_that_cannot_be_made_is_reported()
    {
        File.WriteAllText(Path.Combine(_dir, "blocker"), "x");
        var m = await Opened(InMain() with { SettingsPath = Path.Combine(_dir, "blocker", "settings.json") });
        Assert.True(m.NoticeIsError);
        Assert.Single(m.Buffers);
    }

    // ── Keys ─────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Saving_changed_keys_puts_them_in_force_at_once_and_marks_what_is_wrong_with_them()
    {
        var m = await Opened(InMain(width: 160));
        m = await Save(WithText(m, "{\n  \"keys\": {\n    \"buffer.new\": \"ctrl+g\",\n    \"buffer.lits\": \"f8\",\n    \"file.save\": \"x\"\n  }\n}"));
        Assert.Equal([4, 5], m.Editor.Errors.Select(e => e.Line));
        Assert.Contains("buffer.list", m.Editor.Errors[0].Message, StringComparison.Ordinal);

        var other = Send(m, Key(ConsoleKey.N, 'n', ctrl: true));
        Assert.Equal(m.Buffers.Count, other.Buffers.Count);
        Assert.Equal(m.Buffers.Count + 1, Send(m, Key(ConsoleKey.G, 'g', ctrl: true)).Buffers.Count);
        // A key that would break typing is refused, and the command keeps its own.
        Assert.IsType<SaveMsg>(KilnKeys.For(m.KeyContext, m.StoredSettings.Keys.Table).Handle(Key(ConsoleKey.S, 's', ctrl: true)));

        m = await Save(WithText(m, "{ }"));
        Assert.Empty(m.Editor.Errors);
        Assert.Equal(m.Buffers.Count + 1, Send(m, Key(ConsoleKey.N, 'n', ctrl: true)).Buffers.Count);
    }

    [Fact]
    public async Task Kilns_own_change_leaves_the_keys_as_written()
    {
        const string keys = "\"keys\": { /* mine */ \"run.script\": \"f13\", \"nope\": 5, }";
        File.WriteAllText(SettingsPath, "{ \"vim\": false, " + keys + " }");
        var m = await Play(InMain(), new ToggleVimMsg());
        Assert.Equal("{ \"vim\": true, " + keys + " }", File.ReadAllText(SettingsPath));
        Assert.IsType<RunScriptMsg>(KilnKeys.For(m.KeyContext, m.StoredSettings.Keys.Table).Handle(Key(ConsoleKey.F13)));
    }

    [Fact]
    public async Task The_help_bar_does_not_offer_to_run_a_json_file()
    {
        var m = await Opened(InMain(width: 160));
        Assert.DoesNotContain(KilnKeys.Help(m.KeyContext), b => b.HelpDescription is "run" or "run statement");
        Assert.Contains(KilnKeys.Help(InMain().KeyContext), b => b.HelpDescription == "run");
    }

    // ── Applying on save ─────────────────────────────────────────────────────

    [Fact]
    public async Task Saving_puts_every_setting_in_force_in_every_buffer()
    {
        var m = await Opened(InMain(width: 120));
        Assert.True(m.ExplorerShown);
        m = await Save(WithText(m, """
            {
              "vim": true, "vimClipboard": false, "autocomplete": false, "history": false, "cursorLine": false,
              "confirmDangerous": "always", "queryTimeoutSeconds": 30, "maxRows": 500,
              "explorer": { "visible": false, "width": 25 }, "format": { "indent": 2 },
              "snippets": { "zz": { "body": "SELECT 2" } }
            }
            """));
        Assert.Equal("Saved and applied settings.json.", m.Notice);
        Assert.False(m.Editor.IsDirty);
        Assert.All(m.AllBuffers, b => Assert.NotNull(b.Editor.Vim));
        Assert.All(m.AllBuffers, b => Assert.False(b.Editor.Vim!.SyncClipboard));
        Assert.False(m.ExplorerShown);
        Assert.True(m.GuardApplies);
        Assert.Equal((30, 500L), (m.EffectiveTimeout().Seconds, m.EffectiveMaxRows().Rows));
        Assert.Contains(m.SnippetList, s => s.Name == "zz");
        Assert.Equal(2, m.PlanFormat(false).Options.IndentSize);
        Assert.False(m.StoredSettings.CursorLine);
        Assert.Contains("history", Send(m, new HistoryMsg()).Notice);

        // And back: what is left out is its default again.
        m = await Save(WithText(m, "{ }"));
        Assert.All(m.AllBuffers, b => Assert.Null(b.Editor.Vim));
        Assert.True(m.ExplorerShown);
        Assert.Equal(0, m.EffectiveMaxRows().Rows);
        Assert.Equal("{ }", File.ReadAllText(SettingsPath));
    }

    [Fact]
    public async Task What_was_changed_for_one_buffer_or_one_run_stays()
    {
        File.WriteAllText(SettingsPath, "{ \"vim\": false, \"maxRows\": 1 }");
        // Vim from the command line, a limit of the buffer's own, and a query that is running.
        var m = InMain() with { Editor = EditorState.Open(null, "select 1").WithVim(true) };
        m = await Ex(m, ":set maxrows=7");
        var run = new RunState { Id = 9, Handle = new RunHandle(), Script = "select 1", MaxRows = 7 };
        m = m with { Run = run };
        m = await Opened(m);
        m = await Save(WithText(m, "{ \"vim\": false, \"maxRows\": 2 }"));
        Assert.Equal(2, m.EffectiveMaxRows().Rows);
        Assert.NotNull(m.Editor.Vim);
        m = Send(m, new SwitchBufferMsg(0));
        Assert.Equal(7, m.EffectiveMaxRows().Rows);
        Assert.NotNull(m.Editor.Vim);
        Assert.Same(run, m.Run);
    }

    [Fact]
    public void A_debug_session_goes_on_and_the_editors_it_put_aside_change_too()
    {
        var m = InMain("declare @a int = 1;\nselect @a;") with { Session = null };
        var state = Kiln.Data.Debugging.DebugState.Start(Kiln.Data.Debugging.DebugCompiler.Compile("declare @a int = 1;\nselect @a;").Program!, "1").State;
        var session = new Kiln.Debugging.DebugSession { State = state, Tag = "1", Lines = (1, 2), ScriptEditor = EditorState.Open(null, "script"), ShownModule = "m" };
        m = m with { Debugger = m.Debugger with { Session = session } };
        var (after, _) = m.WithSettingsApplied(m.StoredSettings with { Vim = true });
        Assert.True(after.Debugging);
        Assert.Same(state, after.Debugger.Session!.State);
        Assert.NotNull(after.Editor.Vim);
        Assert.NotNull(after.Debugger.Session.ScriptEditor!.Vim);
    }

    [Fact]
    public async Task The_mouse_waits_for_the_next_start_and_the_notice_says_so()
    {
        var m = await Save(WithText(await Opened(), "{ \"mouse\": false }"));
        Assert.Contains("\"mouse\" changes the next time Kiln starts", m.Notice);
        // Not again for a save that leaves it alone, nor for going back to what the terminal was told.
        Assert.DoesNotContain("mouse", (await Save(WithText(m, "{ \"mouse\": false, \"vim\": true }"))).Notice);
        Assert.DoesNotContain("mouse", (await Save(WithText(m, "{ \"mouse\": true }"))).Notice);
    }

    [Fact]
    public async Task Turning_session_restore_off_in_the_file_forgets_the_session()
    {
        var store = new SessionStore(_dir);
        var m = await Opened(InMain() with { SessionFiles = store });
        store.Save(m.SessionNow());
        m = await Save(WithText(m, "{ \"restoreSession\": false }"));
        Assert.False(File.Exists(store.SessionPath));
        await Save(WithText(m, "{ }"));
        Assert.True(File.Exists(store.SessionPath));
    }

    [Fact]
    public async Task Broken_json_is_saved_and_marked_and_changes_nothing_in_force()
    {
        File.WriteAllText(SettingsPath, "{ \"vim\": true, \"maxRows\": 5 }");
        var m = await Opened();
        m = await Save(WithText(m, "{\n  \"vim\": false\n  \"maxRows\": 9\n}"));
        Assert.Equal("{\n  \"vim\": false\n  \"maxRows\": 9\n}", File.ReadAllText(SettingsPath));
        Assert.False(m.Editor.IsDirty);
        Assert.Equal((true, 5), (m.StoredSettings.Vim, m.StoredSettings.MaxRows));
        Assert.True(m.NoticeIsError);
        Assert.StartsWith("Saved, not applied: line 3: A comma", m.Notice);
        Assert.Equal([3], m.Editor.ErrorLines);

        // A setting flipped now is in force, and the file is left for the user to mend.
        m = await Play(m, new ToggleCursorLineMsg());
        Assert.False(m.StoredSettings.CursorLine);
        Assert.Equal("{\n  \"vim\": false\n  \"maxRows\": 9\n}", File.ReadAllText(SettingsPath));
        Assert.True(m.NoticeIsError);
        Assert.Contains("line 3", m.Notice);
        Assert.False(m.Editor.IsDirty);

        m = await Save(WithText(m, "{ \"maxRows\": 9 }"));
        Assert.Equal(9, m.StoredSettings.MaxRows);
        Assert.Empty(m.Editor.Errors);
    }

    [Fact]
    public async Task A_bad_value_is_marked_at_its_line_and_the_rest_applies()
    {
        var m = await Save(WithText(await Opened(), "{\n  \"maxRows\": 9,\n  \"vmi\": true,\n  \"mouse\": 1,\n  \"format\": { \"indent\": 0 }\n}"));
        Assert.Equal(9, m.StoredSettings.MaxRows);
        Assert.Equal("Saved and applied, except line 3: \"vmi\" is not a setting; did you mean \"vim\"? (2 more)", m.Notice);
        Assert.True(m.NoticeIsError);
        Assert.Equal([(3, false), (4, false), (5, true)], m.Editor.Errors.Select(e => (e.Line, e.IsWarning)));
        var bar = StatusBar.Left(Send(m with { Notice = null }, new GoToLineMsg(4)));
        Assert.Contains("✗ 3 problems", bar);
        Assert.Contains("true or false, not 1", bar);
    }

    [Fact]
    public async Task Any_way_of_saving_that_file_applies_it()
    {
        // `:w path` from another buffer, relative and with a detour.
        File.WriteAllText(SettingsPath, "{}");
        var m = await Ex(InMain("{ \"maxRows\": 3 }"), ":w! sub/../settings.json");
        Assert.Equal(3, m.StoredSettings.MaxRows);
        Assert.Equal(EditorLanguage.Json, m.Editor.Language);

        // `:wq` with another buffer open: applied although its buffer is gone.
        m = await Opened(InMain());
        m = await Ex(WithText(m, "{ \"maxRows\": 4 }"), ":wq");
        Assert.Single(m.Buffers);
        Assert.Equal(4, m.StoredSettings.MaxRows);
    }

    [Theory]
    [InlineData("link.json")]
    [InlineData("link")]
    public async Task A_link_to_the_file_is_the_file(string name)
    {
        if (OperatingSystem.IsWindows()) return; // Making a link needs a privilege there.
        File.WriteAllText(SettingsPath, "{\n  \"maxRows\": 1,\n  \"vmi\": 1\n}");
        var link = Path.Combine(_dir, name);
        File.CreateSymbolicLink(link, SettingsPath);
        var m = InMain(File.ReadAllText(link), link);
        m = await Play(m, new HighlightDueMsg(m.Editor.Version, m.ActiveId));
        Assert.Equal(3, Assert.Single(m.Editor.Errors).Line);
        Assert.Equal(EditorLanguage.Json, m.Editor.Language);
        Assert.Single((await Opened(m)).Buffers);

        m = await Save(WithText(m, "{ \"maxRows\": 2 }"));
        Assert.Equal(2, m.StoredSettings.MaxRows);
        Assert.Equal(link, m.Editor.Path);
        Assert.NotNull(new FileInfo(link).LinkTarget);
        m = await Play(m, new ToggleCursorLineMsg());
        Assert.Equal("{ \"maxRows\": 2, \"cursorLine\": false }", m.Editor.FullText);
        Assert.False(m.Editor.IsDirty);
    }

    [Fact]
    public async Task A_setting_flipped_while_the_save_is_under_way_is_not_undone_by_it()
    {
        var m = WithText(await Opened(), "{ \"vim\": false, \"maxRows\": 1 }");
        var (saving, save) = Step(m, new SaveMsg());
        var (toggled, write) = Step(saving, new ToggleCursorLineMsg());
        // The two writes land in either order.
        foreach (var first in new[] { save!, write! })
        {
            File.WriteAllText(SettingsPath, "{}");
            var fresh = toggled with { SettingsWriter = new SettingsWriter() };
            (_, save) = Step(m with { SettingsWriter = fresh.SettingsWriter }, new SaveMsg());
            (_, write) = Step(saving with { SettingsWriter = fresh.SettingsWriter }, new ToggleCursorLineMsg());
            var done = await Run(await Run(fresh, first == save ? save : write), first == save ? write : save);
            Assert.False(done.StoredSettings.CursorLine);
            Assert.Equal(1, done.StoredSettings.MaxRows);
            Assert.Equal("{ \"vim\": false, \"maxRows\": 1, \"cursorLine\": false }", File.ReadAllText(SettingsPath));
            Assert.Equal(File.ReadAllText(SettingsPath), done.Editor.FullText);
            Assert.False(done.Editor.IsDirty);
        }
    }

    // ── Kiln changes the file ────────────────────────────────────────────────

    [Fact]
    public async Task Every_setting_kiln_changes_changes_only_its_value()
    {
        const string text = "// mine\n{\n  \"custom\": 1, // keep\n  \"mouse\": true,\n}\n";
        File.WriteAllText(SettingsPath, text);
        var m = InMain(width: 120);
        foreach (var msg in new IMsg[]
        {
            new ToggleVimMsg(), new ToggleVimClipboardMsg(), new ToggleAutocompleteMsg(), new ToggleCursorLineMsg(), new ToggleRestoreSessionMsg(),
            new CycleDangerGuardMsg(), new ResizeExplorerMsg(4), new ToggleExplorerMsg(),
        })
            m = await Play(m, msg);
        Assert.Equal("""
            // mine
            {
              "custom": 1, // keep
              "mouse": true,
              "vim": true,
              "vimClipboard": false,
              "autocomplete": false,
              "cursorLine": false,
              "restoreSession": false,
              "confirmDangerous": "always",
              "explorer": { "width": 44, "visible": false },
            }

            """, File.ReadAllText(SettingsPath));
        // And what is in force is what the file now says.
        var none = new KilnSettings().Snippets;
        Assert.Equal(m.StoredSettings with { Snippets = none }, SettingsText.Read(File.ReadAllText(SettingsPath)).Settings with { Snippets = none });
    }

    [Fact]
    public async Task Two_quick_changes_both_reach_the_file_even_out_of_order()
    {
        File.WriteAllText(SettingsPath, "{ \"vim\": false }");
        var m = InMain();
        var (a, first) = Step(m, new ToggleVimMsg());
        var (b, second) = Step(a, new ToggleCursorLineMsg());
        var (c, third) = Step(b, new ToggleVimMsg());
        c = await Run(c, third);
        c = await Run(c, second);
        await Run(c, first);
        Assert.Equal("{ \"vim\": false, \"cursorLine\": false }", File.ReadAllText(SettingsPath));
    }

    [Fact]
    public async Task An_open_buffer_without_changes_gets_the_change_and_stays_clean()
    {
        File.WriteAllText(SettingsPath, "{\n  \"cursorLine\": true,\n  \"maxRows\": 1\n}\n");
        var m = await Opened();
        m = m with { Editor = m.Editor.With(m.Editor.Text with { CursorRow = 2, CursorCol = 4, SelectionAnchor = (1, 20) }, out _) };
        var (toggled, cmd) = Step(m, new ToggleCursorLineMsg());
        // At once, before the file is written: a save right now must not take it back.
        Assert.Equal("{\n  \"cursorLine\": false,\n  \"maxRows\": 1\n}\n", toggled.Editor.FullText);
        Assert.False(toggled.Editor.IsDirty);
        m = await Run(toggled, cmd);
        Assert.False(m.Editor.IsDirty);
        Assert.Equal(m.Editor.FullText, File.ReadAllText(SettingsPath));
        Assert.Equal((2, 4), (m.Editor.Text.CursorRow, m.Editor.Text.CursorCol));
        Assert.Equal((1, 21), m.Editor.Text.SelectionAnchor);
        Assert.Equal("Cursor line off", m.Notice);
    }

    [Fact]
    public async Task An_open_buffer_with_changes_keeps_them_its_cursor_and_its_undo()
    {
        File.WriteAllText(SettingsPath, "{\n  \"cursorLine\": true\n}\n");
        var m = await Opened();
        m = Send(m, Key(ConsoleKey.End, ctrl: true));
        m = Type(m, "// x");
        Assert.True(m.Editor.IsDirty);
        m = await Play(m, new ToggleCursorLineMsg());
        Assert.Equal("{\n  \"cursorLine\": false\n}\n// x", m.Editor.FullText);
        Assert.Equal((3, 4), (m.Editor.Text.CursorRow, m.Editor.Text.CursorCol));
        Assert.True(m.Editor.IsDirty);
        Assert.Equal("{\n  \"cursorLine\": false\n}\n", File.ReadAllText(SettingsPath));

        m = Send(m, new UndoMsg());
        Assert.Equal("{\n  \"cursorLine\": true\n}\n// x", m.Editor.FullText);
        m = Send(m, new UndoMsg());
        Assert.Equal("{\n  \"cursorLine\": true\n}\n", m.Editor.FullText);
        // That is not what the file holds any more.
        Assert.True(m.Editor.IsDirty);
        m = Send(Send(m, new RedoMsg()), new RedoMsg());
        Assert.Equal("{\n  \"cursorLine\": false\n}\n// x", m.Editor.FullText);
    }

    [Fact]
    public async Task A_buffer_behind_the_one_in_front_gets_the_change_too()
    {
        File.WriteAllText(SettingsPath, "{ \"cursorLine\": true }");
        var m = Send(await Opened(), new SwitchBufferMsg(0));
        m = await Play(m, new ToggleCursorLineMsg());
        Assert.Equal("select 1", m.Editor.FullText);
        m = Send(m, new SwitchBufferMsg(1));
        Assert.Equal("{ \"cursorLine\": false }", m.Editor.FullText);
        Assert.False(m.Editor.IsDirty);
    }

    [Fact]
    public async Task An_edit_made_outside_is_kept_and_shows_in_a_buffer_without_changes()
    {
        File.WriteAllText(SettingsPath, "{ \"cursorLine\": true }");
        var m = await Opened();
        File.WriteAllText(SettingsPath, "{ \"cursorLine\": true,\r\n \"maxRows\": 8 }");
        m = await Play(m, new ToggleCursorLineMsg());
        Assert.Equal("{ \"cursorLine\": false,\r\n \"maxRows\": 8 }", File.ReadAllText(SettingsPath));
        Assert.Equal("{ \"cursorLine\": false,\n \"maxRows\": 8 }", m.Editor.FullText);
        Assert.Equal(File.ReadAllText(SettingsPath), m.Editor.FileText);
        Assert.False(m.Editor.IsDirty);
    }

    [Fact]
    public async Task A_change_that_did_not_reach_the_file_leaves_the_buffer_with_a_change()
    {
        File.WriteAllText(SettingsPath, "{ \"cursorLine\": true }");
        var m = await Opened();
        File.WriteAllText(SettingsPath, "{ broken by someone else");
        m = await Play(m, new ToggleCursorLineMsg());
        Assert.Equal("{ broken by someone else", File.ReadAllText(SettingsPath));
        Assert.True(m.NoticeIsError);
        Assert.True(m.Editor.IsDirty);
        Assert.False(m.StoredSettings.CursorLine);
    }

    [Fact]
    public async Task A_buffer_in_the_middle_of_an_edit_that_does_not_parse_is_left_alone()
    {
        File.WriteAllText(SettingsPath, "{ \"cursorLine\": true }");
        var m = WithText(await Opened(), "{ \"cursorLine\": true, \"ma");
        m = await Play(m, new ToggleCursorLineMsg());
        Assert.Equal("{ \"cursorLine\": true, \"ma", m.Editor.FullText);
        Assert.Equal("{ \"cursorLine\": false }", File.ReadAllText(SettingsPath));
    }

    // ── At launch ────────────────────────────────────────────────────────────

    [Fact]
    public async Task A_file_that_is_broken_at_launch_survives_a_toggle()
    {
        File.WriteAllText(SettingsPath, "{ \"vim\": true, // mine\n \"maxRows\" 5 }");
        new SettingsStore(SettingsPath).Load(out var problem);
        Assert.StartsWith("settings.json, line 2: ", problem);
        Assert.Contains("history and session are off, the rest at its default, until it is fixed.", problem);
        var m = await Play(InMain(), new ToggleVimMsg());
        Assert.NotNull(m.Editor.Vim);
        Assert.Equal("{ \"vim\": true, // mine\n \"maxRows\" 5 }", File.ReadAllText(SettingsPath));
        Assert.Contains("line 2", m.Notice);
    }

    [Fact]
    public void The_notice_of_the_launch_waits_for_the_main_screen()
    {
        var m = KilnModel.Start(new Connection.ConnectState(), new EditorState(), "settings.json, line 2");
        m = Send(m, Key(ConsoleKey.DownArrow));
        Assert.Equal("settings.json, line 2", m.Notice);
        Assert.Null(Send(m with { Screen = Screen.Main }, Key(ConsoleKey.DownArrow)).Notice);
    }
}
