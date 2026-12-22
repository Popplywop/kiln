using ConsoleForge.Core;

using Kiln.Completion;
using Kiln.Data.Catalog;
using Kiln.Data.Completion;
using Kiln.Settings;

using static Kiln.Tests.Buffers.BufferTests;

namespace Kiln.Tests.Completion;

/// <summary>
/// The completion list for names on other databases and linked servers, in the model: what is asked for (once), how a list shows
/// that it is waiting, and what happens when the answer comes, fails, or comes too late.
/// </summary>
public class KilnModelRemoteCompletionTests
{
    private static readonly RemoteKey AdventureKey = new(RemoteKind.Database, Database: "AdventureWorks2022");
    private static readonly RemoteKey CatalogsKey = new(RemoteKind.Catalogs, "LS1");
    private static readonly RemoteKey ColumnsKey = new(RemoteKind.Columns, "LS1", "Alpha", "dbo", "RemoteOne");

    // A connected main screen whose own database (master) has been read, with a catalog to ask through.
    private static KilnModel Model(string text = "")
    {
        var m = InMain(text) with
        {
            Catalog = new CatalogClient("Server=nowhere;User Id=u;Password=p;TrustServerCertificate=true"),
            StoredSettings = new KilnSettings { Autocomplete = true },
            SettingsPath = Path.Combine(Path.GetTempPath(), "kiln-remote-completion-tests-" + Guid.NewGuid().ToString("N") + ".json"),
        };
        m = Send(m, new WindowResizeMsg(120, 40));
        m = Send(m, new SchemaLoadedMsg("srv", "master", MultiPartCompletionTests.Local, m.ActiveId));
        return m with { Editor = m.Editor.WithCursorAt(text.Length) };
    }

    // Types a character at a time and keeps the last command: what a keystroke asked the runtime for.
    private static (KilnModel Model, ICmd? Cmd) TypeStep(KilnModel m, string text)
    {
        ICmd? last = null;
        foreach (var ch in text)
        {
            (m, last) = Step(m, Key(ConsoleKey.A, ch));
        }
        return (m, last);
    }

    // How many reads a step started: entries that came into the caches as "loading". A keystroke always has a command (the highlighter's), so the command itself says nothing.
    private static int Asked(KilnModel before, KilnModel after) =>
        after.Remotes.Count(e => e.Value.Loading && !before.Remotes.ContainsKey(e.Key))
        + after.Schemas.Count(e => e.Value.Loading && !(before.Schemas.TryGetValue(e.Key, out var b) && b.Loading));

    private static string[] Labels(KilnModel m) => [.. m.ActiveCompletion!.Items.Select(i => i.Label)];

    private static string AdventureEntry => KilnModel.SchemaKey("srv", "AdventureWorks2022");

    // ── Asking ───────────────────────────────────────────────────────────────

    [Fact]
    public void A_database_dot_shows_loading_and_reads_that_database_once()
    {
        var (m, cmd) = TypeStep(Model("SELECT * FROM "), "AdventureWorks2022.");

        Assert.NotNull(cmd);
        Assert.Equal(["loading…"], Labels(m));
        Assert.True(m.Schemas[AdventureEntry].Loading);
        Assert.Null(m.Schemas[AdventureEntry].Snapshot);

        // Typing on, or asking for the list again, does not ask again while it is on its way.
        var typed = TypeStep(m, "S").Model;
        Assert.Equal(0, Asked(m, typed));
        Assert.Equal(["loading…"], Labels(typed));
        Assert.Equal(0, Asked(typed, Step(typed, Key(ConsoleKey.Spacebar, ' ', ctrl: true)).Model));
    }

    [Fact]
    public void The_answer_fills_the_open_list_in_place_of_the_loading_row()
    {
        var (m, _) = TypeStep(Model("SELECT * FROM "), "AdventureWorks2022.");

        var filled = Send(m, new SchemaLoadedMsg("srv", "AdventureWorks2022", MultiPartCompletionTests.Adventure, m.ActiveId));

        Assert.Contains("Sales", Labels(filled));
        Assert.DoesNotContain("loading…", Labels(filled));
        Assert.NotNull(filled.Schemas[AdventureEntry].Snapshot);
        Assert.False(filled.Schemas[AdventureEntry].Loading);
        // Later keystrokes use it, and nothing is asked for.
        var narrowed = TypeStep(filled, "Sa").Model;
        Assert.Equal(0, Asked(filled, narrowed));
        Assert.Equal(["Sales"], Labels(narrowed));
    }

