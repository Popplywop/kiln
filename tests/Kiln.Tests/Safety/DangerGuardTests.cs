using ConsoleForge.Core;

using Kiln.Connection;
using Kiln.Data.Connections;
using Kiln.Data.Execution;
using Kiln.Data.Scripting;
using Kiln.Editor;
using Kiln.Settings;
using Kiln.Tests.Views;

using static Kiln.Tests.Buffers.BufferTests;
using static Kiln.Tests.Connections.BufferConnectionTests;
using static Kiln.Tests.Connections.ChangeConnectionTests;

namespace Kiln.Tests.Safety;

/// <summary>The guard that asks before a statement destroys data: when it asks, what it lists, and what each answer does.</summary>
public class DangerGuardTests
{
    private const string Delete = "DELETE FROM dbo.Orders";

    private static KilnModel On(ConnectionEnvironment env, string text = Delete, DangerGuard? setting = null)
    {
        var m = WithSession(out _);
        return m with
        {
            Editor = EditorState.Open(null, text),
            Opener = new SessionOpener(Local, "local", env),
            StoredSettings = new KilnSettings { Autocomplete = false, ConfirmDangerous = setting ?? DangerGuard.Prod },
            Width = 120,
            Height = 30,
        };
    }

    private static ConfirmDangerousOverlay Asked(KilnModel m) => Assert.IsType<ConfirmDangerousOverlay>(m.Overlay);

    private static string Screen(KilnModel m) => string.Join('\n', TextScreen.Draw(m.View(), m.Width, m.Height));

    private static KilnModel Ex(KilnModel m, string command) =>
        Send(Type(Send(m with { Editor = m.Editor.WithVim(true) }, Key(ConsoleKey.Oem1, ':')), command[1..]), Key(ConsoleKey.Enter, '\r'));

    // ── When it asks ─────────────────────────────────────────────────────────

    [Fact]
    public void On_a_prod_connection_F5_asks_before_anything_runs()
    {
        var (m, cmd) = Step(On(ConnectionEnvironment.Prod), Key(ConsoleKey.F5));
        var asked = Asked(m);
        Assert.Null(m.Run);
        Assert.Null(cmd);
        var found = Assert.Single(asked.Statements);
        Assert.Equal((DangerKind.DeleteWithoutWhere, 1, Delete), (found.Kind, found.Line, found.Text));
        Assert.Equal(Delete, asked.Request.Script);
    }

    [Theory]
    [InlineData(ConnectionEnvironment.None)]
    [InlineData(ConnectionEnvironment.Dev)]
    [InlineData(ConnectionEnvironment.Test)]
    public void By_default_other_connections_run_it_without_asking(ConnectionEnvironment env)
    {
        var m = Send(On(env), new RunScriptMsg());
        Assert.Null(m.Overlay);
        Assert.NotNull(m.Run);
    }

    [Theory]
    [InlineData(ConnectionEnvironment.None, true)]
    [InlineData(ConnectionEnvironment.Dev, true)]
    [InlineData(ConnectionEnvironment.Prod, true)]
    public void Always_asks_on_every_connection(ConnectionEnvironment env, bool asks)
    {
        var m = Send(On(env, setting: DangerGuard.Always), new RunScriptMsg());
        Assert.Equal(asks, m.Overlay is ConfirmDangerousOverlay);
        Assert.Equal(asks, m.Run is null);
    }

    [Theory]
    [InlineData(ConnectionEnvironment.Prod)]
    [InlineData(ConnectionEnvironment.None)]
    public void Never_runs_it_even_on_prod(ConnectionEnvironment env)
    {
        var m = Send(On(env, setting: DangerGuard.Never), new RunScriptMsg());
        Assert.Null(m.Overlay);
        Assert.NotNull(m.Run);
    }

    [Fact]
    public void A_script_with_nothing_to_ask_about_runs_on_prod_as_always()
    {
        var m = Send(On(ConnectionEnvironment.Prod, "SELECT * FROM dbo.Orders WHERE Id = 1\nDELETE FROM dbo.Orders WHERE Id = 1\nDELETE FROM #work\nDROP TABLE #work"), new RunScriptMsg());
        Assert.Null(m.Overlay);
        Assert.NotNull(m.Run);
    }

    // ── Every way of running ─────────────────────────────────────────────────

