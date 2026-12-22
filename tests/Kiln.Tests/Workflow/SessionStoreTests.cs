using Kiln.Data.Connections;
using Kiln.Session;

namespace Kiln.Tests.Workflow;

/// <summary>The session on disk: what is written, how, and what a damaged file does.</summary>
public sealed class SessionStoreTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "kiln-session-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    private SessionStore Store() => new(_dir);

    private static SessionBufferSnapshot Entry(int id, string? path = null, string? text = null, int version = 1, ConnectionProfile? connection = null, string? database = null) =>
        new(new SessionBuffer { Id = id, Path = path, CursorRow = 3, CursorCol = 5, ScrollRow = 2, Connection = connection, Database = database }, version, text is null ? null : () => text);

    private static SessionSnapshot Snapshot(int active, params SessionBufferSnapshot[] buffers) => new(active, buffers);

    [Fact]
    public void A_session_survives_a_round_trip_with_its_connection_and_cursor()
    {
        var profile = new ConnectionProfile("prod", "db1,1433", "Sales", AuthenticationKind.SqlLogin, "bob", true, EncryptMode.Strict);
        Store().Save(Snapshot(1, Entry(1, "/work/a.sql"), Entry(2, null, "select 2", connection: profile, database: "tempdb")));

        var file = Store().Load(out var problem)!;
        Assert.Null(problem);
        Assert.Equal(1, file.Active);
        Assert.Equal(2, file.Buffers.Count);
        Assert.Equal(new SessionBuffer { Id = 1, Path = "/work/a.sql", CursorRow = 3, CursorCol = 5, ScrollRow = 2 }, file.Buffers[0]);
        Assert.Equal(profile, file.Buffers[1].Connection);
        Assert.Equal("tempdb", file.Buffers[1].Database);
        Assert.True(file.Buffers[1].Autosave);
        Assert.False(file.Buffers[0].Autosave);
    }

    [Fact]
    public void No_session_is_no_problem()
    {
        Assert.Null(Store().Load(out var problem));
        Assert.Null(problem);
    }

    [Theory]
    [InlineData("{ not json")]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("[1,2,3]")]
    [InlineData("{\"version\": 99, \"buffers\": []}")]
    public void A_damaged_or_foreign_file_is_ignored_with_a_reason(string content)
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(Path.Combine(_dir, "session.json"), content);
        Assert.Null(Store().Load(out var problem));
        Assert.NotNull(problem);
        Assert.StartsWith("Ignoring session.json", problem);
    }

    [Fact]
    public void Unsaved_text_is_written_and_a_buffer_that_no_longer_needs_it_loses_its_file()
    {
        var store = Store();
        store.Save(Snapshot(0, Entry(1, null, "select 1"), Entry(2, "/work/b.sql", "changed")));
        Assert.Equal("select 1", File.ReadAllText(store.AutosavePath(1)));
        Assert.Equal("changed", File.ReadAllText(store.AutosavePath(2)));
        Assert.Equal("changed", store.ReadAutosave(2));

        // Buffer 2 was saved to its file, buffer 1 closed.
        store.Save(Snapshot(0, Entry(2, "/work/b.sql")));
        Assert.False(File.Exists(store.AutosavePath(1)));
        Assert.False(File.Exists(store.AutosavePath(2)));
        Assert.Null(store.ReadAutosave(2));
    }

    [Fact]
    public void An_unchanged_buffer_is_not_written_again_but_a_new_version_is()
    {
        var store = Store();
        var writes = 0;
        SessionBufferSnapshot Counting(int version, string text) => new(new SessionBuffer { Id = 1 }, version, () => { writes++; return text; });

        store.Save(Snapshot(0, Counting(1, "a")));
        store.Save(Snapshot(0, Counting(1, "a")));
        Assert.Equal(1, writes);
        store.Save(Snapshot(0, Counting(2, "b")));
        Assert.Equal(2, writes);
        Assert.Equal("b", store.ReadAutosave(1));

        // Deleted from under it, the file is written again.
        File.Delete(store.AutosavePath(1));
        store.Save(Snapshot(0, Counting(2, "b")));
        Assert.Equal("b", store.ReadAutosave(1));
    }

    [Fact]
    public void Writes_leave_no_temporary_files_and_replace_what_was_there()
    {
        var store = Store();
        store.Save(Snapshot(0, Entry(1, null, "one")));
        store.Save(Snapshot(0, Entry(1, null, "two", version: 2)));
        Assert.Empty(Directory.EnumerateFiles(_dir, "*.tmp", SearchOption.AllDirectories));
        Assert.Equal("two", store.ReadAutosave(1));
    }

    [Fact]
    public void A_temporary_file_a_crash_left_behind_is_swept_up()
    {
        var store = Store();
        store.Save(Snapshot(0, Entry(1, null, "one")));
        File.WriteAllText(store.AutosavePath(1) + ".tmp", "half");
        File.WriteAllText(store.AutosavePath(9), "orphan");
        store.Save(Snapshot(0, Entry(1, null, "one")));
        Assert.Equal(["1.sql"], Directory.EnumerateFiles(store.AutosaveDirectory).Select(Path.GetFileName));
    }

    [Fact]
    public void The_files_and_the_directory_are_for_their_owner_only()
    {
        if (OperatingSystem.IsWindows()) return; // Unix permissions
        var store = Store();
        store.Save(Snapshot(0, Entry(1, null, "secret script")));
        store.Save(Snapshot(0, Entry(1, null, "secret script v2", version: 2)));

        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(store.SessionPath));
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(store.AutosavePath(1)));
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(store.AutosaveDirectory));
    }

    [Fact]
    public void Clear_forgets_the_session_and_the_text()
    {
        var store = Store();
        store.Save(Snapshot(0, Entry(1, null, "one")));
        store.Clear();
        Assert.False(File.Exists(store.SessionPath));
        Assert.Empty(Directory.EnumerateFiles(store.AutosaveDirectory));
        Assert.Null(store.Load(out _));
    }

    [Fact]
    public void Unicode_text_is_kept_whole_and_without_a_byte_order_mark()
    {
        var store = Store();
        store.Save(Snapshot(0, Entry(1, null, "select N'日本語 é'")));
        Assert.Equal("select N'日本語 é'", store.ReadAutosave(1));
        Assert.NotEqual(0xEF, File.ReadAllBytes(store.AutosavePath(1))[0]);
    }
}