    [Fact]
    public void A_database_already_read_is_not_read_again()
    {
        var m = Model("SELECT * FROM ");
        m = Send(m, new SchemaLoadedMsg("srv", "AdventureWorks2022", MultiPartCompletionTests.Adventure, m.ActiveId));
        var typed = TypeStep(m, "AdventureWorks2022.Sales.").Model;

        Assert.Equal(0, Asked(m, typed));
        Assert.Contains("Customer", Labels(typed));
    }

    [Fact]
    public void A_linked_server_dot_asks_for_its_databases_and_the_answer_fills_the_list()
    {
        var (m, cmd) = TypeStep(Model("SELECT * FROM "), "LS1.");

        Assert.NotNull(cmd);
        Assert.Equal(["loading…"], Labels(m));
        Assert.True(m.Remotes[KilnModel.RemoteCacheKey("srv", CatalogsKey)].Loading);
        Assert.Equal(0, Asked(m, TypeStep(m, "A").Model));

        var filled = Send(m, new RemoteLoadedMsg("srv", CatalogsKey, (IReadOnlyList<string>)["Alpha", "master"], m.ActiveId));
        Assert.Equal(["Alpha", "master"], Labels(filled));
        Assert.Equal(CompletionKind.Database, filled.ActiveCompletion!.Items[0].Kind);
    }

    [Fact]
    public void The_columns_of_a_4_part_table_are_read_on_first_use_with_an_alias()
    {
        var (m, cmd) = TypeStep(Model("SELECT * FROM LS1.Alpha.dbo.RemoteOne r WHERE "), "r.");

        Assert.NotNull(cmd);
        Assert.Equal(["loading…"], Labels(m));
        Assert.True(m.Remotes[KilnModel.RemoteCacheKey("srv", ColumnsKey)].Loading);

        var filled = Send(m, new RemoteLoadedMsg("srv", ColumnsKey, (IReadOnlyList<SchemaColumn>)[new SchemaColumn("RemoteId", "int", false)], m.ActiveId));
        Assert.Equal(["RemoteId"], Labels(filled));
    }

    [Fact]
    public void Several_keys_a_list_waits_for_are_each_asked_for_once()
    {
        // A table from another database and one from a linked server: two columns lists wanted by the select list.
        var (m, cmd) = TypeStep(Model("SELECT  FROM AdventureWorks2022.Sales.Customer c JOIN LS1.Alpha.dbo.RemoteOne r ON 1 = 1"), "");
        m = m with { Editor = m.Editor.WithCursorAt("SELECT ".Length) };
        (m, cmd) = Step(m, Key(ConsoleKey.Spacebar, ' ', ctrl: true));

        Assert.NotNull(cmd);
        Assert.True(m.Schemas[AdventureEntry].Loading);
        Assert.True(m.Remotes[KilnModel.RemoteCacheKey("srv", ColumnsKey)].Loading);
        Assert.Equal(0, Asked(m, Step(m, new ClockMsg(DateTimeOffset.UnixEpoch)).Model));
    }

    [Fact]
    public void A_second_buffer_on_the_same_server_does_not_ask_what_is_in_flight()
    {
        var (m, _) = TypeStep(Model("SELECT * FROM "), "LS1.");
        var other = Send(m, new NewBufferMsg());
        other = Send(other, new WindowResizeMsg(120, 40));
        var typed = TypeStep(other, "SELECT * FROM LS1.").Model;

        Assert.Equal(["loading…"], Labels(typed));
        Assert.Equal(0, Asked(other, typed));
    }

    [Fact]
    public void Nothing_is_asked_for_when_there_is_no_catalog_to_ask()
    {
        var m = Model("SELECT * FROM ") with { Catalog = null };
        var typed = TypeStep(m, "LS1.").Model;

        Assert.Empty(typed.Remotes);
    }

    // ── Answers ──────────────────────────────────────────────────────────────

