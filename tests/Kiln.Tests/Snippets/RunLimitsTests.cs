using ConsoleForge.Core;

using Kiln.Connection;
using Kiln.Data.Connections;
using Kiln.Data.Execution;
using Kiln.Editor;
using Kiln.Results;
using Kiln.Running;
using Kiln.Settings;
using Kiln.Tests.Views;

using static Kiln.Tests.Buffers.BufferTests;

namespace Kiln.Tests.Snippets;

/// <summary>The query timeout and the row cap: where each comes from, <c>:set</c>, the palette prompts, what the runner reports.</summary>
public sealed class RunLimitsTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "kiln-limits-tests-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    // A connection string that is never used to connect: only its name and shape matter to the model.
    private static SessionOpener OpenerFor(string name) => new("Server=nowhere;User Id=u;Password=not-a-secret", name);

    private KilnModel Model(KilnSettings? settings = null, IReadOnlyList<ConnectionProfile>? profiles = null, string? connection = null, bool vim = false)
    {
        var m = InMain("select 1") with
        {
            StoredSettings = settings ?? new KilnSettings(),
            SettingsPath = Path.Combine(_dir, "settings.json"),
            Connect = new ConnectState { Profiles = profiles ?? [] },
            Opener = connection is null ? null : OpenerFor(connection),
        };
        return vim ? m with { Editor = m.Editor.WithVim(true) } : m;
    }

    private static KilnModel Ex(KilnModel m, string line) =>
        Send(line.Aggregate(Send(m, Key(ConsoleKey.Escape)), (acc, ch) => Send(acc, Key(ConsoleKey.A, ch))), Key(ConsoleKey.Enter, '\r'));

    // ── Where a limit comes from ─────────────────────────────────────────────

    [Fact]
    public void With_nothing_said_there_is_no_limit_as_in_SSMS()
    {
        var m = Model();
        Assert.Equal((0, KilnModel.LimitSource.Default), m.EffectiveTimeout());
        Assert.Equal((0L, KilnModel.LimitSource.Default), m.EffectiveMaxRows());
    }

    [Fact]
    public void The_settings_file_gives_the_default()
    {
        var m = Model(new KilnSettings { QueryTimeoutSeconds = 30, MaxRows = 5000 });
        Assert.Equal((30, KilnModel.LimitSource.Settings), m.EffectiveTimeout());
        Assert.Equal((5000L, KilnModel.LimitSource.Settings), m.EffectiveMaxRows());
    }

    [Fact]
    public void A_saved_connection_overrides_the_settings_for_a_buffer_on_it()
    {
        var profiles = new[] { new ConnectionProfile("prod", "srv") { QueryTimeoutSeconds = 5, MaxRows = 100 }, new ConnectionProfile("dev", "srv") };
        var settings = new KilnSettings { QueryTimeoutSeconds = 30, MaxRows = 5000 };

        var prod = Model(settings, profiles, "PROD");
        Assert.Equal((5, KilnModel.LimitSource.Connection), prod.EffectiveTimeout());
        Assert.Equal((100L, KilnModel.LimitSource.Connection), prod.EffectiveMaxRows());

        // A connection that says nothing leaves the settings in force, and so does one that is not saved at all.
        Assert.Equal((30, KilnModel.LimitSource.Settings), Model(settings, profiles, "dev").EffectiveTimeout());
        Assert.Equal((5000L, KilnModel.LimitSource.Settings), Model(settings, profiles, "ad hoc").EffectiveMaxRows());
    }

    [Fact]
    public void A_profile_can_say_no_limit_where_the_settings_set_one()
    {
        var profiles = new[] { new ConnectionProfile("big", "srv") { QueryTimeoutSeconds = 0, MaxRows = 0 } };
        var m = Model(new KilnSettings { QueryTimeoutSeconds = 30, MaxRows = 5000 }, profiles, "big");
        Assert.Equal((0, KilnModel.LimitSource.Connection), m.EffectiveTimeout());
        Assert.Equal((0L, KilnModel.LimitSource.Connection), m.EffectiveMaxRows());
    }

    [Fact]
    public void The_buffer_comes_first_and_each_of_the_two_is_settled_on_its_own()
    {
        var profiles = new[] { new ConnectionProfile("prod", "srv") { QueryTimeoutSeconds = 5, MaxRows = 100 } };
        var m = Model(new KilnSettings { MaxRows = 5000 }, profiles, "prod");
        m = m with { Editor = m.Editor with { Limits = new RunLimits(TimeoutSeconds: 60) } };
        Assert.Equal((60, KilnModel.LimitSource.Buffer), m.EffectiveTimeout());
        Assert.Equal((100L, KilnModel.LimitSource.Connection), m.EffectiveMaxRows());
    }

    [Fact]
    public void Limits_belong_to_the_buffer_they_were_set_in()
    {
        var m = Ex(Model(vim: true), ":set maxrows=7");
        Assert.Equal(7L, m.EffectiveMaxRows().Rows);
        var other = NewBuffer(m);
        Assert.Equal(0L, other.EffectiveMaxRows().Rows);
        Assert.Equal(7L, Send(other, new SwitchBufferMsg(0)).EffectiveMaxRows().Rows);
    }

    [Fact]
    public void A_profile_with_limits_is_written_and_read_and_one_without_writes_nothing_extra()
    {
        var store = new ProfileStore(Path.Combine(_dir, "connections.json"));
        store.Save([new ConnectionProfile("a", "s") { QueryTimeoutSeconds = 12, MaxRows = 345 }, new ConnectionProfile("b", "s")]);
        var back = store.Load();
        Assert.Equal((12, 345), (back[0].QueryTimeoutSeconds, back[0].MaxRows));
        Assert.Null(back[1].QueryTimeoutSeconds);
        Assert.Null(back[1].MaxRows);
        var text = File.ReadAllText(store.Path);
        Assert.Equal(1, text.Split("queryTimeoutSeconds").Length - 1);
        Assert.Equal(1, text.Split("maxRows").Length - 1);
    }

    // ── :set ─────────────────────────────────────────────────────────────────

    [Fact]
    public void Set_timeout_and_maxrows_change_the_buffer_and_say_so()
    {
        var m = Ex(Model(vim: true), ":set timeout=30");
        Assert.Equal((30, KilnModel.LimitSource.Buffer), m.EffectiveTimeout());
        Assert.Equal("timeout=30 s (this buffer)", m.Notice);
        Assert.False(m.NoticeIsError);

        m = Ex(m, ":set maxrows=1000");
        Assert.Equal((1000L, KilnModel.LimitSource.Buffer), m.EffectiveMaxRows());
        Assert.Equal("maxrows=1,000 (this buffer)", m.Notice);
    }

    [Fact]
    public void Zero_means_no_limit_even_where_the_settings_set_one()
    {
        var m = Ex(Model(new KilnSettings { MaxRows = 50 }, vim: true), ":set maxrows=0");
        Assert.Equal((0L, KilnModel.LimitSource.Buffer), m.EffectiveMaxRows());
        Assert.Equal("maxrows=0 (no limit) (this buffer)", m.Notice);
    }

    [Fact]
    public void A_question_mark_or_the_bare_name_shows_the_value_and_whose_it_is()
    {
        var m = Model(new KilnSettings { QueryTimeoutSeconds = 9 }, vim: true);
        Assert.Equal("timeout=9 s (settings.json)", Ex(m, ":set timeout?").Notice);
        Assert.Equal("timeout=9 s (settings.json)", Ex(m, ":set timeout").Notice);
        Assert.Equal("maxrows=0 (no limit) (default)", Ex(m, ":set maxrows?").Notice);
    }

    [Fact]
    public void An_ampersand_gives_the_buffer_back_to_the_connection_and_the_settings()
    {
        var m = Ex(Model(new KilnSettings { MaxRows = 50 }, vim: true), ":set maxrows=7");
        m = Ex(m, ":set maxrows&");
        Assert.Equal((50L, KilnModel.LimitSource.Settings), m.EffectiveMaxRows());
        Assert.Null(m.Editor.Limits);
    }

    [Theory]
    [InlineData(":set timeout=abc")]
    [InlineData(":set timeout=-1")]
    [InlineData(":set timeout=1.5")]
    [InlineData(":set maxrows=")]
    [InlineData(":set maxrows=99999999999")]
    public void Anything_but_a_whole_number_is_refused_and_changes_nothing(string line)
    {
        var m = Ex(Model(vim: true), line);
        Assert.True(m.NoticeIsError, m.Notice);
        Assert.Null(m.Editor.Limits);
    }

    [Fact]
    public void Set_keeps_to_the_buffer_and_writes_no_settings()
    {
        var m = Model(vim: true);
        var typing = ":set timeout=5".Aggregate(Send(m, Key(ConsoleKey.Escape)), (acc, ch) => Send(acc, Key(ConsoleKey.A, ch)));
        var (after, cmd) = Step(typing, Key(ConsoleKey.Enter, '\r'));
        Assert.Equal(5, after.EffectiveTimeout().Seconds);
        Assert.Null(cmd);
    }

    [Fact]
    public void A_limit_changed_during_a_run_is_said_to_apply_from_the_next()
    {
        var m = WithRun(Model(vim: true));
        Assert.EndsWith("applies from the next run", Ex(m, ":set timeout=3").Notice);
    }

    // ── The palette ──────────────────────────────────────────────────────────

    [Fact]
    public void The_palette_has_both_prompts_and_the_snippet_list()
    {
        var m = Send(Model(), new OpenPaletteMsg());
        var entries = ((PaletteOverlay)m.Overlay!).State.Matches.Select(e => e.Description).ToList();
        Assert.Contains("set query timeout…", entries);
        Assert.Contains("set max rows…", entries);
        Assert.Contains("insert snippet…", entries);
    }

    [Fact]
    public void The_prompt_starts_with_the_value_in_force_selected_and_enter_sets_it_for_the_buffer()
    {
        var m = Send(Model(new KilnSettings { QueryTimeoutSeconds = 30 }), new PromptTimeoutMsg());
        var prompt = Assert.IsType<LimitOverlay>(m.Overlay);
        Assert.Equal("30", prompt.Value.Value);

        m = Send(Send(m, Key(ConsoleKey.A, '8')), Key(ConsoleKey.Enter, '\r'));
        Assert.Null(m.Overlay);
        Assert.Equal((8, KilnModel.LimitSource.Buffer), m.EffectiveTimeout());
    }

    [Fact]
    public void The_prompt_refuses_a_bad_value_empty_resets_and_escape_leaves()
    {
        var m = Send(Model(new KilnSettings { MaxRows = 40 }), new PromptMaxRowsMsg());
        var typed = Send(Send(m, Key(ConsoleKey.A, 'x')), Key(ConsoleKey.Enter, '\r'));
        Assert.NotNull(((LimitOverlay)typed.Overlay!).Error);
        Assert.Null(typed.Editor.Limits);

        var set = Send(Send(Send(m, Key(ConsoleKey.A, '2')), Key(ConsoleKey.Enter, '\r')), new PromptMaxRowsMsg());
        Assert.Equal(2L, set.EffectiveMaxRows().Rows);
        var reset = Send(Send(set, Key(ConsoleKey.Backspace, '\b')), Key(ConsoleKey.Enter, '\r'));
        Assert.Null(reset.Overlay);
        Assert.Equal((40L, KilnModel.LimitSource.Settings), reset.EffectiveMaxRows());

        Assert.Null(Send(m, Key(ConsoleKey.Escape)).Overlay);
    }

    [Fact]
    public void The_prompt_draws_with_its_title_and_hint()
    {
        var m = Send(Model(), new PromptTimeoutMsg()) with { Width = 100, Height = 30 };
        var screen = string.Join('\n', TextScreen.Draw(m.View(), m.Width, m.Height));
        Assert.Contains("Query timeout", screen);
        Assert.Contains("0 for no limit", screen);
        var rows = Send(Model(), new PromptMaxRowsMsg()) with { Width = 100, Height = 30 };
        Assert.Contains("Max rows", string.Join('\n', TextScreen.Draw(rows.View(), rows.Width, rows.Height)));
    }

    // ── What the run is told and what the Messages tab says ─────────────────

    [Fact]
    public void The_messages_tab_says_when_a_result_set_was_cut()
    {
        var results = new ResultsState()
            .Apply(new ResultSetStarted(0, 0, [new ColumnInfo(0, "a", "int", 4, 10, 0, false)]))
            .Apply(new RowsReceived(0, 0, [[1], [2]]))
            .Apply(new ResultSetTruncated(0, 0, 1234))
            .Apply(new ResultSetCompleted(0, 0, 2));
        var line = Assert.Single(results.Log);
        Assert.Equal("Showing first 1,234 rows of result set 1 (maxRows); the rest were not loaded.", line.Text);
        Assert.Equal(LogKind.Meta, line.Kind);
        Assert.Equal(2, results.Sets[0].Rows.Count);
    }

    [Fact]
    public void Run_options_default_to_no_limits()
    {
        var o = new QueryRunOptions();
        Assert.Equal((0, 0L), (o.CommandTimeoutSeconds, o.MaxRows));
    }
}
