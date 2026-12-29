using Kiln.Data.Connections;
using Kiln.Session;

namespace Kiln.Tests.Workflow;

/// <summary>Turning the session on disk back into buffers.</summary>
public sealed class SessionRestorerTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "kiln-restore-" + Guid.NewGuid().ToString("N"));
    private readonly string _work;

    public SessionRestorerTests()
    {
        _work = Path.Combine(_dir, "work");
        Directory.CreateDirectory(_work);
    }

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private SessionStore Store() => new(Path.Combine(_dir, "config"));

    private string File_(string name, string text)
    {
        var path = Path.Combine(_work, name);
        File.WriteAllText(path, text);
        return path;
    }

    private static SessionBufferSnapshot Entry(int id, string? path = null, string? unsaved = null, int row = 0, int col = 0, int scroll = 0, ConnectionProfile? connection = null, string? database = null) =>
        new(new SessionBuffer { Id = id, Path = path, CursorRow = row, CursorCol = col, ScrollRow = scroll, Connection = connection, Database = database }, 1, unsaved is null ? null : () => unsaved);

    private SessionStore Saved(int active, params SessionBufferSnapshot[] buffers)
    {
        var store = Store();
        store.Save(new SessionSnapshot(active, buffers));
        return store;
    }

    [Fact]
    public void A_clean_file_buffer_comes_back_from_its_file_at_its_cursor()
    {
        var path = File_("a.sql", "select 1\nselect 22\nselect 333");
        var restored = SessionRestorer.Restore(Saved(0, Entry(1, path, row: 1, col: 4)), out var problem)!;

        Assert.Null(problem);
        var b = Assert.Single(restored.Buffers);
        Assert.Equal(path, b.Editor.Path);
        Assert.Equal("select 1\nselect 22\nselect 333", b.Editor.FullText);
        Assert.False(b.Editor.IsDirty);
        Assert.Equal((1, 4), (b.Editor.Text.CursorRow, b.Editor.Text.CursorCol));
        Assert.Equal(1, b.Id);
        Assert.Null(restored.Notice);
    }

    [Fact]
    public void A_cursor_past_the_end_of_a_file_that_has_shrunk_is_brought_back_in()
    {
        var path = File_("a.sql", "ab\ncd");
        var b = SessionRestorer.Restore(Saved(0, Entry(1, path, row: 40, col: 40, scroll: 99)), out _)!.Buffers[0];
        Assert.Equal((1, 2), (b.Editor.Text.CursorRow, b.Editor.Text.CursorCol));
        Assert.True(b.Editor.ScrollRow <= 1);
    }

    [Fact]
    public void Unsaved_changes_to_a_file_are_put_back_and_make_the_buffer_dirty()
    {
        var path = File_("a.sql", "select 1");
        var restored = SessionRestorer.Restore(Saved(0, Entry(1, path, unsaved: "select 1\nselect 2")), out _)!;
        var e = restored.Buffers[0].Editor;
        Assert.Equal("select 1\nselect 2", e.FullText);
        Assert.True(e.IsDirty);
        Assert.Equal(path, e.Path);
        Assert.Contains("1 with unsaved changes", restored.Notice);

        // Undo has nothing to unwind into, but typing back to the file's text is clean again through Undo/Redo's own comparison.
        Assert.False(e.CanUndo);
    }

    [Fact]
    public void Autosaved_text_equal_to_the_file_leaves_the_buffer_clean()
    {
        var path = File_("a.sql", "select 1\r\nselect 2");
        var b = SessionRestorer.Restore(Saved(0, Entry(1, path, unsaved: "select 1\nselect 2")), out _)!.Buffers[0];
        Assert.False(b.Editor.IsDirty);
        Assert.Equal("\r\n", b.Editor.Newline);
    }

    [Fact]
    public void A_buffer_with_no_file_comes_back_from_its_autosave_and_is_dirty()
    {
        var restored = SessionRestorer.Restore(Saved(0, Entry(1, unsaved: "select 'draft'", row: 0, col: 3)), out _)!;
        var b = restored.Buffers[0];
        Assert.Null(b.Editor.Path);
        Assert.Equal("select 'draft'", b.Editor.FullText);
        Assert.True(b.Editor.IsDirty);
        Assert.Equal(3, b.Editor.Text.CursorCol);
    }

    [Fact]
    public void A_file_that_has_gone_is_left_out_with_a_notice_but_one_with_unsaved_text_stays_as_a_new_file()
    {
        var kept = File_("kept.sql", "select 1");
        var gone = Path.Combine(_work, "gone.sql");
        var deleted = Path.Combine(_work, "deleted.sql");
        var store = Saved(0, Entry(1, kept), Entry(2, gone), Entry(3, deleted, unsaved: "work in progress"));

        var restored = SessionRestorer.Restore(store, out _)!;
        Assert.Equal([1, 3], restored.Buffers.Select(b => b.Id));
        Assert.Equal("work in progress", restored.Buffers[1].Editor.FullText);
        Assert.True(restored.Buffers[1].Editor.IsDirty);
        Assert.Equal(deleted, restored.Buffers[1].Editor.Path);
        Assert.Contains("1 file no longer exist", restored.Notice);
    }

    [Fact]
    public void Query_numbers_come_back_and_buffers_without_one_get_the_next()
    {
        static SessionBufferSnapshot Numbered(int id, int number)
        {
            var s = Entry(id, unsaved: "x");
            return s with { Entry = s.Entry with { QueryNumber = number } };
        }

        // 3 twice is a hand edit; 0 is what an older Kiln's file reads as.
        var store = Saved(0, Numbered(1, 3), Numbered(2, 0), Entry(3, File_("a.sql", "a")), Numbered(4, 3), Numbered(5, 1));
        Assert.Equal(["[Query 3]", "[Query 4]", "a.sql", "[Query 5]", "[Query 1]"], SessionRestorer.Restore(store, out _)!.Buffers.Select(b => b.Editor.DisplayName));

        var old = Saved(0, Entry(1, unsaved: "x"), Entry(2, unsaved: "y"));
        Assert.Equal(["[Query 1]", "[Query 2]"], SessionRestorer.Restore(old, out _)!.Buffers.Select(b => b.Editor.DisplayName));
    }

    [Fact]
    public void Nothing_left_to_restore_gives_no_session_and_forgets_orphaned_text()
    {
        var store = Saved(0, Entry(1, Path.Combine(_work, "gone.sql")));
        Assert.Null(SessionRestorer.Restore(store, out var problem));
        Assert.Contains("no longer exist", problem);
    }

    [Fact]
    public void The_active_buffer_is_the_one_that_was_in_front_even_when_earlier_ones_are_dropped()
    {
        var b = File_("b.sql", "b");
        var c = File_("c.sql", "c");
        var store = Saved(2, Entry(1, Path.Combine(_work, "gone.sql")), Entry(2, b), Entry(3, c));
        var restored = SessionRestorer.Restore(store, out _)!;
        Assert.Equal(1, restored.ActiveIndex);
        Assert.Equal(c, restored.Buffers[restored.ActiveIndex].Editor.Path);
    }

    [Fact]
    public void An_active_index_out_of_range_is_clamped()
    {
        var path = File_("a.sql", "a");
        Assert.Equal(0, SessionRestorer.Restore(Saved(0, Entry(1, path)), out _)!.ActiveIndex);
        var store = Saved(0, Entry(1, path));
        File.WriteAllText(store.SessionPath, File.ReadAllText(store.SessionPath).Replace("\"active\": 0", "\"active\": 7"));
        Assert.Equal(0, SessionRestorer.Restore(store, out _)!.ActiveIndex);
    }

    [Fact]
    public void Ids_are_kept_so_autosave_files_are_found_and_new_ids_do_not_collide()
    {
        var restored = SessionRestorer.Restore(Saved(0, Entry(4, unsaved: "x"), Entry(9, unsaved: "y")), out _)!;
        Assert.Equal([4, 9], restored.Buffers.Select(b => b.Id));
        Assert.Equal(10, restored.NextBufferId);
    }

    [Fact]
    public void Each_buffer_remembers_where_it_was_connected_without_a_password()
    {
        var path = File_("a.sql", "select 1");
        var profile = new ConnectionProfile("prod", "db1", "Sales", AuthenticationKind.SqlLogin, "bob", true);
        var b = SessionRestorer.Restore(Saved(0, Entry(1, path, connection: profile, database: "tempdb")), out _)!.Buffers[0];

        Assert.NotNull(b.Deferred);
        Assert.Equal("prod", b.Deferred!.DisplayName);
        Assert.True(b.Deferred.NeedsPassword);
        Assert.Contains("Initial Catalog=tempdb", b.Deferred.ConnectionString);
        Assert.Null(b.Opener);
        Assert.Null(b.Session);
    }

    [Fact]
    public void A_file_given_on_the_command_line_comes_in_front_of_the_session()
    {
        var a = File_("a.sql", "a");
        var b = File_("b.sql", "b");
        var restored = SessionRestorer.Restore(Saved(0, Entry(1, a), Entry(2, b)), out _)!;

        // Already open: switched to.
        var again = restored.WithFile(b, Kiln.Editor.EditorState.Open(b, "b"));
        Assert.Equal(1, again.ActiveIndex);
        Assert.Equal(2, again.Buffers.Count);

        // Not open: added at the end and in front.
        var c = File_("c.sql", "c");
        var added = restored.WithFile(c, Kiln.Editor.EditorState.Open(c, "c"));
        Assert.Equal(3, added.Buffers.Count);
        Assert.Equal(2, added.ActiveIndex);
        Assert.Equal(c, added.Buffers[2].Editor.Path);
        Assert.Equal(restored.NextBufferId, added.Buffers[2].Id);
        Assert.Equal(restored.NextBufferId + 1, added.NextBufferId);
    }

    [Fact]
    public void A_session_of_one_untouched_empty_buffer_gives_way_to_the_file()
    {
        var restored = SessionRestorer.Restore(Saved(0, Entry(1)), out _)!;
        var c = File_("c.sql", "c");
        var added = restored.WithFile(c, Kiln.Editor.EditorState.Open(c, "c"));
        Assert.Single(added.Buffers);
        Assert.Equal(c, added.Buffers[0].Editor.Path);
    }

    [Fact]
    public void A_file_that_has_not_been_created_yet_can_be_named_on_the_command_line()
    {
        var restored = SessionRestorer.Restore(Saved(0, Entry(1, File_("a.sql", "a"))), out _)!;
        var fresh = Path.Combine(_work, "new.sql");
        var added = restored.WithFile(fresh, new Kiln.Editor.EditorState { Path = fresh });
        Assert.Equal(fresh, added.Buffers[added.ActiveIndex].Editor.Path);
    }
}
