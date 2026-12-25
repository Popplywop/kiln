using ConsoleForge.Core;

using Kiln.Editor;
using Kiln.Keys;
using Kiln.Session;
using Kiln.Settings;

using static Kiln.Tests.Extras.Models;

namespace Kiln.Tests.Settings;

/// <summary>settings.json changed from several sides: by the user, by Kiln, by another window and another program, and in any order.</summary>
public sealed class SettingsConflictTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("kiln-conflict-").FullName;
    // On a machine that is busy with other things a wait may be long; a test must not mistake that for a lost change.
    private static readonly TimeSpan Unhurried = TimeSpan.FromMinutes(1);

    // Rounds of the tests that try many orders or race. The seeds are fixed, so a normal run always tries the same.
    private static int Rounds(int normal) => int.TryParse(Environment.GetEnvironmentVariable("KILN_SETTINGS_ROUNDS"), out var n) ? n : normal;

    private string SettingsPath => Path.Combine(_dir, "settings.json");
    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private KilnModel InMain(string text = "select 1", string? path = null, int width = 120) =>
        (KilnModel.Start(new Connection.ConnectState(), EditorState.Open(path, text)) with
        {
            Screen = Screen.Main, Info = new SessionInfo("srv", "Sales", 55), Width = width, Height = 30,
            WorkingDirectory = _dir, HomeDirectory = _dir, SettingsPath = SettingsPath, StoredSettings = new SettingsStore(SettingsPath).Load(out _),
        }).Relayout();

    private static async Task<KilnModel> Play(KilnModel m, IMsg msg) { var (n, c) = Step(m, msg); return await Run(n, c); }

    private static async Task<KilnModel> Run(KilnModel m, ICmd? cmd)
    {
        foreach (var msg in await Replies(cmd)) m = await Play(m, msg);
        return m;
    }

    // The replies without giving them to the model yet: what is on its way while something else happens.
    private static async Task<List<IMsg>> Replies(ICmd? cmd)
    {
        if (cmd is null) return [];
        var reply = await cmd();
        if (reply.GetType().GetProperty("Cmds")?.GetValue(reply) is IEnumerable<ICmd> inner)
        {
            var all = new List<IMsg>();
            foreach (var c in inner) all.AddRange(await Replies(c));
            return all;
        }
        return reply.GetType().Name == "RateLimitDispatchMsg" ? [] : [reply];
    }

    private Task<KilnModel> Opened(KilnModel? m = null) => Play(m ?? InMain(), new OpenSettingsMsg());
    private static KilnModel WithText(KilnModel m, string text) => m with { Editor = m.Editor.With(m.Editor.Text.SelectAll().Insert(text), out _) };
    private static Task<KilnModel> Save(KilnModel m) => Play(m, new SaveMsg());

    [Fact]
    public async Task Two_quick_toggles_written_in_the_other_order_leave_the_open_buffer_as_the_file()
    {
        File.WriteAllText(SettingsPath, "{ \"autocomplete\": true, \"cursorLine\": true }");
        var m = await Opened();
        var (a, first) = Step(m, new ToggleAutocompleteMsg());
        var (b, second) = Step(a, new ToggleCursorLineMsg());
        // The thread pool runs the second write first.
        b = await Run(b, second);
        b = await Run(b, first);
        Assert.Equal("{ \"autocomplete\": false, \"cursorLine\": false }", File.ReadAllText(SettingsPath));
        Assert.Equal(File.ReadAllText(SettingsPath), b.Editor.FullText);
        // Otherwise the next save turns a setting back on that the user turned off.
        b = await Save(b);
        Assert.False(b.StoredSettings.Autocomplete);
    }

    [Fact]
    public async Task A_file_deleted_outside_does_not_take_the_open_text_with_it()
    {
        const string mine = "// mine\n{ \"cursorLine\": true, \"maxRows\": 5, \"snippets\": { \"a\": { \"body\": \"SELECT 1\" } } }";
        File.WriteAllText(SettingsPath, mine);
        var m = await Opened();
        File.Delete(SettingsPath);
        m = await Play(m, new ToggleCursorLineMsg());
        Assert.Contains("// mine", m.Editor.FullText);
        Assert.Contains("SELECT 1", m.Editor.FullText);
    }

    [Fact]
    public async Task A_file_deleted_outside_comes_back_with_the_settings_in_force()
    {
        File.WriteAllText(SettingsPath, "{ \"history\": false, \"maxRows\": 5, \"cursorLine\": true }");
        var m = InMain();
        File.Delete(SettingsPath);
        m = await Play(m, new ToggleCursorLineMsg());
        var file = new SettingsStore(SettingsPath).Load(out _);
        Assert.Equal((m.StoredSettings.History, m.StoredSettings.MaxRows), (file.History, file.MaxRows));
    }

    [Fact]
    public async Task A_read_only_file_is_not_written()
    {
        if (OperatingSystem.IsWindows()) return;
        File.WriteAllText(SettingsPath, "{ \"cursorLine\": true }");
        File.SetUnixFileMode(SettingsPath, UnixFileMode.UserRead);
        var m = await Opened();
        m = await Play(m, new ToggleCursorLineMsg());
        Assert.Equal("{ \"cursorLine\": true }", File.ReadAllText(SettingsPath));
    }

    [Theory]
    [InlineData(0x2028)]
    [InlineData(0x85)]
    [InlineData(0x0C)]
    public async Task A_toggle_does_not_break_a_line_at_a_character_that_is_not_a_newline(int odd)
    {
        File.WriteAllText(SettingsPath, "{ \"cursorLine\": true }");
        var m = await Opened();
        // In a string, where U+2028 and U+0085 are valid JSON; a form feed is only valid in a comment.
        var typed = odd == 0x0C ? "{ \"cursorLine\": true } // a" + (char)odd + "b" : "{ \"cursorLine\": true, \"x\": \"a" + (char)odd + "b\" }";
        m = m with { Editor = m.Editor.With(m.Editor.Text.SelectAll().Insert(typed), out _) };
        Assert.Equal(typed, m.Editor.FullText);
        m = await Play(m, new ToggleCursorLineMsg());
        Assert.Equal(typed.Replace("true", "false", StringComparison.Ordinal), m.Editor.FullText);
    }

    [Fact]
    public async Task A_vim_selection_stays_on_its_text_when_kiln_changes_the_file()
    {
        File.WriteAllText(SettingsPath, "{ \"cursorLine\": true, \"other\": \"abcdef\" }");
        var m = await Opened();
        m = m with { Editor = m.Editor.WithVim(true) };
        var at = m.Editor.FullText.IndexOf("abcdef", StringComparison.Ordinal);
        m = m with { Editor = m.Editor.WithCursorAt(at) };
        foreach (var c in "vlll") m = Send(m, Char(c));
        m = await Play(m, new ToggleCursorLineMsg());
        m = Send(m, Char('d'));
        Assert.Equal("{ \"cursorLine\": false, \"other\": \"ef\" }", m.Editor.FullText);
    }

    [Fact]
    public async Task A_setting_changed_while_the_buffer_is_half_typed_survives_the_next_save()
    {
        File.WriteAllText(SettingsPath, "{ \"cursorLine\": true }");
        var m = WithText(await Opened(), "{ \"cursorLine\": true, ");
        m = await Play(m, new ToggleCursorLineMsg());
        Assert.False(m.StoredSettings.CursorLine);
        m = m with { Editor = m.Editor.With(m.Editor.Text.Insert("\"maxRows\": 5 }"), out _) };
        m = await Save(m);
        Assert.Equal(5, m.StoredSettings.MaxRows);
        Assert.False(m.StoredSettings.CursorLine);
    }

    [Fact]
    public async Task Two_windows_never_leave_half_a_file_or_lose_a_line_of_it()
    {
        var note = "// " + new string('x', 200_000);
        var text = note + "\n{ \"cursorLine\": true, \"vim\": false, \"mine\": 1 }";
        var errors = new System.Collections.Concurrent.ConcurrentBag<string>();
        File.WriteAllText(SettingsPath, text);
        var rounds = Rounds(20);
        async Task Window(string name)
        {
            var writer = new SettingsWriter { Patience = Unhurried };
            await Task.Yield();
            for (var i = 1; i <= rounds; i++)
            {
                try { if (writer.Write(SettingsPath, new(i, [name], i % 2 == 0 ? "true" : "false"), out var fault) is null) errors.Add("broken: " + fault); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { errors.Add(e.GetType().Name + ": " + e.Message.Replace(_dir, "")); }
                var now = "";
                try { now = File.ReadAllText(SettingsPath); } catch (IOException) { }
                if (now.Length < text.Length - 10) errors.Add("length " + now.Length);
            }
        }
        await Task.WhenAll(Task.Run(() => Window("cursorLine"), TestContext.Current.CancellationToken), Task.Run(() => Window("vim"), TestContext.Current.CancellationToken));
        var after = File.ReadAllText(SettingsPath);
        Assert.True(errors.IsEmpty && after.StartsWith(note, StringComparison.Ordinal) && SettingsText.Read(after).Fault is null,
            $"{errors.Count} errors; {string.Join("; ", errors.GroupBy(e => e).OrderByDescending(g => g.Count()).Take(6).Select(g => g.Count() + "x " + g.Key))}; ends with {after.Length} of {text.Length} characters");
    }

    [Fact]
    public async Task Ten_quick_toggles_in_any_order_leave_file_buffer_and_model_alike()
    {
        IMsg[] msgs = [new ToggleAutocompleteMsg(), new ToggleCursorLineMsg(), new ToggleVimClipboardMsg(), new ToggleExplorerMsg(), new ResizeExplorerMsg(2), new ToggleVimMsg()];
        var rounds = Rounds(100); var bad = 0; var badClean = 0; string? example = null;
        for (var seed = 0; seed < rounds; seed++)
        {
            var r = new Random(seed);
            File.WriteAllText(SettingsPath, "// c\n{\n  \"cursorLine\": true,\n  \"mine\": [1, 2]\n}\n");
            var m = await Opened();
            var writes = new List<ICmd>(); var replies = new List<IMsg>(); var log = new List<string>();
            for (var i = 0; i < 6; i++)
            {
                var msg = msgs[r.Next(msgs.Length)];
                (m, var cmd) = Step(m, msg); log.Add(msg.GetType().Name);
                if (cmd is not null) writes.Add(cmd);
                if (r.Next(3) == 0 && writes.Count > 0) { var k = r.Next(writes.Count); replies.AddRange(await Replies(writes[k])); writes.RemoveAt(k); log.Add("write" + k); }
                if (r.Next(3) == 0 && replies.Count > 0) { var k = r.Next(replies.Count); (m, _) = Step(m, replies[k]); replies.RemoveAt(k); log.Add("reply" + k); }
            }
            while (writes.Count > 0) { var k = r.Next(writes.Count); replies.AddRange(await Replies(writes[k])); writes.RemoveAt(k); log.Add("write" + k); }
            while (replies.Count > 0) { var k = r.Next(replies.Count); (m, _) = Step(m, replies[k]); replies.RemoveAt(k); log.Add("reply" + k); }
            var file = File.ReadAllText(SettingsPath);
            var none = new KilnSettings().Snippets;
            Assert.Equal(m.StoredSettings with { Snippets = none }, SettingsText.Read(file).Settings with { Snippets = none });
            if (m.Editor.FullText != file) { bad++; if (!m.Editor.IsDirty) badClean++; example ??= $"seed {seed}: {string.Join(",", log)}\nfile {file}\nbuffer {m.Editor.FullText}"; }
        }
        Assert.True(bad == 0, $"{bad} of {rounds} orders leave the buffer unlike the file, {badClean} of them marked clean\n{example}");
    }

    [Fact]
    public async Task A_symlink_to_a_file_in_a_folder_that_cannot_be_written_is_reported_and_kept()
    {
        if (OperatingSystem.IsWindows()) return;
        var store = Directory.CreateDirectory(Path.Combine(_dir, "store")).FullName;
        File.WriteAllText(Path.Combine(store, "s.json"), "{ \"cursorLine\": true }");
        File.CreateSymbolicLink(SettingsPath, Path.Combine(store, "s.json"));
        File.SetUnixFileMode(store, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        try
        {
            var m = await Opened();
            m = await Play(m, new ToggleCursorLineMsg());
            Assert.True(m.NoticeIsError);
            Assert.True(m.Editor.IsDirty);
            Assert.Equal("{ \"cursorLine\": true }", File.ReadAllText(SettingsPath));
            // Undoing the change makes it the file again.
            Assert.False(Send(m, new UndoMsg()).Editor.IsDirty);
        }
        finally { File.SetUnixFileMode(store, UnixFileMode.UserRead | UnixFileMode.UserExecute | UnixFileMode.UserWrite); }
    }

    [Fact]
    public async Task A_missing_folder_is_made_by_a_toggle_and_reported_by_a_save()
    {
        var dir = Path.Combine(_dir, "sub");
        var path = Path.Combine(dir, "settings.json");
        var m = await Opened(InMain() with { SettingsPath = path });
        Directory.Delete(dir, true);
        m = await Save(WithText(m, "{ \"maxRows\": 4 }"));
        Assert.True(m.NoticeIsError); Assert.True(m.Editor.IsDirty);
        m = await Play(m, new ToggleCursorLineMsg());
        Assert.True(File.Exists(path));
        Assert.Equal("{ \"maxRows\": 4, \"cursorLine\": false }", m.Editor.FullText);
    }

    [Fact]
    public async Task Settings_opened_and_saved_while_another_buffer_is_debugged_and_shows_a_module()
    {
        var m = InMain("declare @a int = 1;\nselect @a;");
        var state = Kiln.Data.Debugging.DebugState.Start(Kiln.Data.Debugging.DebugCompiler.Compile("declare @a int = 1;\nselect @a;").Program!, "1").State;
        var session = new Kiln.Debugging.DebugSession { State = state, Tag = "1", Lines = (1, 2), ScriptEditor = EditorState.Open(null, "script"), ShownModule = "m" };
        m = m with { Debugger = m.Debugger with { Session = session } };
        m = await Opened(m);
        Assert.Equal(2, m.Buffers.Count);
        Assert.False(m.Debugging);
        m = await Save(WithText(m, "{ \"vim\": true, \"vimClipboard\": false }"));
        m = Send(m, new SwitchBufferMsg(0));
        Assert.True(m.Debugging);
        Assert.Same(state, m.Debugger.Session!.State);
        Assert.NotNull(m.Debugger.Session.ScriptEditor!.Vim);
        Assert.False(m.Debugger.Session.ScriptEditor.VimClipboard);
    }

    [Fact]
    public async Task A_dirty_settings_buffer_comes_back_with_the_session_and_works()
    {
        File.WriteAllText(SettingsPath, "{ \"cursorLine\": true }");
        var store = new SessionStore(_dir);
        var m = await Opened(InMain() with { SessionFiles = store });
        m = WithText(m, "{ \"cursorLine\": true, \"maxRows\": 3 }");
        store.Save(m.SessionNow());
        var restored = SessionRestorer.Restore(store, out _)!;
        m = (InMain() with { SessionFiles = store }).WithRestored(restored);
        Assert.True(m.Editor.IsDirty);
        Assert.Equal(EditorLanguage.Json, m.Editor.Language);
        m = await Play(m, new ToggleCursorLineMsg());
        Assert.Equal("{ \"cursorLine\": false, \"maxRows\": 3 }", m.Editor.FullText);
        Assert.Equal("{ \"cursorLine\": false }", File.ReadAllText(SettingsPath));
        m = await Save(m);
        Assert.Equal(3, m.StoredSettings.MaxRows);
        Assert.False(m.Editor.IsDirty);
    }

    // Saves, edits, toggles and undo, with the writes and the replies held back. `inOrder`: the disk sees the writes in the order they were asked for.
    [Theory]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task Edits_saves_and_toggles_mixed_end_with_buffer_file_and_settings_alike(bool inOrder, bool oneSaveAtATime)
    {
        IMsg[] toggles = [new ToggleAutocompleteMsg(), new ToggleCursorLineMsg(), new ToggleVimClipboardMsg(), new ToggleExplorerMsg(), new ResizeExplorerMsg(2), new CycleDangerGuardMsg()];
        var rounds = Rounds(100);
        int cleanUnlike = 0, afterSave = 0, inForce = 0, reverted = 0; string? example = null;
        for (var seed = 0; seed < rounds; seed++)
        {
            var r = new Random(seed);
            File.WriteAllText(SettingsPath, "// c\n{\n  \"cursorLine\": true,\n  \"maxRows\": 1\n}\n");
            var m = await Opened();
            var writes = new List<ICmd>(); var replies = new List<IMsg>(); var log = new List<string>(); ICmd? saving = null;
            async Task Write(int k) { replies.AddRange(await Replies(writes[k])); writes.RemoveAt(k); log.Add("write" + k); }
            void Reply(int k) { (m, var c) = Step(m, replies[k]); log.Add("reply" + k + replies[k].GetType().Name); replies.RemoveAt(k); if (c is not null) writes.Add(c); }
            for (var i = 0; i < 9; i++)
            {
                ICmd? cmd = null;
                switch (r.Next(5))
                {
                    case 0: if (oneSaveAtATime && saving is not null && writes.Contains(saving)) break; (m, cmd) = Step(m, new SaveMsg()); saving = cmd; log.Add("save"); break;
                    case 1: { var line = m.Editor.Text.Lines.ToList().FindIndex(l => l.Contains("maxRows", StringComparison.Ordinal)); if (line >= 0) { var row = m.Editor.Text.Lines[line]; var at = row.IndexOf("\"maxRows\": ", StringComparison.Ordinal) + 11; m = m with { Editor = m.Editor.With((m.Editor.Text with { CursorRow = line, CursorCol = at }).Insert(r.Next(1, 9).ToString(System.Globalization.CultureInfo.InvariantCulture)), out _) }; log.Add("edit"); } break; }
                    default: var t = toggles[r.Next(toggles.Length)]; (m, cmd) = Step(m, t); log.Add(t.GetType().Name); break;
                }
                if (cmd is not null) writes.Add(cmd);
                if (r.Next(2) == 0 && writes.Count > 0) await Write(inOrder ? 0 : r.Next(writes.Count));
                if (r.Next(2) == 0 && replies.Count > 0) Reply(inOrder ? 0 : r.Next(replies.Count));
            }
            while (writes.Count + replies.Count > 0) { if (writes.Count > 0) await Write(inOrder ? 0 : r.Next(writes.Count)); if (replies.Count > 0) Reply(inOrder ? 0 : r.Next(replies.Count)); }
            var none = new KilnSettings().Snippets;
            var file = File.ReadAllText(SettingsPath);
            void Bad(ref int n, string what) { n++; example ??= $"seed {seed} {what}: {string.Join(",", log)}\nfile {file}\nbuffer {m.Editor.FullText}"; }
            if (!m.Editor.IsDirty && m.Editor.FullText != file) Bad(ref cleanUnlike, "clean but unlike the file");
            if (m.StoredSettings with { Snippets = none } != SettingsText.Read(file).Settings with { Snippets = none }) Bad(ref inForce, "in force unlike the file");
            var before = m.StoredSettings;
            m = await Save(m);
            file = File.ReadAllText(SettingsPath);
            if (m.Editor.IsDirty || m.Editor.FullText != file) Bad(ref afterSave, "unlike after a save");
            if (before with { Snippets = none, MaxRows = 0 } != m.StoredSettings with { Snippets = none, MaxRows = 0 }) Bad(ref reverted, "a save took back a toggle");
        }
        Assert.True(cleanUnlike + afterSave + inForce + reverted == 0, $"of {rounds}: {cleanUnlike} clean but unlike the file, {inForce} in force unlike the file, {afterSave} unlike after a save, {reverted} with a toggle taken back\n{example}");
    }

    [Fact]
    public async Task Two_windows_with_a_file_of_ordinary_size()
    {
        var rounds = Rounds(50);
        int broken = 0, failed = 0, lost = 0;
        for (var round = 0; round < rounds; round++)
        {
            File.WriteAllText(SettingsPath, SettingsText.Default);
            SettingsWriter a = new() { Patience = Unhurried }, b = new() { Patience = Unhurried };
            using var go = new Barrier(2);
            Task One(SettingsWriter w, string name, string raw) => Task.Run(() =>
            {
                go.SignalAndWait();
                try { w.Write(SettingsPath, new(1, [name], raw), out _); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Interlocked.Increment(ref failed); }
            }, TestContext.Current.CancellationToken);
            await Task.WhenAll(One(a, "vim", "true"), One(b, "confirmDangerous", "\"always\""));
            var reading = SettingsText.Read(File.Exists(SettingsPath) ? File.ReadAllText(SettingsPath) : "");
            if (reading.Fault is not null) broken++;
            else if (!reading.Settings.Vim || reading.Settings.ConfirmDangerous != DangerGuard.Always) lost++;
        }
        Assert.True(broken + failed + lost == 0, $"of {rounds} simultaneous pairs: {broken} left a broken file, {failed} failed, {lost} lost one of the changes");
    }

    [Fact]
    public async Task A_save_in_one_window_and_a_toggle_in_another_keep_the_text()
    {
        const string mine = "// mine\n{ \"maxRows\": 5, \"vim\": false }\n";
        var rounds = Rounds(50);
        int lostText = 0, failed = 0, lostToggle = 0; string? example = null;
        for (var round = 0; round < rounds; round++)
        {
            File.WriteAllText(SettingsPath, mine);
            SettingsWriter a = new() { Patience = Unhurried }, b = new() { Patience = Unhurried };
            using var go = new Barrier(2);
            var save = Task.Run(() => { go.SignalAndWait(); try { a.Save(SettingsPath, mine, 0); } catch (IOException) { Interlocked.Increment(ref failed); } }, TestContext.Current.CancellationToken);
            var toggle = Task.Run(() => { go.SignalAndWait(); try { b.Write(SettingsPath, new(1, ["cursorLine"], "false"), out _); } catch (IOException) { Interlocked.Increment(ref failed); } }, TestContext.Current.CancellationToken);
            await Task.WhenAll(save, toggle);
            var file = File.ReadAllText(SettingsPath);
            if (!file.Contains("// mine", StringComparison.Ordinal)) { lostText++; example ??= file; }
            else if (!file.Contains("cursorLine", StringComparison.Ordinal)) lostToggle++;
        }
        Assert.True(lostText + failed == 0, $"of {rounds}: {lostText} lost the user's text, {failed} failed, {lostToggle} lost the toggle; the file then: {example}");
    }

    [Fact]
    public async Task Insert_mode_goes_on_over_a_change_of_Kilns_and_undo_takes_everything_back()
    {
        const string text = "{\n  \"cursorLine\": true,\n  \"other\": \"ab\"\n}";
        File.WriteAllText(SettingsPath, text);
        var m = await Opened();
        m = m with { Editor = m.Editor.WithVim(true).WithCursorAt(text.IndexOf("ab", StringComparison.Ordinal)) };
        m = Type(m, "ix");
        m = await Play(m, new ToggleCursorLineMsg());
        m = await Play(m, new ToggleAutocompleteMsg());
        m = Send(Type(m, "y"), Key(ConsoleKey.Escape));
        Assert.Contains("\"xyab\"", m.Editor.FullText, StringComparison.Ordinal);
        for (var i = 0; i < 6; i++) m = Send(m, Char('u'));
        Assert.Equal(text, m.Editor.FullText);
        Assert.True(m.Editor.IsDirty);
    }

    // ── JSON in the places of a script ───────────────────────────────────────

    [Fact]
    public async Task Saving_a_script_under_a_json_name_while_it_is_debugged_keeps_the_session()
    {
        const string script = "declare @a int = 1;\nselect @a;";
        var m = InMain(script, Path.Combine(_dir, "a.sql"));
        var state = Kiln.Data.Debugging.DebugState.Start(Kiln.Data.Debugging.DebugCompiler.Compile(script).Program!, "1").State;
        m = m with { Debugger = m.Debugger with { Session = new Kiln.Debugging.DebugSession { State = state, Tag = "1", Lines = (1, 2) } } };
        m = Send(m, new Kiln.Debugging.ToggleBreakpointMsg());
        Assert.Single(m.Debugger.Breakpoints);
        m = await Play(m, new SavedMsg(Path.Combine(_dir, "a.json"), m.Editor.Version, m.ActiveId));
        Assert.True(m.Debugging);
        Assert.Single(m.Debugger.Breakpoints);
        m.View();
    }

    [Theory]
    [InlineData(":def dbo.T")] [InlineData(":format")] [InlineData(":run")] [InlineData(":debug")] [InlineData(":plan")] [InlineData(":snippets")] [InlineData(":expand")]
    public async Task No_ex_command_changes_or_runs_a_json_buffer(string ex)
    {
        var m = InMain("{ \"a\": 1 }", Path.Combine(_dir, "a.json"));
        m = m with { Editor = m.Editor.WithVim(true) };
        m = Type(Send(m, Key(ConsoleKey.Oem1, ':')), ex[1..]);
        m = await Play(m, Key(ConsoleKey.Enter, '\r'));
        Assert.Equal("{ \"a\": 1 }", m.Editor.FullText);
        Assert.Null(m.Run); Assert.Null(m.PendingRun); Assert.False(m.Debugging);
    }

    [Fact]
    public async Task Every_palette_command_leaves_the_text_of_the_settings_whole()
    {
        var m = await Opened();
        var entries = CommandPaletteState.From(KilnKeys.For(m.KeyContext, m.KeysInUse)).Entries;
        foreach (var e in entries)
        {
            var msg = await e.Command();
            if (msg is UndoMsg or RedoMsg or CutMsg or QuitRequestedMsg) continue;
            var next = Send(m, msg);
            next.View();
            // Those that change a setting change it in the text; nothing else has any business there.
            var json = next.AllBuffers.FirstOrDefault(b => b.Editor.Path == SettingsPath)?.Editor.FullText;
            if (json is not null) Assert.True(json == m.Editor.FullText || SettingsText.Read(json).Settings != m.StoredSettings, e.Description);
            if (json is not null) Assert.Empty(SettingsText.Read(json).Errors);
        }
    }

    // ── A change made while the text could not be read ───────────────────────

    [Fact]
    public async Task What_the_user_writes_about_a_setting_after_Kiln_changed_it_counts()
    {
        File.WriteAllText(SettingsPath, "{ \"cursorLine\": true, \"confirmDangerous\": \"prod\" }");
        var m = WithText(await Opened(), "{ \"cursorLine\": true, \"confirmDangerous\": \"prod\", ");
        m = await Play(m, new ToggleCursorLineMsg());
        m = await Play(m, new CycleDangerGuardMsg());
        m = await Save(WithText(m, "{ \"cursorLine\": true, \"confirmDangerous\": \"never\" }"));
        Assert.Equal("{ \"cursorLine\": false, \"confirmDangerous\": \"never\" }", File.ReadAllText(SettingsPath));
        Assert.Equal((false, DangerGuard.Never), (m.StoredSettings.CursorLine, m.StoredSettings.ConfirmDangerous));
        Assert.Equal("Saved and applied settings.json. Kept as changed in Kiln: cursorLine.", m.Notice);
        Assert.False(m.Editor.IsDirty);
        // Said once, and undone like any edit.
        m = await Save(WithText(m, "{ \"cursorLine\": true }"));
        Assert.True(m.StoredSettings.CursorLine);
        Assert.Equal("Saved and applied settings.json.", m.Notice);
    }

    [Fact]
    public async Task A_change_a_broken_file_refused_is_in_it_once_it_is_mended()
    {
        const string broken = "{\n  \"cursorLine\": true\n  \"maxRows\": 5\n}";
        File.WriteAllText(SettingsPath, broken);
        // Before the file is opened, and once more with it open.
        var m = await Play(InMain(), new ToggleCursorLineMsg());
        m = await Opened(m);
        m = await Play(m, new ToggleAutocompleteMsg());
        Assert.Equal(broken, File.ReadAllText(SettingsPath));
        m = await Save(WithText(m, broken.Replace("true", "true,", StringComparison.Ordinal)));
        Assert.Equal("{\n  \"cursorLine\": false,\n  \"maxRows\": 5,\n  \"autocomplete\": false\n}", File.ReadAllText(SettingsPath));
        Assert.Equal(File.ReadAllText(SettingsPath), m.Editor.FullText);
        Assert.Equal((false, false, 5), (m.StoredSettings.CursorLine, m.StoredSettings.Autocomplete, m.StoredSettings.MaxRows));
        Assert.EndsWith("Kept as changed in Kiln: cursorLine, autocomplete.", m.Notice);
    }

    [Fact]
    public async Task A_change_that_could_not_be_written_is_written_with_the_next()
    {
        File.WriteAllText(SettingsPath, "{ broken");
        var m = await Play(InMain(), new ToggleCursorLineMsg());
        Assert.True(m.NoticeIsError);
        File.WriteAllText(SettingsPath, "{ \"maxRows\": 5 }");
        await Play(m, new ToggleAutocompleteMsg());
        Assert.Equal("{ \"maxRows\": 5, \"cursorLine\": false, \"autocomplete\": false }", File.ReadAllText(SettingsPath));
    }

    [Fact]
    public async Task A_deleted_file_comes_back_as_it_was_saved_and_not_with_what_is_not()
    {
        File.WriteAllText(SettingsPath, "// mine\r\n{ \"cursorLine\": true }");
        var m = await Opened();
        m = WithText(m, "// mine\n{ \"cursorLine\": true, \"maxRows\": 5 }");
        File.Delete(SettingsPath);
        m = await Play(m, new ToggleCursorLineMsg());
        Assert.Equal("// mine\r\n{ \"cursorLine\": false }", File.ReadAllText(SettingsPath));
        Assert.Equal("// mine\n{ \"cursorLine\": false, \"maxRows\": 5 }", m.Editor.FullText);
        Assert.True(m.Editor.IsDirty);
    }

    [Fact]
    public async Task A_line_separator_in_a_string_goes_through_the_editor_unchanged()
    {
        const string text = "{ \"x\": \"a\u2028b\u0085c\" }";
        File.WriteAllText(SettingsPath, text);
        var m = await Opened();
        Assert.Single(m.Editor.Text.Lines);
        await Save(m);
        Assert.Equal(text, File.ReadAllText(SettingsPath));
    }
}
