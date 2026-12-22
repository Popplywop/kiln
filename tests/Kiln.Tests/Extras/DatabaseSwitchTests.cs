// The integration tests pass no tokens of their own, see QueryRunnerTests.
#pragma warning disable xUnit1051

using ConsoleForge.Core;

using Kiln.Data.Catalog;
using Kiln.Editor;
using Kiln.Tests.Execution;

using static Kiln.Tests.Extras.Models;

namespace Kiln.Tests.Extras;

public class DatabaseSwitchTests
{
    private static readonly CatalogDatabase[] Databases =
    [
        new("master", "ONLINE", true, true),
        new("tempdb", "ONLINE", true, true),
        new("Sales", "ONLINE", true, false),
        new("Archive", "OFFLINE", true, false),
        new("Locked", "ONLINE", false, false),
        new("Hr", "ONLINE", true, false),
    ];

    private static KilnModel Model(bool vim = false) =>
        (KilnModel.Start(new Connection.ConnectState(), EditorState.Open(null, "select 1").WithVim(vim)) with
        {
            Screen = Screen.Main,
            Info = new SessionInfo("srv", "Hr", 55),
            // Never asked: the answers come in as messages.
            Catalog = new CatalogClient("Server=nowhere.invalid;User Id=u;Password=never-used;TrustServerCertificate=true"),
            Width = 120,
            Height = 40,
            // Autocomplete would read the schema alongside; these tests are about the switch's own commands.
            StoredSettings = new Kiln.Settings.KilnSettings { Autocomplete = false },
        }).Relayout();

    private static KilnModel Listed(KilnModel m) => Send(m, new DatabasesListedMsg(m.ActiveId, Databases, null));

    private static PickerOverlay Picker(KilnModel m) => Assert.IsType<PickerOverlay>(m.Overlay);

    // ── The list ─────────────────────────────────────────────────────────────

    [Fact]
    public void Ctrl_U_reads_the_databases_and_opens_the_picker_when_they_arrive()
    {
        var (reading, cmd) = Step(Model(), Key(ConsoleKey.U, 'u', ctrl: true));
        Assert.Null(reading.Overlay);
        Assert.NotNull(cmd);
        Assert.Equal("Reading databases…", reading.Notice);

        var picker = Picker(Listed(reading));
        Assert.Equal("Switch database", picker.Title);
        Assert.Equal(6, picker.State.Entries.Count);
    }

    [Fact]
    public void The_current_database_comes_first_marked_then_user_databases_then_system_ones_with_notes_on_the_unusable()
    {
        var entries = Picker(Listed(Model())).State.Entries;
        Assert.Equal(["Hr", "master", "tempdb", "Sales", "Archive", "Locked"], entries.Select(e => e.Description));
        Assert.Equal(["current", "system", "system", "user", "offline", "no access"], entries.Select(e => e.Key));
    }

    [Fact]
    public async Task The_list_is_filtered_by_typing_and_enter_asks_to_switch()
    {
        var m = Type(Listed(Model()), "sal");
        var state = Picker(m).State;
        Assert.Equal("Sales", Assert.Single(state.Matches).Description);

        var (after, cmd) = Step(m, Key(ConsoleKey.Enter));
        Assert.Null(after.Overlay);
        var msg = Assert.IsType<UseDatabaseMsg>(await cmd!());
        Assert.Equal("Sales", msg.Database);
    }

    [Fact]
    public void A_list_that_arrives_after_the_user_moved_on_is_dropped()
    {
        var m = Model();
        // Another buffer.
        Assert.Null(Send(m, new DatabasesListedMsg(m.ActiveId + 5, Databases, null)).Overlay);
        // Something else already open.
        var open = Send(m, new OpenPaletteMsg());
        Assert.IsType<PaletteOverlay>(Send(open, new DatabasesListedMsg(m.ActiveId, Databases, null)).Overlay);
    }

    [Fact]
    public void A_failed_read_is_an_error_in_the_status_bar()
    {
        var m = Send(Model(), new DatabasesListedMsg(1, [], "timeout"));
        Assert.Null(m.Overlay);
        Assert.True(m.NoticeIsError);
        Assert.Contains("timeout", m.Notice);
    }

    [Fact]
    public void It_needs_a_connection_and_no_query_running()
    {
        Assert.Contains("Not connected", Send(Model() with { Catalog = null }, new DatabasesMsg()).Notice);
        var running = Model() with { Run = new Running.RunState { Id = 1, Handle = new Running.RunHandle(), Script = "x", Started = default, Now = default } };
        var (after, cmd) = Step(running, new DatabasesMsg());
        Assert.Null(cmd);
        Assert.True(after.NoticeIsError);
    }

    // ── Switching ────────────────────────────────────────────────────────────

    [Fact]
    public void Choosing_a_database_changes_it_through_the_session_and_reports_which_buffer_it_was_for()
    {
        var m = Model();
        var (same, noCmd) = Step(m, new UseDatabaseMsg("hr"));
        Assert.Null(noCmd);
        Assert.Equal("Already using Hr", same.Notice);

        // A buffer that has not connected yet just records the database it will open in.
        var unopened = Model() with { Opener = new Connection.SessionOpener("Server=nowhere.invalid;User Id=u;Password=never-used;TrustServerCertificate=true") };
        var (set, cmd) = Step(unopened, new UseDatabaseMsg("Sales"));
        Assert.Null(cmd);
        Assert.Equal("Sales", set.Info!.Database);

        Assert.Contains("Not connected", Send(m, new UseDatabaseMsg("Sales")).Notice);
    }