    [Fact]
    public void An_answer_for_a_buffer_that_is_gone_is_kept_and_opens_nothing()
    {
        // As with the schema: the cache is the window's, the buffer only says who asked.
        var m = Model("SELECT 1");
        Assert.DoesNotContain(m.AllBuffers, b => b.Id == 999);

        var linked = Send(m, new RemoteLoadedMsg("srv", CatalogsKey, (IReadOnlyList<string>)["Alpha"], 999));
        Assert.Null(linked.ActiveCompletion);
        Assert.Equal(["Alpha"], (IReadOnlyList<string>)linked.Remotes[KilnModel.RemoteCacheKey("srv", CatalogsKey)].Value!);

        var failed = Send(m, new RemoteLoadFailedMsg("srv", ColumnsKey, "boom", 999));
        Assert.Equal("boom", failed.Remotes[KilnModel.RemoteCacheKey("srv", ColumnsKey)].Error);
        Assert.Null(failed.Notice);

        var database = Send(m, new SchemaLoadedMsg("srv", "AdventureWorks2022", MultiPartCompletionTests.Adventure, 999));
        Assert.NotNull(database.Schemas[AdventureEntry].Snapshot);
        Assert.Null(database.ActiveCompletion);
    }

    [Fact]
    public void An_answer_reaches_the_open_list_even_when_another_buffer_asked_for_it()
    {
        var (m, _) = TypeStep(Model("SELECT * FROM "), "LS1.");

        var filled = Send(m, new RemoteLoadedMsg("srv", CatalogsKey, (IReadOnlyList<string>)["Alpha"], m.ActiveId + 7));

        Assert.Equal(["Alpha"], Labels(filled));
    }

    [Fact]
    public void An_answer_that_is_not_what_the_list_waits_for_changes_nothing_in_it()
    {
        var (m, _) = TypeStep(Model("SELECT * FROM "), "LS1.");
        var before = m.ActiveCompletion;

        // Another question, and the same question asked through another server.
        var other = Send(m, new RemoteLoadedMsg("srv", new RemoteKey(RemoteKind.Catalogs, "OTHER"), (IReadOnlyList<string>)["x"], m.ActiveId));
        Assert.Same(before, other.ActiveCompletion);
        var elsewhere = Send(m, new RemoteLoadedMsg("elsewhere", CatalogsKey, (IReadOnlyList<string>)["x"], m.ActiveId));
        Assert.Same(before, elsewhere.ActiveCompletion);
        Assert.Contains(KilnModel.RemoteCacheKey("elsewhere", CatalogsKey), elsewhere.Remotes.Keys);
    }

    [Fact]
    public void A_list_that_was_closed_or_moved_on_is_not_brought_back_by_an_answer()
    {
        var (m, _) = TypeStep(Model("SELECT * FROM "), "LS1.");
        var closed = Send(m, Key(ConsoleKey.Escape));
        Assert.Null(closed.ActiveCompletion);
        var after = Send(closed, new RemoteLoadedMsg("srv", CatalogsKey, (IReadOnlyList<string>)["Alpha"], m.ActiveId));
        Assert.Null(after.ActiveCompletion);
        Assert.NotNull(after.Remotes[KilnModel.RemoteCacheKey("srv", CatalogsKey)].Value);

        // Typed past the linked server's dot, onto something else: the answer is for a context that is gone.
        var moved = TypeStep(Model("SELECT * FROM "), "LS1.").Model;
        moved = Send(moved, Key(ConsoleKey.Backspace, '\b'));
        moved = Send(moved, Key(ConsoleKey.Backspace, '\b'));
        moved = Type(moved, "x");
        var late = Send(moved, new RemoteLoadedMsg("srv", CatalogsKey, (IReadOnlyList<string>)["Alpha"], m.ActiveId));
        Assert.DoesNotContain("Alpha", (late.ActiveCompletion?.Items ?? []).Select(i => i.Label));
    }

    [Fact]
    public void An_answer_for_an_old_version_of_the_text_does_not_replace_the_list_of_the_new_one()
    {
        var (m, _) = TypeStep(Model("SELECT * FROM "), "LS1.");
        // The list is still about LS1., but the text under it has changed since: the list was dropped with it.
        var typed = Type(m, "Al");
        Assert.Equal("Al", typed.ActiveCompletion?.Prefix ?? "Al");
        var late = Send(typed, new RemoteLoadedMsg("srv", CatalogsKey, (IReadOnlyList<string>)["Alpha", "Beta"], m.ActiveId));
        Assert.Equal(["Alpha"], Labels(late));
        Assert.Equal("Al", late.ActiveCompletion!.Prefix);
    }

