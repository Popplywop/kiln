using System.Text.Json;

using ConsoleForge.Core;

using Kiln.Cli;
using Kiln.Connection;
using Kiln.Data.Connections;
using Kiln.Editor;
using Kiln.Keys;
using Kiln.Session;
using Kiln.Settings;

using static Kiln.Tests.Extras.Models;

namespace Kiln.Tests.Workflow;

/// <summary>When the session is written, what goes into it, and what the model does with a restored one.</summary>
public sealed class SessionModelTests : IDisposable
{
    private const string Password = "Zx9!secret-pw";
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "kiln-sessmodel-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    private SessionStore Store() => new(_dir);

    private KilnModel InMain(string text = "", string? path = null, bool keep = true)
    {
        var m = (KilnModel.Start(new ConnectState(), EditorState.Open(path, text)) with
        {
            Screen = Screen.Main,
            Info = new SessionInfo("srv", "Sales", 55),
            Opener = new SessionOpener($"Server=srv;User Id=bob;Password={Password};TrustServerCertificate=true", "prod"),
        }).Relayout();
        return keep ? m with { SessionFiles = Store() } : m;
    }

    // Runs a command the way the loop would and returns what it replied with (a batch's replies, flattened).
    private static async Task<List<IMsg>> Play(ICmd? cmd)
    {
        var replies = new List<IMsg>();
        if (cmd is null) return replies;
        var msg = await cmd();
        if (msg is null) return replies;
        if (msg.GetType().GetProperty("Cmds")?.GetValue(msg) is IEnumerable<ICmd> inner)
            foreach (var c in inner) replies.AddRange(await Play(c));
        else
            replies.Add(msg);
        return replies;
    }

    // The framework's rate-limit message is internal; its key says whose delay it is.
    private static bool Schedules(ICmd? cmd) => Play(cmd).GetAwaiter().GetResult()
        .Any(m => m.GetType().Name == "RateLimitDispatchMsg" && (string?)m.GetType().GetProperty("Key")?.GetValue(m) == "kiln/session");

    // ── When ─────────────────────────────────────────────────────────────────

    [Fact]
    public void A_change_asks_for_a_write_after_the_delay_and_more_changes_meanwhile_ask_for_nothing_more()
    {
        var m = InMain("select 1");
        var (typed, cmd) = Step(m, Char('x'));
        Assert.True(typed.SessionSavePending);
        Assert.True(Schedules(cmd));

        var (again, cmd2) = Step(typed, Char('y'));
        Assert.True(again.SessionSavePending);
        Assert.False(Schedules(cmd2));
    }

    [Fact]
    public void The_cursor_moving_alone_does_not_ask_for_a_write()
    {
        var m = InMain("select 1");
        var (moved, cmd) = Step(m, Key(ConsoleKey.RightArrow));
        Assert.False(moved.SessionSavePending);
        Assert.False(Schedules(cmd));
    }

    [Fact]
    public void Opening_closing_switching_and_connecting_a_buffer_each_ask_for_a_write()
    {
        var m = InMain("select 1");
        Assert.True(Step(m, new NewBufferMsg()).Model.SessionSavePending);

        var two = Send(m, new NewBufferMsg()) with { SessionSavePending = false };
        Assert.True(Step(two, new SwitchBufferMsg(0)).Model.SessionSavePending);
        Assert.True(Step(two, new CloseBufferMsg()).Model.SessionSavePending);
        Assert.True(Step(two, new DatabaseChangedMsg("tempdb", two.ActiveId)).Model.SessionSavePending);
    }

    [Fact]
    public void Nothing_is_scheduled_without_a_store_with_the_setting_off_or_before_connecting()
    {
        Assert.False(Step(InMain("a", keep: false), Char('x')).Model.SessionSavePending);

        var off = InMain("a") with { StoredSettings = new KilnSettings { RestoreSession = false } };
        Assert.False(Step(off, Char('x')).Model.SessionSavePending);

        var connecting = InMain("a") with { Screen = Screen.Connect };
        Assert.False(connecting.KeepsSession && Step(connecting, new HighlightedMsg(0, [])).Model.SessionSavePending);
    }

