using ConsoleForge.Core;

using Kiln.Connection;
using Kiln.Data.Connections;
using Kiln.Editor;

using static Kiln.Tests.Buffers.BufferTests;
using static Kiln.Tests.Connections.BufferConnectionTests;
using static Kiln.Tests.Connections.ChangeConnectionTests;

namespace Kiln.Tests.Connections;

public class ConnectionPickerTests
{
    private static readonly ConnectionProfile Dev = new("dev", "dev.example", "Sales", AuthenticationKind.SqlLogin, "app");
    private static readonly ConnectionProfile Win = new("winbox", "win.example", null, AuthenticationKind.WindowsIntegrated);
    // The same login on the same server as the open "local" connection: one entry, not two.
    private static readonly ConnectionProfile Local = new("local", "localhost", null, AuthenticationKind.SqlLogin, "sa");

    private static KilnModel Model(bool vim = false, params ConnectionProfile[] profiles) =>
        Connected() with
        {
            Connect = new ConnectState { Profiles = profiles },
            Editor = EditorState.Open(null, "select 1").WithVim(vim),
        };

    private static PickerOverlay Picker(KilnModel m) => Assert.IsType<PickerOverlay>(m.Overlay);

    private static KilnModel Alt(KilnModel m, char c) => Send(m, Key(ConsoleKey.C, c, alt: true));

    // ── The list ─────────────────────────────────────────────────────────────

    [Fact]
    public void Alt_C_lists_the_current_connection_first_then_open_ones_then_saved_then_new()
    {
        var m = NewBuffer(Model(profiles: [Dev, Win]));
        m = m with { Opener = new SessionOpener(Loopback, "loop") };
        // Back on the first buffer, which is on "local".
        m = Send(m, new SwitchBufferMsg(0));

        var entries = Picker(Alt(m, 'c')).State.Entries;
        Assert.Equal(["current", "open", "saved", "saved", "new"], entries.Select(e => e.Key));
        Assert.Equal(["local  localhost", "loop  127.0.0.1", "dev  dev.example/Sales", "winbox  win.example", "New connection…"], entries.Select(e => e.Description));
        Assert.Equal("Change connection", Picker(Alt(m, 'c')).Title);
    }

    [Fact]
    public void A_saved_connection_that_is_the_one_open_is_listed_once()
    {
        var entries = Picker(Alt(Model(profiles: [Local, Dev]), 'c')).State.Entries;
        Assert.Equal(["local  localhost", "dev  dev.example/Sales", "New connection…"], entries.Select(e => e.Description));
    }

    [Fact]
    public async Task Typing_filters_and_enter_chooses_without_a_password_for_an_open_connection()
    {
        var m = Type(Alt(Model(profiles: [Dev]), 'c'), "local");
        var (chosen, cmd) = Step(m, Key(ConsoleKey.Enter));
        var msg = Assert.IsType<ConnectBufferMsg>(await cmd!());
        Assert.Equal("local", msg.Target.DisplayName);
        // The password typed at launch travels in the target; it is not asked for again.
        Assert.False(msg.Target.NeedsPassword);
        Assert.Null(chosen.Overlay);
    }

    [Fact]
    public void Alt_C_works_with_vim_keys_on_and_is_in_the_palette_with_its_key()
    {
        Assert.NotNull(Picker(Alt(Model(vim: true), 'c')));
        var palette = Assert.IsType<PaletteOverlay>(Send(Model(), new OpenPaletteMsg()).Overlay);
        Assert.Equal("alt+c", palette.State.Entries.Single(e => e.Description == "change connection…").Key);
    }

    [Fact]
    public void While_the_find_bar_is_open_Alt_C_stays_match_case_and_the_palette_still_offers_the_command()
    {
        var m = Send(Model(), new FindMsg());
        var toggled = Alt(m, 'c');
        Assert.Null(toggled.Overlay);
        Assert.True(toggled.Find!.Options.MatchCase);

        var palette = Assert.IsType<PaletteOverlay>(Send(m, new OpenPaletteMsg()).Overlay);
        Assert.Equal("", palette.State.Entries.Single(e => e.Description == "change connection…").Key);
    }