    // ── Failing ──────────────────────────────────────────────────────────────

    [Fact]
    public void A_timeout_or_an_error_is_a_dim_row_and_is_not_tried_again_by_typing_or_by_asking()
    {
        var (m, _) = TypeStep(Model("SELECT * FROM "), "LS1.");

        var failed = Send(m, new RemoteLoadFailedMsg("srv", CatalogsKey, "Execution Timeout Expired.", m.ActiveId));

        var row = Assert.Single(failed.ActiveCompletion!.Items);
        Assert.Equal(CompletionKind.Status, row.Kind);
        Assert.Equal("could not read: Execution Timeout Expired.", row.Label);
        Assert.Equal(0, failed.ActiveCompletion.Choices);

        Assert.Equal(0, Asked(failed, TypeStep(failed, "A").Model));
        Assert.Equal(0, Asked(failed, Step(failed, Key(ConsoleKey.Spacebar, ' ', ctrl: true)).Model));
        Assert.Equal(0, Asked(failed, Step(failed, new ClockMsg(DateTimeOffset.UnixEpoch)).Model));
    }

    [Fact]
    public void A_database_that_could_not_be_read_says_why_in_the_list_without_a_notice()
    {
        var (m, _) = TypeStep(Model("SELECT * FROM "), "AdventureWorks2022.");

        var failed = Send(m, new SchemaLoadFailedMsg("srv", "AdventureWorks2022", "The database is not accessible.", m.ActiveId));

        Assert.Equal("could not read: The database is not accessible.", Assert.Single(failed.ActiveCompletion!.Items).Label);
        Assert.Null(failed.Notice);
        Assert.Equal(0, Asked(failed, TypeStep(failed, "S").Model));
    }

    // ── The list with a row that is not a candidate ──────────────────────────

    [Fact]
    public void Enter_and_Tab_leave_a_list_of_only_loading_to_the_editor_and_the_list_closes()
    {
        var (m, _) = TypeStep(Model("SELECT * FROM "), "LS1.");

        var entered = Send(m, Key(ConsoleKey.Enter, '\r'));

        Assert.Equal("SELECT * FROM LS1.\n", entered.Editor.FullText);
        Assert.Null(entered.ActiveCompletion);
        Assert.Equal(m.ActiveCompletion, Send(m, Key(ConsoleKey.DownArrow)).ActiveCompletion);
    }

    [Fact]
    public void The_pick_never_lands_on_a_status_row_and_Enter_takes_a_candidate()
    {
        var m = Model("SELECT  FROM LS1.Alpha.dbo.RemoteOne r");
        m = m with { Editor = m.Editor.WithCursorAt("SELECT ".Length) };
        m = Send(m, Key(ConsoleKey.Spacebar, ' ', ctrl: true));
        var open = m.ActiveCompletion!;

        Assert.Equal(CompletionKind.Status, open.Items[^1].Kind);
        Assert.True(open.Choices > 0 && open.Choices < open.Items.Count);

        var up = Send(m, Key(ConsoleKey.UpArrow));
        Assert.Equal(open.Choices - 1, up.ActiveCompletion!.Pick.SelectedIndex);
        var down = Send(up, Key(ConsoleKey.DownArrow));
        Assert.Equal(0, down.ActiveCompletion!.Pick.SelectedIndex);
        var page = Send(m, Key(ConsoleKey.PageDown));
        Assert.True(page.ActiveCompletion!.Pick.SelectedIndex < open.Choices);

        var taken = Send(up, Key(ConsoleKey.Enter, '\r'));
        Assert.DoesNotContain("loading", taken.Editor.FullText);
        Assert.Null(taken.ActiveCompletion);
    }