    [Fact]
    public void F8_asks_about_the_statement_under_the_cursor_with_its_line_in_the_buffer()
    {
        var m = On(ConnectionEnvironment.Prod, "SELECT 1;\nDELETE FROM dbo.Orders;\nSELECT 2;");
        m = m with { Editor = m.Editor.GoToLine(2) };
        var asked = Asked(Send(m, new RunStatementMsg()));
        Assert.Equal(2, Assert.Single(asked.Statements).Line);

        // The statement above is harmless: no question.
        var harmless = Send(m with { Editor = m.Editor.GoToLine(1) }, new RunStatementMsg());
        Assert.Null(harmless.Overlay);
        Assert.NotNull(harmless.Run);
    }

    [Fact]
    public void A_selection_is_what_is_checked_not_the_whole_script()
    {
        var m = On(ConnectionEnvironment.Prod, "SELECT 1;\nDELETE FROM dbo.Orders;\nSELECT 2;");
        var all = Send(m, new SelectAllMsg());
        Assert.Single(Asked(Send(all, new RunScriptMsg())).Statements);

        // Shift+Down from the top selects the first line (and the start of the second): no DELETE in it.
        var first = Send(m with { Editor = m.Editor.GoToLine(1) }, Key(ConsoleKey.Home));
        first = Send(first, Key(ConsoleKey.RightArrow, shift: true));
        Assert.True(first.Editor.Text.HasSelection);
        var run = Send(first, new RunScriptMsg());
        Assert.Null(run.Overlay);
        Assert.NotNull(run.Run);
    }

    [Fact]
    public void Colon_run_asks_too()
    {
        var m = Ex(On(ConnectionEnvironment.Prod), ":run");
        Assert.IsType<ConfirmDangerousOverlay>(m.Overlay);
        Assert.Null(m.Run);
    }

    [Fact]
    public void The_actual_plan_path_asks_and_the_estimated_plan_does_not()
    {
        var actual = Send(On(ConnectionEnvironment.Prod), new ToggleActualPlanMsg());
        Assert.Equal(PlanMode.Actual, Asked(Send(actual, new RunScriptMsg())).Request.Plan);

        var estimated = Send(On(ConnectionEnvironment.Prod), new EstimatedPlanMsg());
        Assert.Null(estimated.Overlay);
        Assert.Equal(PlanMode.Estimated, estimated.Run!.Plan);
        var statement = Send(On(ConnectionEnvironment.Prod), new EstimatedStatementPlanMsg());
        Assert.Null(statement.Overlay);
        Assert.NotNull(statement.Run);
    }

    [Fact]
    public void A_buffer_that_has_not_connected_yet_asks_before_it_connects()
    {
        var m = On(ConnectionEnvironment.Prod) with { Session = null };
        var (asked, cmd) = Step(m, new RunScriptMsg());
        Assert.IsType<ConfirmDangerousOverlay>(asked.Overlay);
        Assert.Null(cmd);
        Assert.Null(asked.PendingRun);

        // Run anyway goes on to connect, and the run that follows the connection is not asked about again.
        var (connecting, connect) = Step(asked, Key(ConsoleKey.R, 'r'));
        Assert.NotNull(connect);
        Assert.NotNull(connecting.PendingRun);
        var connected = Send(connecting, new BufferConnectedMsg(connecting.ActiveId, Unopened(), new SessionInfo("srv", "Sales", 77)));
        Assert.Null(connected.Overlay);
        Assert.NotNull(connected.Run);
    }

    // ── The answers ──────────────────────────────────────────────────────────

    [Fact]
    public void Run_anyway_runs_exactly_what_was_asked_about()
    {
        var asked = Send(On(ConnectionEnvironment.Prod, "SELECT 1;\nDELETE FROM dbo.Orders;"), new RunScriptMsg());
        var m = Send(asked, Key(ConsoleKey.R, 'r'));
        Assert.Null(m.Overlay);
        Assert.Equal("SELECT 1;\nDELETE FROM dbo.Orders;", m.Run!.Script);
        Assert.Equal(1, m.Run.StartLine);
    }

    [Theory]
    [InlineData(ConsoleKey.Escape, null)]
    [InlineData(ConsoleKey.C, 'c')]
    [InlineData(ConsoleKey.N, 'n')]
    public void Escape_and_c_and_n_cancel_and_nothing_runs(ConsoleKey key, char? c)
    {
        var m = Send(Send(On(ConnectionEnvironment.Prod), new RunScriptMsg()), Key(key, c));
        Assert.Null(m.Overlay);
        Assert.Null(m.Run);
        Assert.Equal("Not run.", m.Notice);
        Assert.Null(m.Last);
    }