    [Fact]
    public void A_database_that_cannot_be_entered_shows_the_servers_reason()
    {
        var m = Send(Model(), new UseFailedMsg("Cannot open database \"Archive\" requested by the login.", 1));
        Assert.True(m.NoticeIsError);
        Assert.Contains("Cannot open database", m.Notice);
        Assert.Equal("Hr", m.Info!.Database);
    }

    [Fact]
    public void The_switch_lands_in_the_buffer_it_was_asked_for_even_after_moving_to_another()
    {
        var m = Model();
        var first = m.ActiveId;
        m = Send(m, new NewBufferMsg());
        var after = Send(m, new DatabaseChangedMsg("Sales", first));
        // The buffer in front keeps its own database; the first one, behind, has the new one.
        Assert.Equal("Hr", after.Info!.Database);
        Assert.Equal("Sales", after.AllBuffers.Single(b => b.Id == first).Info!.Database);
    }

    // ── Where it is offered ──────────────────────────────────────────────────

    [Fact]
    public void Ctrl_U_belongs_to_the_picker_except_where_vim_or_the_plan_tab_use_it()
    {
        Assert.Equal("ctrl+u", Description(Model(), "switch database…"));
        // Vim's half page up: only the palette and :use.
        Assert.Equal("", Description(Model(vim: true), "switch database…"));
        var onPlan = Model() with { Focus = Keys.Pane.Results };
        Assert.Equal("ctrl+u", Description(onPlan, "switch database…"));
    }

    private static string Description(KilnModel m, string description) =>
        Assert.IsType<PaletteOverlay>(Send(m, new OpenPaletteMsg()).Overlay).State.Entries.Single(e => e.Description == description).Key;

    [Fact]
    public void Vim_colon_use_names_a_database_or_opens_the_picker()
    {
        var m = Model(vim: true);
        var (named, cmd) = Step(Ex(m, ":use [Sales]"), Key(ConsoleKey.Enter, '\r'));
        Assert.Contains("Not connected", named.Notice);

        var withSession = Model(vim: true) with { Opener = new Connection.SessionOpener("Server=nowhere.invalid;User Id=u;Password=never-used;TrustServerCertificate=true") };
        var set = Send(Ex(withSession, ":use Sales"), Key(ConsoleKey.Enter, '\r'));
        Assert.Equal("Sales", set.Info!.Database);
        Assert.Equal("Using Sales", set.Notice);

        var (reading, readCmd) = Step(Ex(m, ":use"), Key(ConsoleKey.Enter, '\r'));
        Assert.NotNull(readCmd);
        Assert.Equal("Reading databases…", reading.Notice);
        Assert.Null(cmd);
    }

    private static KilnModel Ex(KilnModel m, string line) => Type(m, line);

    // ── Against a server ─────────────────────────────────────────────────────

    [Fact]
    public async Task The_picker_lists_the_real_databases_and_switching_changes_the_session()
    {
        var connection = TestServer.ConnectionString();
        await using var session = await TestServer.OpenAsync();
        var m = Model() with
        {
            Session = session,
            Catalog = new CatalogClient(connection),
            Info = new SessionInfo(session.Server, session.Database, session.Spid),
        };
        var start = session.Database;

        var (reading, readCmd) = Step(m, new DatabasesMsg());
        var listed = await readCmd!().WaitAsync(TimeSpan.FromSeconds(30));
        var open = Send(reading, listed);
        var entries = Picker(open).State.Entries;
        Assert.Equal(start, entries[0].Description);
        Assert.Equal("current", entries[0].Key);
        Assert.Contains(entries, e => e.Description == "master");
        Assert.Contains(entries, e => e.Description == "tempdb");

        var target = start.Equals("tempdb", StringComparison.OrdinalIgnoreCase) ? "master" : "tempdb";
        var (switching, switchCmd) = Step(open, new UseDatabaseMsg(target));
        var changed = await switchCmd!().WaitAsync(TimeSpan.FromSeconds(30));
        var done = Send(switching, changed);
        Assert.Equal(target, done.Info!.Database);
        Assert.Equal($"Using {target}", done.Notice);
        Assert.Equal(target, session.Database);
    }

    [Fact]
    public async Task A_database_that_does_not_exist_is_refused_with_the_servers_message_and_the_session_stays_put()
    {
        await using var session = await TestServer.OpenAsync();
        var m = Model() with { Session = session, Info = new SessionInfo(session.Server, session.Database, session.Spid) };
        var before = session.Database;

        var (switching, cmd) = Step(m, new UseDatabaseMsg("NoSuchDatabase_" + Guid.NewGuid().ToString("N")));
        var failed = Send(switching, await cmd!().WaitAsync(TimeSpan.FromSeconds(30)));

        Assert.True(failed.NoticeIsError);
        Assert.StartsWith("Could not change database", failed.Notice);
        Assert.Equal(before, session.Database);
        Assert.Equal(before, failed.Info!.Database);
    }
}