    [Fact]
    public void Accepting_a_database_inserts_it_with_its_dot_and_reopens_for_its_schemas()
    {
        var m = Model("SELECT * FROM ");
        m = Send(m, new SchemaLoadedMsg("srv", "AdventureWorks2022", MultiPartCompletionTests.Adventure, m.ActiveId));
        m = Type(m, "Adventure");
        Assert.Equal("AdventureWorks2022", m.ActiveCompletion!.Picked.Label);

        var taken = Send(m, Key(ConsoleKey.Enter, '\r'));

        Assert.Equal("SELECT * FROM AdventureWorks2022.", taken.Editor.FullText);
        Assert.Contains("Sales", Labels(taken));
    }

    // ── Refresh ──────────────────────────────────────────────────────────────

    [Fact]
    public void Refreshing_forgets_the_other_databases_and_the_linked_servers_but_not_what_is_in_flight()
    {
        var m = Model("SELECT * FROM ");
        m = Send(m, new SchemaLoadedMsg("srv", "AdventureWorks2022", MultiPartCompletionTests.Adventure, m.ActiveId));
        m = Send(m, new RemoteLoadedMsg("srv", CatalogsKey, (IReadOnlyList<string>)["Alpha"], m.ActiveId));
        m = Send(m, new RemoteLoadFailedMsg("srv", ColumnsKey, "boom", m.ActiveId));
        var inFlight = new RemoteKey(RemoteKind.Catalogs, "SLOW");
        m = m with { Remotes = m.Remotes.SetItem(KilnModel.RemoteCacheKey("srv", inFlight), new RemoteEntry(null, Loading: true)) };

        var (refreshed, cmd) = Step(m, new RefreshSchemaMsg());

        Assert.NotNull(cmd);
        Assert.DoesNotContain(AdventureEntry, refreshed.Schemas.Keys);
        Assert.DoesNotContain(KilnModel.RemoteCacheKey("srv", CatalogsKey), refreshed.Remotes.Keys);
        Assert.DoesNotContain(KilnModel.RemoteCacheKey("srv", ColumnsKey), refreshed.Remotes.Keys);
        Assert.Contains(KilnModel.RemoteCacheKey("srv", inFlight), refreshed.Remotes.Keys);
        // The connected database is read again, keeping what it has until then.
        Assert.True(refreshed.Schemas[KilnModel.SchemaKey("srv", "master")].Loading);
        Assert.NotNull(refreshed.CurrentSchema);
    }

    [Fact]
    public void After_a_refresh_a_failed_linked_read_is_asked_again_when_next_wanted()
    {
        var (m, _) = TypeStep(Model("SELECT * FROM "), "LS1.");
        var failed = Send(Send(m, new RemoteLoadFailedMsg("srv", CatalogsKey, "down", m.ActiveId)), Key(ConsoleKey.Escape));
        Assert.Equal(0, Asked(failed, Step(failed, new ClockMsg(DateTimeOffset.UnixEpoch)).Model));

        // Refreshing with the list closed asks for nothing yet: the entry is gone and the next list that wants it asks.
        var refreshed = Send(failed, new RefreshSchemaMsg());
        Assert.DoesNotContain(KilnModel.RemoteCacheKey("srv", CatalogsKey), refreshed.Remotes.Keys);
        var (again, cmd) = Step(refreshed, Key(ConsoleKey.Spacebar, ' ', ctrl: true));

        Assert.NotNull(cmd);
        Assert.True(again.Remotes[KilnModel.RemoteCacheKey("srv", CatalogsKey)].Loading);
    }

    [Fact]
    public void Refreshing_with_a_list_open_that_shows_an_error_tries_it_again_at_once()
    {
        var (m, _) = TypeStep(Model("SELECT * FROM "), "LS1.");
        var failed = Send(m, new RemoteLoadFailedMsg("srv", CatalogsKey, "down", m.ActiveId));
        Assert.StartsWith("could not read", Labels(failed)[0]);

        var refreshed = Send(failed, new RefreshSchemaMsg());

        Assert.True(refreshed.Remotes[KilnModel.RemoteCacheKey("srv", CatalogsKey)].Loading);
    }

    [Fact]
    public void Another_servers_answers_are_not_touched_by_a_refresh()
    {
        var m = Model("");
        m = Send(m, new RemoteLoadedMsg("elsewhere", CatalogsKey, (IReadOnlyList<string>)["x"], m.ActiveId));

        Assert.Contains(KilnModel.RemoteCacheKey("elsewhere", CatalogsKey), Send(m, new RefreshSchemaMsg()).Remotes.Keys);
    }
}