    [Fact]
    public void A_running_query_refuses_to_even_list()
    {
        var m = Alt(WithRun(Model()), 'c');
        Assert.Null(m.Overlay);
        Assert.True(m.NoticeIsError);
        Assert.Contains("query is running", m.Notice, StringComparison.Ordinal);
    }

    // ── Passwords ────────────────────────────────────────────────────────────

    [Fact]
    public void A_saved_sql_login_asks_for_its_password_and_connects_with_it_without_keeping_it()
    {
        var m = Model(profiles: [Dev]);
        var asked = Send(m, new ConnectBufferMsg(ConnectionTarget.FromProfile(Dev)));
        var prompt = Assert.IsType<ConnectPasswordOverlay>(asked.Overlay);
        Assert.Equal("app", prompt.Target.UserName);
        Assert.Null(asked.Switching);

        var typed = Type(asked, "s3cret");
        var (connecting, cmd) = Step(typed, Key(ConsoleKey.Enter, '\r'));
        Assert.Null(connecting.Overlay);
        Assert.Equal("dev", connecting.Switching!.Name);
        Assert.NotNull(cmd);
        // The password is in the command's target only: nothing the model shows or keeps holds it.
        Assert.DoesNotContain("s3cret", connecting.Notice, StringComparison.Ordinal);
        Assert.False(connecting.Connect.Password.Value.Length > 0);
    }

    [Fact]
    public void Esc_at_the_password_prompt_leaves_everything_as_it_was()
    {
        var asked = Send(Model(profiles: [Dev]), new ConnectBufferMsg(ConnectionTarget.FromProfile(Dev)));
        var back = Send(Type(asked, "oops"), Key(ConsoleKey.Escape));
        Assert.Null(back.Overlay);
        Assert.Null(back.Switching);
    }

    [Fact]
    public void Windows_sign_in_needs_no_password()
    {
        var (connecting, cmd) = Step(Model(profiles: [Win]), new ConnectBufferMsg(ConnectionTarget.FromProfile(Win)));
        Assert.Null(connecting.Overlay);
        Assert.Equal("winbox", connecting.Switching!.Name);
        Assert.NotNull(cmd);
    }

    // ── New connection ───────────────────────────────────────────────────────

    [Fact]
    public void New_connection_opens_the_form_which_returns_to_the_buffer_on_esc()
    {
        var picker = Alt(Model(profiles: [Dev]), 'c');
        var form = Send(picker, new NewConnectionMsg());

        Assert.Equal(Screen.Connect, form.Screen);
        Assert.Equal(ConnectPhase.EditingProfile, form.Connect.Phase);
        Assert.Equal(form.ActiveId, form.Connect.ReturnTo);
        Assert.Null(form.Overlay);

        var back = Send(Type(form, "abc"), Key(ConsoleKey.Escape));
        Assert.Equal(Screen.Main, back.Screen);
        Assert.Null(back.Connect.ReturnTo);
        Assert.Null(back.Connect.Form);
        Assert.Null(back.Switching);
        Assert.Equal("select 1", back.Editor.FullText);
        Assert.Single(back.Connect.Profiles);
    }

    [Fact]
    public void Saving_the_form_returns_to_the_buffer_saves_the_connection_and_connects_to_it()
    {
        var form = Send(Model(profiles: [Dev]), new NewConnectionMsg());
        // Name, then Server, then down past Database to the sign-in choice, which Right moves to Windows.
        form = Type(form, "box");
        form = Send(form, Key(ConsoleKey.Tab));
        form = Type(form, "box.example");
        form = Send(Send(form, Key(ConsoleKey.Tab)), Key(ConsoleKey.Tab));
        form = Send(form, Key(ConsoleKey.RightArrow));

        var (connecting, cmd) = Step(form, Key(ConsoleKey.Enter, '\r'));
        Assert.Equal(Screen.Main, connecting.Screen);
        Assert.Null(connecting.Connect.ReturnTo);
        Assert.Equal(["dev", "box"], connecting.Connect.Profiles.Select(p => p.Name));
        Assert.Equal(AuthenticationKind.WindowsIntegrated, connecting.Connect.Profiles[1].Authentication);
        Assert.Equal("box", connecting.Switching!.Name);
        Assert.NotNull(cmd);
    }