    [Theory]
    [InlineData(ConsoleKey.Enter, '\r')]
    [InlineData(ConsoleKey.Y, 'y')]
    [InlineData(ConsoleKey.Spacebar, ' ')]
    [InlineData(ConsoleKey.F5, null)]
    public void Enter_and_the_rest_are_not_answers(ConsoleKey key, char? c)
    {
        var asked = Send(On(ConnectionEnvironment.Prod), new RunScriptMsg());
        var m = Send(asked, Key(key, c));
        Assert.IsType<ConfirmDangerousOverlay>(m.Overlay);
        Assert.Null(m.Run);
    }

    [Fact]
    public void A_chord_is_not_an_answer()
    {
        var asked = Send(On(ConnectionEnvironment.Prod), new RunScriptMsg());
        Assert.IsType<ConfirmDangerousOverlay>(Send(asked, Key(ConsoleKey.R, 'r', ctrl: true)).Overlay);
        Assert.IsType<ConfirmDangerousOverlay>(Send(asked, Key(ConsoleKey.R, 'r', alt: true)).Overlay);
    }

    [Fact]
    public void Typing_does_not_reach_the_editor_while_it_is_asking()
    {
        var asked = Send(On(ConnectionEnvironment.Prod), new RunScriptMsg());
        var typed = Type(asked, "zzz");
        Assert.Equal(Delete, typed.Editor.FullText);
    }

    // ── The dialog ───────────────────────────────────────────────────────────

    [Fact]
    public void The_dialog_lists_each_statement_with_its_line_its_reason_and_its_first_line()
    {
        var script = "SELECT 1\nGO\nUPDATE dbo.A\nSET x = 1\nDROP TABLE dbo.B\nTRUNCATE TABLE dbo.C\nALTER TABLE dbo.D DROP COLUMN e";
        var text = Screen(Send(On(ConnectionEnvironment.Prod, script), new RunScriptMsg()));
        Assert.Contains("Dangerous statements", text);
        Assert.Contains("These 4 statements can destroy data on PROD:", text);
        Assert.Contains("3  UPDATE without WHERE  UPDATE dbo.A", text);
        Assert.Contains("5  DROP TABLE  DROP TABLE dbo.B", text);
        Assert.Contains("6  TRUNCATE TABLE  TRUNCATE TABLE dbo.C", text);
        Assert.Contains("7  ALTER TABLE ... DROP  ALTER TABLE dbo.D DROP COLUMN e", text);
        Assert.Contains("[r] run anyway   [c] cancel", text);
    }

    [Fact]
    public void One_statement_is_said_in_the_singular_and_an_untagged_connection_has_no_place_name()
    {
        var text = Screen(Send(On(ConnectionEnvironment.None, setting: DangerGuard.Always), new RunScriptMsg()));
        Assert.Contains("This statement can destroy data:", text);
        Assert.DoesNotContain("PROD", text);
    }

    [Fact]
    public void A_long_list_is_cut_with_a_count()
    {
        var script = string.Join('\n', Enumerable.Range(1, 12).Select(i => $"DROP TABLE dbo.T{i};"));
        var m = Send(On(ConnectionEnvironment.Prod, script) with { Height = 40 }, new RunScriptMsg());
        Assert.Equal(12, Asked(m).Statements.Count);
        var text = Screen(m);
        Assert.Contains("8  DROP TABLE  DROP TABLE dbo.T8;", text);
        Assert.DoesNotContain("9  DROP TABLE  DROP TABLE dbo.T9;", text);
        Assert.Contains("… and 4 more", text);
    }

    // ── The setting ──────────────────────────────────────────────────────────

