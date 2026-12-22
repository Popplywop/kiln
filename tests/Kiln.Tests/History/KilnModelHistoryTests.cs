using ConsoleForge.Core;

using Kiln.Data.Execution;
using Kiln.Editor;
using Kiln.History;
using Kiln.Running;
using Kiln.Settings;
using Kiln.Tests.Views;

namespace Kiln.Tests.History;

public sealed class KilnModelHistoryTests : IDisposable
{
    // In this machine's zone, so the list (which shows local time) prints it as written here.
    private static readonly DateTimeOffset T0 = new(2026, 1, 1, 12, 0, 0, TimeZoneInfo.Local.GetUtcOffset(new DateTime(2026, 1, 1, 12, 0, 0)));
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "kiln-tests-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    private KilnModel InMain(string text = "", bool history = true) =>
        (KilnModel.Start(new Connection.ConnectState(), EditorState.Open(null, text)) with
        {
            Screen = Screen.Main,
            Info = new SessionInfo("srv", "Sales", 55),
            HistoryPath = Path.Combine(_dir, "history.jsonl"),
            StoredSettings = new KilnSettings { History = history },
        }).Relayout();

    private static KilnModel Send(KilnModel m, IMsg msg) => (KilnModel)m.Update(msg).Model;

    private static (KilnModel Model, ICmd? Cmd) Step(KilnModel m, IMsg msg)
    {
        var (model, cmd) = m.Update(msg);
        return ((KilnModel)model, cmd);
    }

    private static KeyMsg Key(ConsoleKey key, char? c = null, bool alt = false) => new(key, c, false, alt, false);

    private static KilnModel Type(KilnModel m, string text) => text.Aggregate(m, (acc, ch) => Send(acc, Key(ConsoleKey.A, ch)));

    private static KilnModel Running(KilnModel m, string script) => m with
    {
        Run = new RunState { Id = 1, Handle = new RunHandle(), Script = script, Started = T0, Now = T0 },
        NextRunId = 2,
    };

    private static readonly HistoryEntry Old = new(T0, "srv", "master", "select 1", 10, 1, HistoryStatus.Success);
    private static readonly HistoryEntry Newer = new(T0.AddMinutes(5), "srv", "Sales", "select * from Orders\nwhere id = 4", 1500, 3, HistoryStatus.Error);

    // ── Recording ────────────────────────────────────────────────────────────

    [Fact]
    public void A_finished_run_is_recorded_with_where_what_and_how_it_went()
    {
        var m = Running(InMain(), "select 7");
        m = Send(m, new QueryEventMsg(1, new QueryCompleted(TimeSpan.FromMilliseconds(250), 0)));
        var entry = m.HistoryEntryFor(new RunFinishedMsg(1, "Sales"));

        Assert.NotNull(entry);
        Assert.Equal(new HistoryEntry(T0, "srv", "Sales", "select 7", 250, 0, HistoryStatus.Success), entry);

        var (after, cmd) = Step(m, new RunFinishedMsg(1, "Sales"));
        Assert.Null(after.Run);
        Assert.NotNull(cmd);
    }

    [Fact]
    public void The_database_is_the_one_the_run_started_in_even_if_the_script_changed_it()
    {
        var m = Running(InMain(), "use Other");
        m = Send(m, new QueryEventMsg(1, new QueryCompleted(TimeSpan.FromMilliseconds(5), 0)));
        Assert.Equal("Sales", m.HistoryEntryFor(new RunFinishedMsg(1, "Other"))!.Database);
    }

    [Fact]
    public void Errors_and_cancels_are_told_apart()
    {
        var failed = Send(Running(InMain(), "bad"), new QueryEventMsg(1, new QueryError { BatchIndex = 0, Message = "boom", Severity = 16 }));
        failed = Send(failed, new QueryEventMsg(1, new QueryCompleted(TimeSpan.FromMilliseconds(5), 1)));
        Assert.Equal(HistoryStatus.Error, failed.HistoryEntryFor(new RunFinishedMsg(1, "Sales"))!.Status);

        var cancelled = Send(Running(InMain(), "slow"), new QueryEventMsg(1, new QueryCancelled(TimeSpan.FromSeconds(3))));
        var entry = cancelled.HistoryEntryFor(new RunFinishedMsg(1, "Sales"))!;
        Assert.Equal(HistoryStatus.Cancelled, entry.Status);
        Assert.Equal(3000, entry.DurationMs);

        var couldNotStart = Send(Running(InMain(), "x"), new RunFailedMsg(1, "session busy"));
        Assert.Equal(HistoryStatus.Error, couldNotStart.HistoryEntryFor(new RunFinishedMsg(1, "Sales"))!.Status);
    }

    [Fact]
    public void With_history_off_nothing_is_recorded()
    {
        var m = Running(InMain(history: false), "select 7");
        m = Send(m, new QueryEventMsg(1, new QueryCompleted(TimeSpan.FromMilliseconds(250), 0)));
        Assert.Null(m.HistoryEntryFor(new RunFinishedMsg(1, "Sales")));
        Assert.Null(Step(m, new RunFinishedMsg(1, "Sales")).Cmd);
    }

