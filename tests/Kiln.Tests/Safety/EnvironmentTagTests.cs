using ConsoleForge.Core;
using ConsoleForge.Styling;

using Kiln.Cli;
using Kiln.Connection;
using Kiln.Data.Connections;
using Kiln.Tests.Views;
using Kiln.Views;

using static Kiln.Tests.Buffers.BufferTests;
using static Kiln.Tests.Connections.BufferConnectionTests;

namespace Kiln.Tests.Safety;

/// <summary>The environment tag of a connection: where it comes from and what a buffer on it looks like.</summary>
public class EnvironmentTagTests
{
    internal static KilnModel Tagged(ConnectionEnvironment env, int width = 100, int height = 30) =>
        Connected() with
        {
            Opener = new SessionOpener(Local, "local", env),
            Width = width,
            Height = height,
            Info = new SessionInfo("srv", "Sales", 55),
            // The explorer would take the left edge of the screen, where the editor's border is looked at.
            StoredSettings = new Kiln.Settings.KilnSettings { Autocomplete = false, Explorer = new Kiln.Settings.ExplorerSettings { Visible = false } },
        };

    private static string[] Draw(KilnModel m) => TextScreen.Draw(m.View(), m.Width, m.Height);

    private static TextScreen Paint(KilnModel m) => TextScreen.Paint(m.View(), m.Width, m.Height, Theme.Adaptive);

    // ── Where the tag comes from ─────────────────────────────────────────────

    private static ParseResult Parse(string[] args, string? env = null) =>
        ArgumentParser.Parse(args, name => name == ArgumentParser.ConnectionVariable ? env : null);

    [Theory]
    [InlineData("prod", ConnectionEnvironment.Prod)]
    [InlineData("TEST", ConnectionEnvironment.Test)]
    [InlineData("dev", ConnectionEnvironment.Dev)]
    [InlineData("none", ConnectionEnvironment.None)]
    public void The_env_flag_tags_a_server_given_on_the_command_line(string word, ConnectionEnvironment expected)
    {
        var target = Parse(["-S", "db1", "--env", word]).Options!.ResolveTarget([])!;
        Assert.Equal(expected, target.Environment);
    }

    [Fact]
    public void The_env_flag_tags_the_connection_in_KILN_CONNECTION()
    {
        var target = Parse(["--env", "prod"], "Server=fromenv;Integrated Security=true").Options!.ResolveTarget([])!;
        Assert.Equal(ConnectionEnvironment.Prod, target.Environment);
    }

    [Fact]
    public void A_saved_connection_brings_its_tag_and_the_flag_overrides_it()
    {
        var profiles = new[] { new ConnectionProfile("live", "db", Environment: ConnectionEnvironment.Prod) };
        Assert.Equal(ConnectionEnvironment.Prod, Parse(["--profile", "live"]).Options!.ResolveTarget(profiles)!.Environment);
        Assert.Equal(ConnectionEnvironment.Test, Parse(["--profile", "live", "--env", "test"]).Options!.ResolveTarget(profiles)!.Environment);
        Assert.Equal(ConnectionEnvironment.None, Parse(["--profile", "live", "--env", "none"]).Options!.ResolveTarget(profiles)!.Environment);
        Assert.Equal(ConnectionEnvironment.Prod, ConnectionTarget.FromProfile(profiles[0]).Environment);
    }

    [Fact]
    public void A_connection_nobody_tagged_is_untagged()
    {
        Assert.Equal(ConnectionEnvironment.None, Parse(["-S", "db1"]).Options!.ResolveTarget([])!.Environment);
        Assert.Equal(ConnectionEnvironment.None, ConnectionTarget.FromConnectionString("Server=x;Integrated Security=true").Environment);
    }

    [Fact]
    public void The_env_flag_wants_a_known_word_and_a_connection_to_tag()
    {
        Assert.Contains("dev, test, prod or none", Parse(["-S", "x", "--env", "production"]).Error);
        Assert.Contains("needs a value", Parse(["--env"]).Error);
        Assert.Contains("--env tags a connection", Parse(["--env", "prod"]).Error);
        Assert.Contains("--env", ArgumentParser.Usage);
    }