    [Fact]
    public void The_setting_defaults_to_prod_and_round_trips_as_a_word()
    {
        Assert.Equal(DangerGuard.Prod, new KilnSettings().ConfirmDangerous);
        var dir = Path.Combine(Path.GetTempPath(), "kiln-tests-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new SettingsStore(Path.Combine(dir, "settings.json"));
            store.Save(new KilnSettings { ConfirmDangerous = DangerGuard.Always });
            Assert.Contains("\"confirmDangerous\": \"always\"", File.ReadAllText(store.Path));
            Assert.Equal(DangerGuard.Always, store.Load(out _).ConfirmDangerous);

            File.WriteAllText(store.Path, """{ "vim": true }""");
            Assert.Equal(DangerGuard.Prod, store.Load(out _).ConfirmDangerous);
            File.WriteAllText(store.Path, """{ "confirmDangerous": "sometimes" }""");
            Assert.Equal(DangerGuard.Prod, store.Load(out var problem).ConfirmDangerous);
            Assert.Contains("\"prod\", \"always\" or \"never\", not \"sometimes\"; the default, \"prod\", is used", problem);
            File.WriteAllText(store.Path, """{ "confirmDangerous": "NEVER" }""");
            Assert.Equal(DangerGuard.Never, store.Load(out _).ConfirmDangerous);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Theory]
    [InlineData(":set confirmdangerous=always", "Always")]
    [InlineData(":set confirmdangerous=never", "Never")]
    [InlineData(":set confirmdangerous=prod", "Prod")]
    public async Task Set_changes_it_and_saves_it(string command, string word)
    {
        var expected = Enum.Parse<DangerGuard>(word);
        var start = On(ConnectionEnvironment.None, setting: expected == DangerGuard.Always ? DangerGuard.Never : DangerGuard.Always);
        var m = Ex(start, command);
        Assert.Equal(expected, m.StoredSettings.ConfirmDangerous);
        Assert.Contains("Confirm dangerous statements", m.Notice);

        var (_, cmd) = Step(Type(Send(start with { Editor = start.Editor.WithVim(true) }, Key(ConsoleKey.Oem1, ':')), command[1..]), Key(ConsoleKey.Enter, '\r'));
        Assert.IsType<SettingsSavedMsg>(await cmd!());
    }

    [Fact]
    public void Set_with_a_word_it_does_not_know_says_so()
    {
        var m = Ex(On(ConnectionEnvironment.None), ":set confirmdangerous=sometimes");
        Assert.True(m.NoticeIsError);
        Assert.Equal(DangerGuard.Prod, m.StoredSettings.ConfirmDangerous);
    }

    [Fact]
    public void The_palette_cycles_prod_always_never()
    {
        var m = On(ConnectionEnvironment.None);
        Assert.Contains("cycle confirm dangerous statements (prod/always/never)",
            CommandPaletteState.From(Kiln.Keys.KilnKeys.For(m.KeyContext)).Entries.Select(e => e.Description));
        var seen = new List<DangerGuard>();
        for (var i = 0; i < 4; i++)
        {
            m = Send(m, new CycleDangerGuardMsg());
            seen.Add(m.StoredSettings.ConfirmDangerous);
        }
        Assert.Equal([DangerGuard.Always, DangerGuard.Never, DangerGuard.Prod, DangerGuard.Always], seen);
    }

    // ── Tagging from the editor ──────────────────────────────────────────────

    [Fact]
    public void Env_tags_the_connection_for_this_session_and_the_guard_follows()
    {
        var m = Ex(On(ConnectionEnvironment.None), ":env prod");
        Assert.Equal(ConnectionEnvironment.Prod, m.Env);
        Assert.IsType<ConfirmDangerousOverlay>(Send(m, new RunScriptMsg()).Overlay);

        var untagged = Ex(m, ":env none");
        Assert.Equal(ConnectionEnvironment.None, untagged.Env);
        Assert.Equal("This connection is not tagged (:env dev, test, prod or none).", Ex(untagged, ":env").Notice);
        Assert.Equal("This connection is tagged PROD.", Ex(m, ":env").Notice);
        Assert.True(Ex(m, ":env staging").NoticeIsError);
    }

    [Fact]
    public void The_palette_offers_a_picker_for_the_tag()
    {
        var m = On(ConnectionEnvironment.Test);
        Assert.Contains("tag connection environment…", CommandPaletteState.From(Kiln.Keys.KilnKeys.For(m.KeyContext)).Entries.Select(e => e.Description));
        var picker = Assert.IsType<PickerOverlay>(Send(m, new EnvironmentMsg()).Overlay);
        Assert.Equal(["none", "DEV", "TEST", "PROD"], picker.State.Entries.Select(e => e.Description));
        Assert.Equal(["tag", "tag", "current", "tag"], picker.State.Entries.Select(e => e.Key));
    }

    [Fact]
    public void A_buffer_tagged_by_hand_keeps_the_tag_on_its_own_opener_only()
    {
        var two = NewBuffer(On(ConnectionEnvironment.None));
        var tagged = Send(two, new SetEnvironmentMsg(ConnectionEnvironment.Prod));
        Assert.Equal(ConnectionEnvironment.Prod, tagged.Env);
        Assert.Equal(ConnectionEnvironment.None, tagged.AllBuffers[0].Opener!.Environment);
        Assert.Equal(["PROD"], tagged.Tabs.Select(t => t.Env.Label()).Where(l => l.Length > 0));
    }
}