    [Fact]
    public void The_write_puts_the_entry_in_the_file_and_reports_a_failure_instead_of_throwing()
    {
        var path = Path.Combine(_dir, "history.jsonl");
        Assert.Null(HistoryCommands.TryAppend(path, Old));
        Assert.Equal(Old, new HistoryStore(path).Load(out _).Single());

        // A directory where the file should be.
        Directory.CreateDirectory(Path.Combine(_dir, "blocked.jsonl"));
        Assert.NotNull(HistoryCommands.TryAppend(Path.Combine(_dir, "blocked.jsonl"), Old));
        var failed = Send(InMain(), new HistoryWriteFailedMsg("disk full"));
        Assert.True(failed.NoticeIsError);
        Assert.Contains("disk full", failed.Notice);
    }

    [Fact]
    public void History_is_on_unless_the_settings_say_otherwise()
    {
        Assert.True(new KilnSettings().History);
        var dir = Path.Combine(_dir, "s");
        var store = new SettingsStore(Path.Combine(dir, "settings.json"));
        store.Save(new KilnSettings { History = false });
        Assert.False(store.Load(out _).History);
        File.WriteAllText(store.Path, "{\"vim\":true}");
        Assert.True(store.Load(out _).History);
    }

    // ── The picker ───────────────────────────────────────────────────────────

    private static KilnModel Loaded(KilnModel m) =>
        Send(Send(m, Key(ConsoleKey.H, 'h', alt: true)), new HistoryLoadedMsg([Newer, Old], 0, null));

    [Fact]
    public void Alt_H_opens_the_picker_and_asks_for_the_file()
    {
        var (m, cmd) = Step(InMain(), Key(ConsoleKey.H, 'h', alt: true));
        var overlay = Assert.IsType<HistoryOverlay>(m.Overlay);
        Assert.Null(overlay.Entries);
        Assert.NotNull(cmd);
    }

    [Fact]
    public void The_picker_says_so_when_history_is_off()
    {
        var m = Send(InMain(history: false), new HistoryMsg());
        Assert.Null(m.Overlay);
        Assert.Contains("History is off", m.Notice);
    }

    [Fact]
    public void The_palette_offers_query_history_with_its_key()
    {
        var m = Send(InMain(), new OpenPaletteMsg());
        var entry = Assert.IsType<PaletteOverlay>(m.Overlay).State.Entries.Single(e => e.Description == "query history…");
        Assert.Equal("alt+h", entry.Key);
    }

    [Fact]
    public void Once_loaded_the_newest_run_is_highlighted_and_the_filter_narrows_the_list()
    {
        var m = Loaded(InMain());
        var overlay = Assert.IsType<HistoryOverlay>(m.Overlay);
        Assert.Equal(2, overlay.Matches.Count);
        Assert.Equal(Newer, overlay.Highlighted);

        m = Type(m, "master");
        overlay = Assert.IsType<HistoryOverlay>(m.Overlay);
        Assert.Equal(Old, Assert.Single(overlay.Matches));
        Assert.Equal(Old, overlay.Highlighted);

        m = Send(Type(m, "zzz"), Key(ConsoleKey.Enter));
        // Nothing matches, so Enter has nothing to open and the picker stays.
        Assert.IsType<HistoryOverlay>(m.Overlay);
        Assert.Single(m.Buffers);
    }

    [Fact]
    public void The_arrow_keys_move_the_highlight()
    {
        var m = Send(Loaded(InMain()), Key(ConsoleKey.DownArrow));
        Assert.Equal(Old, Assert.IsType<HistoryOverlay>(m.Overlay).Highlighted);
        m = Send(m, Key(ConsoleKey.UpArrow));
        Assert.Equal(Newer, Assert.IsType<HistoryOverlay>(m.Overlay).Highlighted);
    }

    [Fact]
    public void Enter_opens_the_run_in_a_new_buffer_and_leaves_the_current_one_alone()
    {
        var m = Send(Loaded(InMain("keep me")), Key(ConsoleKey.Enter));
        Assert.Null(m.Overlay);
        Assert.Equal(2, m.Buffers.Count);
        Assert.Equal(Newer.Text, m.Editor.FullText);
        Assert.Equal("keep me", m.AllBuffers[0].Editor.FullText);
        Assert.Contains("history", m.Notice);
    }

    [Fact]
    public void Tab_inserts_the_run_at_the_cursor()
    {
        var m = InMain("abcd");
        m = m with { Editor = m.Editor.WithCursorAt(2) };
        var (after, cmd) = Step(Loaded(m), Key(ConsoleKey.Tab));
        Assert.Null(after.Overlay);
        Assert.Single(after.Buffers);
        Assert.Equal("ab" + Newer.Text + "cd", after.Editor.FullText);
        // The edit schedules the highlight like any other.
        Assert.NotNull(cmd);
    }