    [Fact]
    public void The_tag_survives_the_target_taking_a_password()
    {
        var target = new ConnectionTarget("x", "Server=s;User Id=u", ConnectionEnvironment.Prod).WithPassword("pw");
        Assert.Equal(ConnectionEnvironment.Prod, target.Environment);
        Assert.DoesNotContain("pw", target.ToString());
    }

    [Fact]
    public void An_opener_hands_its_tag_to_the_target_and_can_be_retagged()
    {
        var opener = new SessionOpener(Local, "local", ConnectionEnvironment.Test);
        Assert.Equal(ConnectionEnvironment.Test, opener.Target.Environment);
        var prod = opener.WithEnvironment(ConnectionEnvironment.Prod);
        Assert.Equal(ConnectionEnvironment.Prod, prod.Environment);
        Assert.Equal(opener.Key, prod.Key);
        Assert.Equal("local", prod.Name);
    }

    [Fact]
    public void A_new_buffer_is_on_the_same_tagged_connection()
    {
        var two = NewBuffer(Tagged(ConnectionEnvironment.Prod));
        Assert.Equal(ConnectionEnvironment.Prod, two.Env);
    }

    // ── The connect form ─────────────────────────────────────────────────────

    [Fact]
    public void The_form_cycles_the_tag_and_builds_a_profile_with_it()
    {
        var form = Connection.ProfileForm.New() with { Name = new("p"), Server = new("s"), User = new("u"), Field = Connection.ProfileField.Environment };
        Assert.Equal(ConnectionEnvironment.None, form.Environment);
        var seen = new List<ConnectionEnvironment>();
        for (var i = 0; i < 5; i++)
        {
            form = form.HandleKey(new KeyMsg(ConsoleKey.RightArrow, null));
            seen.Add(form.Environment);
        }
        Assert.Equal([ConnectionEnvironment.Dev, ConnectionEnvironment.Test, ConnectionEnvironment.Prod, ConnectionEnvironment.None, ConnectionEnvironment.Dev], seen);
        form = form.HandleKey(new KeyMsg(ConsoleKey.LeftArrow, null));
        Assert.Equal(ConnectionEnvironment.None, form.Environment);
        form = form.HandleKey(new KeyMsg(ConsoleKey.Spacebar, ' '));
        Assert.Equal(ConnectionEnvironment.Dev, form.Environment);

        var profile = (form with { Environment = ConnectionEnvironment.Prod }).Build([]).Profile!;
        Assert.Equal(ConnectionEnvironment.Prod, profile.Environment);
    }

    [Fact]
    public void Editing_a_tagged_profile_shows_and_keeps_its_tag()
    {
        var original = new ConnectionProfile("live", "db", UserName: "u", Environment: ConnectionEnvironment.Prod);
        var form = Connection.ProfileForm.From(original, 0);
        Assert.Equal(ConnectionEnvironment.Prod, form.Environment);
        Assert.Equal(original, form.Build([original]).Profile);
        Assert.Equal(ConnectionEnvironment.None, (form with { Environment = ConnectionEnvironment.None }).Build([original]).Profile!.Environment);
    }

    [Fact]
    public void The_form_and_the_saved_list_draw_the_tag()
    {
        var profiles = new[] { new ConnectionProfile("live", "db1", "Sales", UserName: "u", Environment: ConnectionEnvironment.Prod), new ConnectionProfile("scratch", "db2") };
        var list = (KilnModel.Start(Connection.ConnectState.Choose(profiles), new Kiln.Editor.EditorState()) with { Width = 80, Height = 24 }).Relayout();
        var text = string.Join('\n', Draw(list));
        Assert.Contains("live  db1/Sales  [PROD]", text);
        Assert.Contains("scratch  db2", text);
        Assert.DoesNotContain("scratch  db2  [", text);

        var form = list with { Connect = list.Connect with { Phase = ConnectPhase.EditingProfile, Form = Connection.ProfileForm.From(profiles[0], 0) } };
        Assert.Contains("Env", string.Join('\n', Draw(form)));
        Assert.Contains("◂ PROD ▸", string.Join('\n', Draw(form)));
        var untagged = list with { Connect = list.Connect with { Phase = ConnectPhase.EditingProfile, Form = Connection.ProfileForm.From(profiles[1], 1) } };
        Assert.Contains("◂ none ▸", string.Join('\n', Draw(untagged)));
    }