    [Fact]
    public void A_form_for_a_sql_login_goes_on_to_the_password_prompt()
    {
        var form = Send(Model(), new NewConnectionMsg());
        form = Type(form, "x");
        form = Send(form, Key(ConsoleKey.Tab));
        form = Type(form, "x.example");
        // Sign in stays SQL login: down to User, which a login needs.
        form = Send(Send(Send(form, Key(ConsoleKey.Tab)), Key(ConsoleKey.Tab)), Key(ConsoleKey.Tab));
        form = Type(form, "me");
        var done = Send(form, Key(ConsoleKey.Enter, '\r'));

        Assert.Equal(Screen.Main, done.Screen);
        Assert.IsType<ConnectPasswordOverlay>(done.Overlay);
    }

    [Fact]
    public void A_background_run_still_streams_into_its_buffer_while_the_form_is_up()
    {
        // Buffer 1 runs a query; buffer 2 is in front and opens the form.
        var running = NewBuffer(WithRun(Model()));
        var form = Send(running, new NewConnectionMsg());
        Assert.Equal(Screen.Connect, form.Screen);

        var columns = new Data.Execution.ColumnInfo[] { new(0, "n", "int", 4, 10, 0, false) };
        var after = Send(Send(form, new QueryEventMsg(1, new Data.Execution.ResultSetStarted(0, 0, columns))), new WindowResizeMsg(100, 30));
        Assert.Equal(Screen.Connect, after.Screen);
        Assert.Equal(100, after.Width);
        Assert.Single(after.AllBuffers[0].Results.Sets);
    }

    [Fact]
    public void Ctrl_C_in_the_form_does_not_quit_and_Ctrl_Q_asks_about_unsaved_buffers()
    {
        var form = Send(Type(Model(), "x"), new NewConnectionMsg());
        var (same, cmd) = Step(form, Key(ConsoleKey.C, 'c', ctrl: true));
        Assert.Equal(Screen.Connect, same.Screen);
        Assert.Null(cmd);

        var dirty = Send(Send(Type(Model(), "x"), new NewConnectionMsg()), Key(ConsoleKey.Q, 'q', ctrl: true));
        Assert.Equal(Screen.Main, dirty.Screen);
        Assert.IsType<ConfirmUnsavedOverlay>(dirty.Overlay);
    }

    // ── Vim ──────────────────────────────────────────────────────────────────

    [Fact]
    public void Colon_connect_opens_the_list()
    {
        var m = Send(Type(Model(vim: true), ":connect"), Key(ConsoleKey.Enter, '\r'));
        Assert.IsType<PickerOverlay>(m.Overlay);
    }

    [Fact]
    public void Colon_connect_with_a_name_goes_to_that_connection()
    {
        var m = Model(vim: true, profiles: [Win, Dev]);
        var (connecting, cmd) = Step(Type(m, ":connect winbox"), Key(ConsoleKey.Enter, '\r'));
        Assert.Equal("winbox", connecting.Switching!.Name);
        Assert.NotNull(cmd);

        // A part of the name will do; a SQL login is asked for its password.
        var asked = Send(Type(m, ":connect de"), Key(ConsoleKey.Enter, '\r'));
        Assert.IsType<ConnectPasswordOverlay>(asked.Overlay);

        var none = Send(Type(m, ":connect nope"), Key(ConsoleKey.Enter, '\r'));
        Assert.True(none.NoticeIsError);
        Assert.Contains("No connection matches nope", none.Notice, StringComparison.Ordinal);
    }

    [Fact]
    public void Colon_connect_is_refused_while_a_query_runs()
    {
        var m = WithRun(Model(vim: true, profiles: [Win]));
        var refused = Send(Type(m, ":connect winbox"), Key(ConsoleKey.Enter, '\r'));
        Assert.Null(refused.Switching);
        Assert.True(refused.NoticeIsError);
    }
}