    [Fact]
    public void Esc_closes_it_and_a_late_load_is_ignored()
    {
        var open = Send(InMain(), new HistoryMsg());
        var closed = Send(open, Key(ConsoleKey.Escape));
        Assert.Null(closed.Overlay);
        Assert.Null(Send(closed, new HistoryLoadedMsg([Old], 0, null)).Overlay);
    }

    [Fact]
    public void A_file_that_cannot_be_read_is_reported_in_the_picker()
    {
        var m = Send(Send(InMain(), new HistoryMsg()), new HistoryLoadedMsg([], 0, "access denied"));
        var overlay = Assert.IsType<HistoryOverlay>(m.Overlay);
        Assert.Equal("access denied", overlay.Error);
        Assert.Empty(overlay.Matches);
    }

    // ── Filter and row text ──────────────────────────────────────────────────

    [Fact]
    public void The_filter_wants_every_word_in_the_script_database_or_server_in_any_case()
    {
        IReadOnlyList<HistoryEntry> all = [Newer, Old];
        Assert.Equal(2, HistoryFilter.Apply(all, "").Count);
        Assert.Equal(2, HistoryFilter.Apply(all, "  ").Count);
        Assert.Equal([Newer], HistoryFilter.Apply(all, "ORDERS sales"));
        Assert.Equal([Newer], HistoryFilter.Apply(all, "where"));
        Assert.Equal(2, HistoryFilter.Apply(all, "srv").Count);
        Assert.Empty(HistoryFilter.Apply(all, "orders master"));
    }

    [Fact]
    public void A_run_recorded_in_UTC_is_listed_at_the_local_time()
    {
        var at = new DateTimeOffset(2026, 12, 22, 12, 37, 0, TimeSpan.Zero);
        var entry = new HistoryEntry(at, "srv", "Sales", "select 1", 4, 1, HistoryStatus.Success);
        var local = TimeZoneInfo.ConvertTime(at, TimeZoneInfo.Local);
        Assert.Equal(local.ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture), HistoryFilter.Stamp(entry));
    }

    [Theory]
    [InlineData(0, "0ms")]
    [InlineData(999, "999ms")]
    [InlineData(1000, "1.0s")]
    [InlineData(1500, "1.5s")]
    [InlineData(65_000, "1m05s")]
    [InlineData(3_720_000, "1h02m")]
    public void Durations_read_naturally(long ms, string expected) => Assert.Equal(expected, HistoryFilter.Duration(ms));

    [Fact]
    public void A_row_has_when_outcome_database_time_and_first_line()
    {
        var row = HistoryFilter.Row(Newer);
        Assert.StartsWith("2026-01-01 12:05 ✗ Sales", row);
        Assert.EndsWith("1.5s  select * from Orders", row);
    }
}

public sealed class HistoryViewTests
{
    // In this machine's zone, so the list (which shows local time) prints it as written here.
    private static readonly DateTimeOffset T0 = new(2026, 1, 1, 12, 0, 0, TimeZoneInfo.Local.GetUtcOffset(new DateTime(2026, 1, 1, 12, 0, 0)));

    private static KilnModel Open(params HistoryEntry[] entries)
    {
        var m = (KilnModel.Start(new Connection.ConnectState(), EditorState.Open(null, "select 1")) with
        {
            Screen = Screen.Main,
            Info = new SessionInfo("srv", "Sales", 55),
            Width = 120,
            Height = 40,
            Overlay = new HistoryOverlay(new TextInputState(), entries, null).Refitted(),
        }).Relayout();
        return m;
    }

    [Fact]
    public void The_dialog_lists_runs_and_previews_the_highlighted_one_whole()
    {
        var m = Open(
            new HistoryEntry(T0.AddMinutes(5), "srv", "Sales", "select *\n    from Orders\n  where id = 4", 1500, 3, HistoryStatus.Error),
            new HistoryEntry(T0, "srv", "master", "select 1", 10, 1, HistoryStatus.Success));
        var screen = TextScreen.Draw(m.View(), m.Width, m.Height);
        var text = string.Join('\n', screen);

        Assert.Contains("Query history", text);
        Assert.Contains("2026-01-01 12:05 ✗ Sales", text);
        Assert.Contains("2026-01-01 12:00 ✓ master", text);
        Assert.Contains("2 runs", text);
        Assert.Contains("Sales on srv · 3 rows · 1.5s", text);
        Assert.Contains("    from Orders", text);
        Assert.Contains("  where id = 4", text);
        Assert.Contains("enter new buffer · tab insert at cursor · esc cancels", text);
    }

    [Fact]
    public void An_empty_history_and_a_read_still_in_flight_say_so()
    {
        Assert.Contains("nothing run yet", string.Join('\n', TextScreen.Draw(Open().View(), 120, 40)));
        var loading = Open() with { Overlay = new HistoryOverlay(new TextInputState()) };
        Assert.Contains("reading…", string.Join('\n', TextScreen.Draw(loading.View(), 120, 40)));
    }
}