    [Fact]
    public async Task When_the_delay_is_up_the_session_is_written_and_the_wait_starts_over()
    {
        var m = Send(InMain("select 1", "/work/a.sql"), Char('x'));
        var (due, cmd) = Step(m, new SessionDueMsg(DateTimeOffset.UnixEpoch));
        Assert.False(due.SessionSavePending);
        Assert.IsType<SessionSavedMsg>(Assert.Single(await Play(cmd)));

        var file = Store().Load(out _)!;
        Assert.Equal("/work/a.sql", Assert.Single(file.Buffers).Path);
        Assert.Equal("xselect 1", Store().ReadAutosave(m.ActiveId));
        Assert.True(Step(due, Char('y')).Model.SessionSavePending);
    }

    [Fact]
    public async Task A_write_that_cannot_happen_is_reported_not_thrown()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(Path.Combine(_dir, "autosave"), "in the way"); // a file where the directory has to be
        var m = Send(InMain("select 1"), Char('x'));
        var (_, cmd) = Step(m, new SessionDueMsg(DateTimeOffset.UnixEpoch));
        var failed = Assert.IsType<SessionSaveFailedMsg>(Assert.Single(await Play(cmd)));
        Assert.StartsWith("Could not save the session", Send(m, failed).Notice);
    }

    // ── What ─────────────────────────────────────────────────────────────────

    private static string AllFileText(string dir) =>
        string.Join('\n', Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).Select(File.ReadAllText));

    [Fact]
    public async Task No_password_reaches_a_file_not_even_that_of_a_connection_that_had_one()
    {
        var m = Send(InMain("select 1", "/work/a.sql"), Char('x'));
        // A second buffer on another SQL login, one that is only waiting to connect, and one on the launch connection's server.
        m = Send(m, new NewBufferMsg()) with
        {
            Opener = new SessionOpener($"Server=other;User Id=amy;Password={Password}2;Encrypt=false", "other"),
            Info = new SessionInfo("other", "master", 56),
        };
        var restored = SessionRestorer_RoundTrip(m);
        Assert.NotEmpty(restored);

        var (_, cmd) = Step(m, new SessionDueMsg(DateTimeOffset.UnixEpoch));
        await Play(cmd);

        var text = AllFileText(_dir);
        Assert.Contains("bob", text);
        Assert.DoesNotContain(Password, text);
        Assert.DoesNotContain("Password", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Pwd", text, StringComparison.OrdinalIgnoreCase);
    }

    // The session of the model as a restore would see it: what is written, read back as buffers.
    private List<Kiln.Buffers.ScriptBuffer> SessionRestorer_RoundTrip(KilnModel m)
    {
        Store().Save(m.SessionNow());
        return [.. SessionRestorer.Restore(Store(), out _)?.Buffers ?? []];
    }

    [Fact]
    public void Query_numbers_survive_a_restart_and_new_buffers_go_on_from_them()
    {
        var m = Send(Send(InMain("select 1"), new NewBufferMsg()), new NewBufferMsg());
        m = Send(Send(m, new SwitchBufferMsg(1)), new CloseBufferMsg());
        Store().Save(m.SessionNow());

        var back = InMain().WithRestored(SessionRestorer.Restore(Store(), out _)!);
        Assert.Equal(["[Query 1]", "[Query 3]"], back.Tabs.Select(t => t.Name));
        Assert.Equal("[Query 4]", Send(back, new NewBufferMsg()).Editor.DisplayName);
    }

    [Fact]
    public void The_session_holds_each_buffers_connection_database_cursor_and_the_active_one()
    {
        var m = Send(InMain("select 1\nselect 2", "/work/a.sql"), Key(ConsoleKey.DownArrow));
        m = Send(m, new NewBufferMsg());
        m = Send(m, new SwitchBufferMsg(0));

        var snapshot = m.SessionNow();
        Assert.Equal(0, snapshot.Active);
        var a = snapshot.Buffers[0].Entry;
        Assert.Equal("/work/a.sql", a.Path);
        Assert.Equal(1, a.CursorRow);
        Assert.Equal("Sales", a.Database);
        Assert.Equal("prod", a.Connection!.Name);
        Assert.Equal("srv", a.Connection.Server);
        Assert.Equal("bob", a.Connection.UserName);
        Assert.Equal(AuthenticationKind.SqlLogin, a.Connection.Authentication);
        Assert.Null(snapshot.Buffers[0].AutosaveText);
    }

    [Fact]
    public void A_relative_path_is_kept_as_an_absolute_one()
    {
        var m = InMain("select 1", "a.sql") with { WorkingDirectory = "/work/project" };
        Assert.Equal("/work/project/a.sql", m.SessionNow().Buffers[0].Entry.Path);
    }

    [Fact]
    public void Text_that_is_nowhere_else_is_kept_and_a_clean_file_buffer_is_not()
    {
        var clean = InMain("select 1", "/work/a.sql");
        Assert.Null(clean.SessionNow().Buffers[0].AutosaveText);

        var dirty = Send(clean, Char('x'));
        Assert.Equal("xselect 1", dirty.SessionNow().Buffers[0].AutosaveText!());

        var untitled = InMain("draft");
        Assert.Equal("draft", untitled.SessionNow().Buffers[0].AutosaveText!());

        Assert.Null(InMain("").SessionNow().Buffers[0].AutosaveText);
    }

    [Fact]
    public void The_text_is_kept_with_the_line_ending_the_file_uses()
    {
        var m = InMain("a\r\nb", "/work/a.sql");
        m = Send(m, Char('x'));
        Assert.Equal("xa\r\nb", m.SessionNow().Buffers[0].AutosaveText!());
    }

    // ── Quitting ─────────────────────────────────────────────────────────────

    [Fact]
    public async Task Quitting_with_unsaved_work_does_not_ask_and_writes_the_session_for_the_next_launch()
    {
        var m = Send(InMain("select 1", "/work/a.sql"), Char('x'));
        var (quit, cmd) = Step(m, new QuitRequestedMsg());
        Assert.Null(quit.Overlay);
        var replies = await Play(cmd);
        Assert.Contains(replies, r => r is QuitMsg);

        Assert.Equal("xselect 1", Store().ReadAutosave(m.ActiveId));
        Assert.Single(Store().Load(out _)!.Buffers);
    }

    [Fact]
    public void Without_a_kept_session_quitting_still_asks_about_unsaved_work()
    {
        var plain = Send(InMain("select 1", "/work/a.sql", keep: false), Char('x'));
        Assert.IsType<ConfirmUnsavedOverlay>(Send(plain, new QuitRequestedMsg()).Overlay);

        var off = Send(InMain("select 1", "/work/a.sql") with { StoredSettings = new KilnSettings { RestoreSession = false } }, Char('x'));
        Assert.IsType<ConfirmUnsavedOverlay>(Send(off, new QuitRequestedMsg()).Overlay);
    }

    [Fact]
    public async Task Closing_a_buffer_removes_its_autosave_at_the_next_write()
    {
        var m = Send(InMain("select 1"), new NewBufferMsg());
        m = Send(m, Char('z')); // the second buffer has text nowhere else
        await Play(Step(m, new SessionDueMsg(DateTimeOffset.UnixEpoch)).Cmd);
        Assert.True(File.Exists(Store().AutosavePath(m.ActiveId)));

        var closed = Send(Send(m, new CloseBufferMsg()), Key(ConsoleKey.D, 'd')); // discard
        await Play(Step(closed, new SessionDueMsg(DateTimeOffset.UnixEpoch)).Cmd);
        Assert.False(File.Exists(Store().AutosavePath(m.ActiveId)));
    }

    // ── The setting ──────────────────────────────────────────────────────────

    [Fact]
    public void Restoring_is_on_when_the_settings_file_says_nothing_and_off_when_it_says_false()
    {
        Assert.True(new KilnSettings().RestoreSession);
        var path = Path.Combine(_dir, "settings.json");
        Directory.CreateDirectory(_dir);
        File.WriteAllText(path, "{ \"restoreSession\": false }");
        Assert.False(new SettingsStore(path).Load(out _).RestoreSession);
        File.WriteAllText(path, "{ \"vim\": true }");
        Assert.True(new SettingsStore(path).Load(out _).RestoreSession);
    }

    [Fact]
    public async Task Turning_it_off_forgets_the_session_and_on_writes_it_again()
    {
        var m = Send(InMain("select 1", "/work/a.sql"), Char('x'));
        await Play(Step(m, new SessionDueMsg(DateTimeOffset.UnixEpoch)).Cmd);
        Assert.True(File.Exists(Store().SessionPath));

        var settingsPath = Path.Combine(_dir, "s", "settings.json");
        var (off, cmd) = Step(m with { SettingsPath = settingsPath }, new ToggleRestoreSessionMsg());
        Assert.False(off.StoredSettings.RestoreSession);
        Assert.False(off.KeepsSession);
        await Play(cmd);
        Assert.False(File.Exists(Store().SessionPath));
        Assert.False(new SettingsStore(settingsPath).Load(out _).RestoreSession);

        var (on, cmd2) = Step(off, new ToggleRestoreSessionMsg());
        Assert.True(on.KeepsSession);
        await Play(cmd2);
        Assert.True(File.Exists(Store().SessionPath));
    }

    [Fact]
    public void The_toggle_is_in_the_palette()
    {
        Assert.Contains(KilnKeys.For(InMain().KeyContext).Bindings, b => b.HelpDescription == "toggle session restore");
    }

    [Fact]
    public void The_ex_command_set_restore_turns_it_on_and_off()
    {
        var m = InMain("a") with { Editor = EditorState.Open(null, "a").WithVim(true), SettingsPath = Path.Combine(_dir, "settings.json") };
        var off = Run(m, "set norestore");
        Assert.False(off.StoredSettings.RestoreSession);
        Assert.True(Run(off, "set restore").StoredSettings.RestoreSession);
    }

    private static KilnModel Run(KilnModel m, string line)
    {
        m = line.Aggregate(Send(m, Key(ConsoleKey.Oem1, ':')), (acc, ch) => Send(acc, Key(ConsoleKey.A, ch)));
        return Send(m, Key(ConsoleKey.Enter, '\r'));
    }

    // ── The command line ─────────────────────────────────────────────────────

    [Fact]
    public void No_restore_is_a_launch_option_and_is_in_the_usage_text()
    {
        Assert.True(ArgumentParser.Parse(["--no-restore"], _ => null).Options!.NoRestore);
        Assert.False(ArgumentParser.Parse([], _ => null).Options!.NoRestore);
        Assert.Contains("--no-restore", ArgumentParser.Usage);
        Assert.True(ArgumentParser.Parse(["a.sql", "--no-restore"], _ => null).Options!.NoRestore);
    }

    // ── Restored buffers and their connections ───────────────────────────────

    private KilnModel Restored(params (string Name, string Server, string User)[] connections)
    {
        var snapshots = connections.Select((c, i) => new SessionBufferSnapshot(new SessionBuffer
        {
            Id = i + 1,
            Connection = new ConnectionProfile(c.Name, c.Server, "Sales", AuthenticationKind.SqlLogin, c.User, true),
            Database = "tempdb",
        }, 1, () => $"select {i + 1}")).ToList();
        Store().Save(new SessionSnapshot(0, snapshots));
        var restored = SessionRestorer.Restore(Store(), out _)!;
        return KilnModel.Start(new ConnectState(), new EditorState()).WithRestored(restored) with { SessionFiles = Store() };
    }

    [Fact]
    public void The_restored_buffers_are_open_with_the_active_one_in_front()
    {
        var m = Restored(("prod", "srv", "bob"), ("other", "other", "amy"));
        Assert.Equal(2, m.Buffers.Count);
        Assert.Equal("select 1", m.Editor.FullText);
        Assert.Equal(1, m.ActiveId);
        Assert.Equal(3, m.NextBufferId);
        Assert.NotNull(m.Deferred);
        Assert.Equal("select 2", m.Buffers[1].Editor.FullText);
    }

    [Fact]
    public void Buffers_on_the_launch_server_share_its_connection_and_the_others_keep_waiting()
    {
        var m = Restored(("prod", "srv", "bob"), ("same", "srv", "bob"), ("other", "other", "amy"));
        var launch = new SessionOpener($"Server=srv;User Id=bob;Password={Password};TrustServerCertificate=true", "prod");
        var connect = Connect(m, launch);

        Assert.Same(launch, connect.Opener);
        Assert.Null(connect.Deferred);
        Assert.Same(launch, connect.Buffers[1].Opener);
        Assert.Null(connect.Buffers[1].Deferred);
        Assert.Equal("tempdb", connect.Buffers[1].Info!.Database);
        Assert.Equal(0, connect.Buffers[1].Info!.Spid);
        Assert.Null(connect.Buffers[2].Opener);
        Assert.Equal("other", connect.Buffers[2].Deferred!.DisplayName);
    }

    [Fact]
    public void The_front_buffer_takes_the_launch_connection_whatever_it_was_on_before()
    {
        var m = Restored(("other", "other", "amy"));
        var launch = new SessionOpener("Server=srv;Integrated Security=true", "srv");
        var connect = Connect(m, launch);
        Assert.Same(launch, connect.Opener);
        Assert.Null(connect.Deferred);
    }

    private static KilnModel Connect(KilnModel m, SessionOpener opener)
    {
        var connecting = m with { Connect = m.Connect with { Phase = ConnectPhase.Connecting, Attempt = 1 } };
        return Send(connecting, new ConnectedMsg(1, null!, new SessionInfo("srv", "master", 60), null, opener));
    }

    [Fact]
    public void A_restored_buffer_on_another_server_asks_for_its_password_when_first_run()
    {
        var m = Restored(("other", "other", "amy"));
        var run = Send(m with { Screen = Screen.Main }, new RunScriptMsg());
        var overlay = Assert.IsType<ConnectPasswordOverlay>(run.Overlay);
        Assert.Equal("amy", overlay.Target.UserName);
        Assert.Equal("other", overlay.Target.DisplayName);
        Assert.Null(run.PendingRun);
    }

    [Fact]
    public void Entering_the_password_connects_the_buffer_and_forgets_that_it_was_waiting()
    {
        var m = Restored(("other", "other", "amy"));
        var run = Send(m with { Screen = Screen.Main }, new RunScriptMsg());
        var typed = Password.Aggregate(run, (acc, c) => Send(acc, Char(c)));
        var (connecting, cmd) = Step(typed, Key(ConsoleKey.Enter, '\r'));
        Assert.NotNull(connecting.Switching);
        Assert.NotNull(cmd);
        Assert.Null(connecting.Overlay);

        var opener = new SessionOpener($"Server=other;User Id=amy;Password={Password}", "other");
        var done = Send(connecting, new BufferSwitchedMsg(connecting.ActiveId, connecting.Switching!.Token, null!, new SessionInfo("other", "tempdb", 61), opener, null!));
        Assert.Null(done.Deferred);
        Assert.Same(opener, done.Opener);
    }

    [Fact]
    public void A_restored_integrated_buffer_connects_on_its_first_run_without_asking()
    {
        Store().Save(new SessionSnapshot(0, [new SessionBufferSnapshot(new SessionBuffer
        {
            Id = 1,
            Connection = new ConnectionProfile("win", "winsrv", "Sales", AuthenticationKind.WindowsIntegrated),
            Database = "tempdb",
        }, 1, () => "select 1")]));
        var m = KilnModel.Start(new ConnectState(), new EditorState()).WithRestored(SessionRestorer.Restore(Store(), out _)!) with { Screen = Screen.Main };

        var (run, cmd) = Step(m, new RunScriptMsg());
        Assert.Null(run.Overlay);
        Assert.NotNull(run.PendingRun);
        Assert.Null(run.Deferred);
        Assert.Equal("winsrv", run.Opener!.Server);
        Assert.NotNull(cmd); // opening the session
    }

    [Fact]
    public void A_new_buffer_made_from_a_waiting_one_waits_for_the_same_connection()
    {
        var m = Restored(("other", "other", "amy")) with { Screen = Screen.Main };
        var two = Send(m, new NewBufferMsg());
        Assert.Equal("other", two.Deferred!.DisplayName);
    }

    [Fact]
    public async Task A_waiting_buffer_keeps_its_connection_in_the_session_that_is_written_again()
    {
        var m = Restored(("other", "other", "amy"), ("prod", "srv", "bob")) with { Screen = Screen.Main };
        await Play(Step(m, new SessionDueMsg(DateTimeOffset.UnixEpoch)).Cmd);
        var file = Store().Load(out _)!;
        Assert.Equal(["other", "prod"], file.Buffers.Select(b => b.Connection!.Name));
        Assert.Equal("tempdb", file.Buffers[0].Database);
        Assert.DoesNotContain(Password, AllFileText(_dir));
    }

    [Fact]
    public void A_restored_dirty_buffer_is_dirty_in_the_tab_strip()
    {
        var m = Restored(("prod", "srv", "bob"));
        Assert.True(m.Tabs[0].Dirty);
    }

    [Fact]
    public void The_session_file_is_plain_readable_json()
    {
        var m = Send(InMain("select 1", "/work/a.sql"), Char('x'));
        Store().Save(m.SessionNow());
        using var doc = JsonDocument.Parse(File.ReadAllText(Store().SessionPath));
        Assert.Equal(1, doc.RootElement.GetProperty("version").GetInt32());
        Assert.Equal("/work/a.sql", doc.RootElement.GetProperty("buffers")[0].GetProperty("path").GetString());
        Assert.Equal("SqlLogin", doc.RootElement.GetProperty("buffers")[0].GetProperty("connection").GetProperty("authentication").GetString());
    }
}