    // ── What a tagged buffer looks like ──────────────────────────────────────

    [Theory]
    [InlineData(ConnectionEnvironment.Prod, "PROD")]
    [InlineData(ConnectionEnvironment.Test, "TEST")]
    [InlineData(ConnectionEnvironment.Dev, "DEV")]
    public void The_editor_title_carries_the_label_with_the_server_and_database(ConnectionEnvironment env, string label)
    {
        var top = Draw(Tagged(env))[0];
        Assert.Contains($" {label} ", top);
        Assert.Contains("srv · Sales", top);
        Assert.True(top.IndexOf(label, StringComparison.Ordinal) < top.IndexOf("srv · Sales", StringComparison.Ordinal));
    }

    [Fact]
    public void An_untagged_buffer_shows_no_label_and_keeps_its_old_title()
    {
        var top = Draw(Tagged(ConnectionEnvironment.None))[0];
        Assert.DoesNotContain("PROD", top);
        Assert.Contains(" srv · Sales ", top);
    }

    [Theory]
    [InlineData(ConnectionEnvironment.Prod)]
    [InlineData(ConnectionEnvironment.Test)]
    [InlineData(ConnectionEnvironment.Dev)]
    public void The_editor_border_takes_the_tags_colour_focused_or_not(ConnectionEnvironment env)
    {
        var m = Tagged(env);
        var expected = Theming.Env(env).Fg;
        Assert.NotNull(expected);
        var focused = Paint(m with { Focus = Kiln.Keys.Pane.Editor });
        Assert.Equal(expected, focused.StyleAt(0, 0).Fg);
        Assert.Equal(expected, focused.StyleAt(0, 5).Fg);
        var idle = Paint(m with { Focus = Kiln.Keys.Pane.Results });
        Assert.Equal(expected, idle.StyleAt(0, 0).Fg);
        // The results pane keeps the ordinary colours: only the editor is the connection's.
        Assert.Equal(Theming.FocusedBorder, idle.StyleAt(0, m.Layout.EditorRows).Fg);
    }

    [Fact]
    public void The_colours_are_the_themes_error_warning_and_success()
    {
        Assert.Equal(Theming.Error.Fg, Theming.Env(ConnectionEnvironment.Prod).Fg);
        Assert.Equal(Theming.Warning.Fg, Theming.Env(ConnectionEnvironment.Test).Fg);
        Assert.Equal(Theming.Success.Fg, Theming.Env(ConnectionEnvironment.Dev).Fg);
    }

    [Fact]
    public void The_focused_tagged_editor_is_drawn_with_a_heavier_line_so_focus_still_shows()
    {
        var m = Tagged(ConnectionEnvironment.Prod);
        Assert.StartsWith("┏", Draw(m with { Focus = Kiln.Keys.Pane.Editor })[0]);
        Assert.StartsWith("╭", Draw(m with { Focus = Kiln.Keys.Pane.Results })[0]);
    }

    [Fact]
    public void The_status_bar_names_the_tag_in_its_colour()
    {
        var m = Tagged(ConnectionEnvironment.Prod);
        Assert.StartsWith(" PROD · srv · Sales · spid 55", StatusBar.Left(m));
        var screen = Paint(m);
        var status = m.Height - 2;
        var col = Draw(m)[status].IndexOf("PROD", StringComparison.Ordinal);
        Assert.True(col >= 0);
        Assert.Equal(Theming.Error.Fg, screen.StyleAt(col, status).Fg);

        Assert.DoesNotContain("PROD", StatusBar.Left(Tagged(ConnectionEnvironment.None)));
        Assert.StartsWith(" TEST · ", StatusBar.Left(Tagged(ConnectionEnvironment.Test)));
    }

