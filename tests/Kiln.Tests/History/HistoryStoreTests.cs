using Kiln.History;

namespace Kiln.Tests.History;

public sealed class HistoryStoreTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "kiln-tests-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    private HistoryStore Store(int max = 5) => new(Path.Combine(_dir, "nested", "history.jsonl"), max);

    private static HistoryEntry Entry(string text, int minute = 0, HistoryStatus status = HistoryStatus.Success) =>
        new(new DateTimeOffset(2026, 3, 4, 10, minute, 0, TimeSpan.Zero), "srv", "master", text, 120, 7, status);

    [Fact]
    public void A_missing_file_is_an_empty_history()
    {
        Assert.Empty(Store().Load(out var skipped));
        Assert.Equal(0, skipped);
    }

    [Fact]
    public void Entries_come_back_newest_first_and_whole()
    {
        var store = Store();
        store.Append(Entry("select 1", 1));
        store.Append(Entry("select 2", 2, HistoryStatus.Error));

        var loaded = store.Load(out _);
        Assert.Equal(["select 2", "select 1"], loaded.Select(e => e.Text));
        Assert.Equal(Entry("select 2", 2, HistoryStatus.Error), loaded[0]);
    }

    [Fact]
    public void Text_with_quotes_newlines_and_unicode_survives_and_stays_on_one_line()
    {
        var store = Store();
        var text = "select 'It''s', \"x\"\r\n\tfrom Größe -- 日本語 😀\n";
        store.Append(Entry(text));

        Assert.Equal(text, store.Load(out _).Single().Text);
        Assert.Single(File.ReadAllLines(store.Path));
        // Readable in the file, not \u-escaped.
        Assert.Contains("日本語", File.ReadAllText(store.Path));
    }

    [Fact]
    public void The_file_keeps_only_the_newest_entries()
    {
        var store = Store(max: 3);
        for (var i = 1; i <= 7; i++) store.Append(Entry("q" + i, i));

        Assert.Equal(["q7", "q6", "q5"], store.Load(out _).Select(e => e.Text));
        Assert.Equal(3, File.ReadAllLines(store.Path).Length);
        Assert.False(File.Exists(store.Path + ".tmp"));
    }

    [Fact]
    public void Damaged_lines_are_skipped_on_load_and_dropped_on_the_next_write()
    {
        var store = Store();
        store.Append(Entry("one", 1));
        File.AppendAllText(store.Path, "{not json\n\n{\"time\":\"x\"}\nnull\n[1,2]\n{\"time\":\"2026-03-04T10:00:00+00:00\",\"server\":\"s\",\"database\":\"d\",\"text\":\"bad status\",\"durationMs\":1,\"rows\":1,\"status\":\"Exploded\"}\n");
        store.Append(Entry("two", 2));

        // The write that followed cleaned the file up.
        Assert.Equal(["two", "one"], store.Load(out var skipped).Select(e => e.Text));
        Assert.Equal(0, skipped);
        Assert.Equal(2, File.ReadAllLines(store.Path).Length);
    }

    [Fact]
    public void Damaged_lines_do_not_stop_a_load()
    {
        var store = Store();
        store.Append(Entry("one", 1));
        // Written after the last append, so nothing has trimmed it yet.
        File.AppendAllText(store.Path, "garbage\n");

        var loaded = store.Load(out var skipped);
        Assert.Equal("one", Assert.Single(loaded).Text);
        Assert.Equal(1, skipped);
    }

    [Fact]
    public void A_last_line_a_crash_left_unfinished_does_not_swallow_the_next_entry()
    {
        var store = Store();
        store.Append(Entry("one", 1));
        File.AppendAllText(store.Path, "{\"time\":\"2026-03-04T10:00");
        store.Append(Entry("two", 2));

        Assert.Equal(["two", "one"], store.Load(out _).Select(e => e.Text));
    }

    [Fact]
    public void A_very_long_script_is_cut()
    {
        var store = Store();
        store.Append(Entry(new string('x', HistoryEntry.MaxTextLength + 500)));

        var text = store.Load(out _).Single().Text;
        Assert.True(text.Length < HistoryEntry.MaxTextLength + 100);
        Assert.StartsWith("xxx", text);
        Assert.EndsWith("cut by Kiln history", text);
    }

    [Fact]
    public void A_new_file_is_readable_by_its_owner_only()
    {
        if (OperatingSystem.IsWindows()) return;
        var store = Store();
        store.Append(Entry("select 1"));
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(store.Path));
    }

    [Fact]
    public void The_first_line_skips_blank_lines()
    {
        Assert.Equal("select 1", Entry("\n  \n  select 1  \nfrom x").FirstLine);
        Assert.Equal("", Entry("  \n").FirstLine);
    }

    [Fact]
    public void Clear_empties_the_history()
    {
        var store = Store();
        store.Append(Entry("one"));
        store.Clear();
        Assert.Empty(store.Load(out _));
    }

    [Fact]
    public void The_default_file_sits_beside_the_settings()
    {
        Assert.Equal(Path.GetDirectoryName(Kiln.Settings.SettingsStore.DefaultPath), Path.GetDirectoryName(HistoryStore.DefaultPath));
    }
}
