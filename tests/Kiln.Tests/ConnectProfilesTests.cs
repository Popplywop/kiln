using ConsoleForge.Core;

using Kiln.Connection;
using Kiln.Data.Connections;
using Kiln.Data.Execution;
using Kiln.Editor;

namespace Kiln.Tests;

public sealed class ConnectProfilesTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "kiln-tests-" + Guid.NewGuid().ToString("N"));
    private string ProfilesPath => Path.Combine(_dir, "connections.json");

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    private static readonly ConnectionProfile[] Saved = [new("dev", "localhost", "master", AuthenticationKind.SqlLogin, "sa", true), new("prod", "db", UserName: "app")];

    private KilnModel OnConnect(params ConnectionProfile[] profiles) =>
        (KilnModel.Start(ConnectState.Choose(profiles), new EditorState()) with { ProfilesPath = ProfilesPath }).Relayout();

    private static KilnModel Send(KilnModel m, IMsg msg) => (KilnModel)m.Update(msg).Model;

    private static (KilnModel Model, ICmd? Cmd) Step(KilnModel m, IMsg msg)
    {
        var (model, cmd) = m.Update(msg);
        return ((KilnModel)model, cmd);
    }

    private static KeyMsg Key(ConsoleKey key, char? c = null) => new(key, c);

    private static KilnModel Type(KilnModel m, string text) =>
        text.Aggregate(m, (acc, ch) => Send(acc, Key(ConsoleKey.A, ch)));

    private static async Task<IMsg> Run(ICmd? cmd) => await cmd!();

    // ── Add ──────────────────────────────────────────────────────────────────

    [Fact]
    public async Task N_opens_an_empty_form_and_Enter_saves_a_new_profile_to_disk()
    {
        var m = Send(OnConnect(Saved), Key(ConsoleKey.N, 'n'));
        Assert.Equal(ConnectPhase.EditingProfile, m.Connect.Phase);
        m = Send(Type(m, "test"), Key(ConsoleKey.Tab));
        m = Type(m, "srv1,1444");
        m = Send(m, Key(ConsoleKey.Tab));
        m = Type(m, "Sales");
        m = Send(m, Key(ConsoleKey.Tab));                      // sign-in
        m = Send(m, Key(ConsoleKey.RightArrow));                // windows integrated
        var (saved, cmd) = Step(m, Key(ConsoleKey.Enter, '\r'));

        Assert.Equal(ConnectPhase.ChoosingProfile, saved.Connect.Phase);
        Assert.Null(saved.Connect.Form);
        Assert.Equal(["dev", "prod", "test"], saved.Connect.Profiles.Select(p => p.Name));
        Assert.Equal(2, saved.Connect.ProfileList.SelectedIndex); // the new one is selected
        Assert.Contains("Saved 'test'", saved.Connect.Note);

        Assert.IsType<ProfilesSavedMsg>(await Run(cmd));
        var onDisk = new ProfileStore(ProfilesPath).Load();
        Assert.Equal(new ConnectionProfile("test", "srv1,1444", "Sales", AuthenticationKind.WindowsIntegrated), onDisk[2]);
    }

    [Fact]
    public void A_form_with_a_mistake_stays_open_and_says_why()
    {
        var m = Send(OnConnect(), Key(ConsoleKey.N, 'n'));
        var (stuck, cmd) = Step(m, Key(ConsoleKey.Enter, '\r'));
        Assert.Null(cmd);
        Assert.Equal(ConnectPhase.EditingProfile, stuck.Connect.Phase);
        Assert.Equal("Give the connection a name.", stuck.Connect.Form!.Error);
        Assert.Null(Send(stuck, Key(ConsoleKey.A, 'x')).Connect.Form!.Error); // typing clears it
    }

    [Fact]
    public void Escape_leaves_the_form_without_saving()
    {
        var m = Send(Type(Send(OnConnect(Saved), Key(ConsoleKey.N, 'n')), "x"), Key(ConsoleKey.Escape));
        Assert.Equal(ConnectPhase.ChoosingProfile, m.Connect.Phase);
        Assert.Equal(2, m.Connect.Profiles.Count);
    }

    [Fact]
    public void With_no_saved_connections_n_still_adds_one()
    {
        var m = Send(OnConnect(), Key(ConsoleKey.N, 'n'));
        Assert.Equal(ConnectPhase.EditingProfile, m.Connect.Phase);
        Assert.Equal(ConnectPhase.ChoosingProfile, Send(m, Key(ConsoleKey.Escape)).Connect.Phase); // back to the empty list, not stuck
    }

    [Fact]
    public void Ctrl_C_in_the_form_does_not_quit_but_Ctrl_Q_does()
    {
        var m = Send(OnConnect(Saved), Key(ConsoleKey.N, 'n'));
        Assert.Null(Step(m, new KeyMsg(ConsoleKey.C, null, false, false, true)).Cmd);
        Assert.NotNull(Step(m, new KeyMsg(ConsoleKey.Q, null, false, false, true)).Cmd);
    }

    // ── Edit ─────────────────────────────────────────────────────────────────

    [Fact]
    public async Task E_edits_the_selected_profile_in_place()
    {
        var m = Send(OnConnect(Saved), Key(ConsoleKey.DownArrow));
        m = Send(m, Key(ConsoleKey.E, 'e'));
        Assert.Equal("prod", m.Connect.Form!.Name.Value);
        Assert.Equal(1, m.Connect.Form.Index);

        m = Send(m, Key(ConsoleKey.Tab));
        m = Send(m, Key(ConsoleKey.Tab)); // database
        m = Type(m, "Orders");
        var (saved, cmd) = Step(m, Key(ConsoleKey.Enter, '\r'));
        Assert.Equal(2, saved.Connect.Profiles.Count);
        Assert.Equal("Orders", saved.Connect.Profiles[1].Database);
        Assert.Equal("app", saved.Connect.Profiles[1].UserName);
        await Run(cmd);
        Assert.Equal("Orders", new ProfileStore(ProfilesPath).Load()[1].Database);
    }

    [Fact]
    public void Renaming_onto_another_profile_is_refused()
    {
        var m = Send(OnConnect(Saved), Key(ConsoleKey.E, 'e'));
        m = m with { Connect = m.Connect with { Form = m.Connect.Form! with { Name = new TextInputState("PROD") } } };
        var stuck = Send(m, Key(ConsoleKey.Enter, '\r'));
        Assert.Equal(ConnectPhase.EditingProfile, stuck.Connect.Phase);
        Assert.Contains("already a connection", stuck.Connect.Form!.Error);
    }

    // ── Delete ───────────────────────────────────────────────────────────────

    [Fact]
    public async Task D_asks_and_Y_deletes_and_writes_the_list()
    {
        var m = Send(OnConnect(Saved), Key(ConsoleKey.D, 'd'));
        Assert.Equal(ConnectPhase.ConfirmingDelete, m.Connect.Phase);
        Assert.Equal(2, m.Connect.Profiles.Count);

        var (gone, cmd) = Step(m, Key(ConsoleKey.Y, 'y'));
        Assert.Equal(ConnectPhase.ChoosingProfile, gone.Connect.Phase);
        Assert.Equal(["prod"], gone.Connect.Profiles.Select(p => p.Name));
        Assert.Equal(0, gone.Connect.ProfileList.SelectedIndex);
        await Run(cmd);
        Assert.Equal(["prod"], new ProfileStore(ProfilesPath).Load().Select(p => p.Name));
    }

    [Fact]
    public void Declining_or_escaping_keeps_the_profile_and_deleting_the_last_one_leaves_an_empty_list()
    {
        var m = Send(OnConnect(Saved), Key(ConsoleKey.D, 'd'));
        Assert.Equal(2, Send(m, Key(ConsoleKey.N, 'n')).Connect.Profiles.Count);
        Assert.Equal(2, Send(m, Key(ConsoleKey.Escape)).Connect.Profiles.Count);
        Assert.Equal(m, Send(m, Key(ConsoleKey.Q, 'q')));

        var last = Send(Send(OnConnect(Saved[0]), Key(ConsoleKey.D, 'd')), Key(ConsoleKey.Y, 'y'));
        Assert.Empty(last.Connect.Profiles);
        Assert.Equal(ConnectPhase.ChoosingProfile, last.Connect.Phase);
    }

    [Fact]
    public void E_and_D_do_nothing_without_profiles()
    {
        var m = OnConnect();
        Assert.Equal(ConnectPhase.ChoosingProfile, Send(m, Key(ConsoleKey.E, 'e')).Connect.Phase);
        Assert.Equal(ConnectPhase.ChoosingProfile, Send(m, Key(ConsoleKey.D, 'd')).Connect.Phase);
    }

    [Fact]
    public void A_failed_write_is_reported_on_the_connect_screen()
    {
        var m = Send(OnConnect(Saved), new ProfilesSaveFailedMsg("disk full"));
        Assert.True(m.Connect.NoteIsError);
        Assert.Equal("Could not save connections: disk full", m.Connect.Note);
    }

    [Fact]
    public async Task The_command_reports_a_write_that_cannot_happen()
    {
        // A file where the directory should be.
        Directory.CreateDirectory(_dir);
        var blocker = Path.Combine(_dir, "file");
        File.WriteAllText(blocker, "x");
        var msg = await Commands.SaveProfiles(Path.Combine(blocker, "connections.json"), Saved)();
        Assert.IsType<ProfilesSaveFailedMsg>(msg);
    }

    // ── Save the connection in use ───────────────────────────────────────────

    private KilnModel Connected(string connectionString, string database = "master") =>
        (KilnModel.Start(ConnectState.For(ConnectionTarget.FromConnectionString(connectionString), Saved), new EditorState()) with
        {
            ProfilesPath = ProfilesPath,
            Screen = Screen.Main,
            Info = new SessionInfo("host", database, 55),
        }).Relayout();

    [Fact]
    public async Task Saving_the_connection_in_use_keeps_no_password_anywhere()
    {
        const string secret = "S3cr3t!pw-for-the-test";
        var m = Connected($"Server=db.example.com,1444;Database=Orders;User Id=app;Password={secret};TrustServerCertificate=true", database: "Sales");
        m = Send(m, new SaveConnectionMsg());
        var prompt = Assert.IsType<SaveProfileOverlay>(m.Overlay);
        Assert.Equal("db.example.com,1444", prompt.Name.Value); // the display name is suggested

        m = Send(m with { Overlay = prompt with { Name = new TextInputState("") } }, Key(ConsoleKey.Enter, '\r'));
        Assert.Equal("Give the connection a name.", ((SaveProfileOverlay)m.Overlay!).Error);
        m = Type(Send(m, Key(ConsoleKey.A, 'x')) with { Overlay = new SaveProfileOverlay(new TextInputState()) }, "orders-app");
        var (saved, cmd) = Step(m, Key(ConsoleKey.Enter, '\r'));

        Assert.Null(saved.Overlay);
        var added = saved.Connect.Profiles[^1];
        Assert.Equal(new ConnectionProfile("orders-app", "db.example.com,1444", "Sales", AuthenticationKind.SqlLogin, "app", true, EncryptMode.Mandatory, "Kiln"), added);
        Assert.DoesNotContain(secret, saved.Notice);

        Assert.IsType<ProfilesSavedMsg>(await Run(cmd));
        var text = File.ReadAllText(ProfilesPath);
        Assert.DoesNotContain(secret, text);
        Assert.DoesNotContain("assword", text);
        Assert.Contains("orders-app", text);
    }

    [Fact]
    public void A_name_already_taken_is_refused_in_the_prompt()
    {
        var m = Send(Connected("Server=s;Integrated Security=true"), new SaveConnectionMsg());
        m = m with { Overlay = new SaveProfileOverlay(new TextInputState("DEV")) };
        var stuck = Send(m, Key(ConsoleKey.Enter, '\r'));
        Assert.Contains("already a connection named 'DEV'", ((SaveProfileOverlay)stuck.Overlay!).Error);
        Assert.Null(Send(m, Key(ConsoleKey.Escape)).Overlay);
    }

    [Fact]
    public void Saving_the_connection_is_in_the_palette_and_needs_a_connection()
    {
        var entries = Assert.IsType<PaletteOverlay>(Send(Connected("Server=s;Integrated Security=true"), new OpenPaletteMsg()).Overlay).State.Entries;
        Assert.Contains(entries, e => e.Description == "save connection as profile");

        var none = (KilnModel.Start(new ConnectState(), new EditorState()) with { Screen = Screen.Main }).Relayout();
        var said = Send(none, new SaveConnectionMsg());
        Assert.Null(said.Overlay);
        Assert.True(said.NoticeIsError);
    }
}