    [Fact]
    public void The_tab_strip_marks_a_tagged_buffer_even_when_it_is_not_in_front()
    {
        var prod = Tagged(ConnectionEnvironment.Prod);
        var two = NewBuffer(prod);
        // The second buffer is on a connection nobody tagged.
        two = two with { Opener = new SessionOpener(Local, "local") };
        var tabs = two.Tabs;
        Assert.Equal([ConnectionEnvironment.Prod, ConnectionEnvironment.None], tabs.Select(t => t.Env));
        var strip = BufferStrip.Plain(tabs, 80);
        Assert.Contains(" 1 [No Name] PROD ", strip);
        Assert.DoesNotContain("2 [No Name] PROD", strip);
        Assert.Contains("PROD", Draw(two)[0]);
        Assert.Equal(Theming.Error.Fg, BufferStrip.Build(tabs, 80).Spans.First(s => s.Text.Contains("PROD")).Style.Fg);
    }

    [Fact]
    public void A_tagged_buffer_behind_keeps_the_front_buffers_border_its_own()
    {
        var two = NewBuffer(Tagged(ConnectionEnvironment.Prod)) with { Opener = new SessionOpener(Local, "local") };
        var screen = Paint(two);
        Assert.Equal(Theming.FocusedBorder, screen.StyleAt(0, 0).Fg);
    }

    [Fact]
    public void The_label_outlasts_the_database_and_the_server_when_the_window_is_narrow()
    {
        var wide = Tagged(ConnectionEnvironment.Prod, width: 60);
        Assert.Contains("srv · Sales", Draw(wide)[0]);

        var longServer = wide with { Info = new SessionInfo("a-very-long-server-name.example.com", "Sales", 55) };
        var top = Draw(longServer)[0];
        Assert.Contains("PROD", top);
        Assert.DoesNotContain("a-very-long-server", top);
        Assert.Contains("Sales", top);

        var longBoth = wide with { Info = new SessionInfo("a-very-long-server-name.example.com", "a_really_long_database_name_that_does_not_fit_anywhere", 55) };
        top = Draw(longBoth)[0];
        Assert.Contains("PROD", top);
        Assert.DoesNotContain("really_long", top);
        Assert.EndsWith("┓", top);
    }

    // ── The pickers ──────────────────────────────────────────────────────────

    [Fact]
    public void The_connection_picker_shows_the_tag_of_each_choice()
    {
        var live = new ConnectionProfile("live", "db.example", "Sales", UserName: "app", Environment: ConnectionEnvironment.Prod);
        var scratch = new ConnectionProfile("scratch", "dev.example", UserName: "app");
        var m = Tagged(ConnectionEnvironment.Test) with { Connect = new ConnectState { Profiles = [live, scratch] } };
        var picker = Assert.IsType<PickerOverlay>(Send(m, Key(ConsoleKey.C, 'c', alt: true)).Overlay);
        var descriptions = picker.State.Entries.Select(e => e.Description).ToList();
        Assert.Equal("local  localhost  [TEST]", descriptions[0]);
        Assert.Equal("live  db.example/Sales  [PROD]", descriptions[1]);
        Assert.Equal("scratch  dev.example", descriptions[2]);
    }

    [Fact]
    public void The_buffer_list_shows_the_tag()
    {
        var two = NewBuffer(Tagged(ConnectionEnvironment.Prod));
        var text = string.Join('\n', Draw(Send(two, new BuffersMsg())));
        Assert.Contains("PROD", text[text.IndexOf("Buffers", StringComparison.Ordinal)..]);
    }

    [Fact]
    public void Saving_the_connection_keeps_the_tag_it_was_started_with()
    {
        var target = new ConnectionTarget("live", "Server=db;User Id=u;Password=pw", ConnectionEnvironment.Prod);
        var m = Tagged(ConnectionEnvironment.Prod) with { Connect = new ConnectState { Target = target } };
        m = Send(m, new SaveConnectionMsg());
        var overlay = (SaveProfileOverlay)m.Overlay!;
        m = Send(m, new KeyMsg(ConsoleKey.Enter, '\r'));
        Assert.Equal(ConnectionEnvironment.Prod, Assert.Single(m.Connect.Profiles).Environment);
        Assert.NotNull(overlay);
    }
}
