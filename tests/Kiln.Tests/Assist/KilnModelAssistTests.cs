using ConsoleForge.Core;

using Kiln.Completion;
using Kiln.Connection;
using Kiln.Data.Catalog;
using Kiln.Data.Completion;
using Kiln.Editor;
using Kiln.Keys;
using Kiln.Settings;
using Kiln.Tests.Completion;

using static Kiln.Tests.Buffers.BufferTests;

namespace Kiln.Tests.Assist;

/// <summary>Go to definition, peek, expanding *, hover and signature help as the model runs them: the keys, the buffers, undo, and what a box does when the answer is late.</summary>
public class KilnModelAssistTests
{
    private const string Adventure = "AdventureWorks2022";

    // A connected main screen on a made-up server, with the AdventureWorks-shaped schema read for its database.
    private static KilnModel Model(string marked, bool vim = false)
    {
        var (text, at) = Completion.Assist.Split(marked);
        var opener = new SessionOpener("Server=nowhere;User Id=u;Password=p;TrustServerCertificate=true", "dev");
        var m = InMain(text) with
        {
            Opener = opener,
            Catalog = new CatalogClient("Server=nowhere;User Id=u;Password=p;TrustServerCertificate=true"),
            StoredSettings = new KilnSettings { Autocomplete = true },
            SettingsPath = Path.Combine(Path.GetTempPath(), "kiln-assist-tests-" + Guid.NewGuid().ToString("N") + ".json"),
        };
        m = Send(m, new WindowResizeMsg(120, 40));
        m = m with { Editor = m.Editor.WithVim(vim) };
        // The connected database is master, which knows the other databases and the linked server by name; the tables are AdventureWorks' own, which keeps the tests short.
        var master = new SchemaSnapshot(TestSchema.Snapshot.Objects, TestSchema.Snapshot.Routines)
        {
            Database = "master",
            Databases = ["master", Adventure],
            LinkedServers = ["LS1"],
        };
        m = Send(m, new SchemaLoadedMsg(opener.Key, "master", master, m.ActiveId));
        return m with { Editor = m.Editor.WithCursorAt(at) };
    }

    private static KeyMsg AltKey(ConsoleKey key) => Key(key, alt: true);

    private static ObjectDefinition ProcDefinition(string database = Adventure) =>
        new(database, "dbo", "uspGetBillOfMaterials", "P", "CREATE OR ALTER PROCEDURE dbo.uspGetBillOfMaterials\nAS\nSELECT 1;");

    // ── Go to definition ─────────────────────────────────────────────────────

    [Theory]
    [InlineData(ConsoleKey.F12, false)]
    [InlineData(ConsoleKey.G, true)]
    public void The_definition_keys_ask_the_server_for_the_name_under_the_cursor(ConsoleKey key, bool alt)
    {
        var m = Model("EXEC dbo.uspGet|BillOfMaterials");
        var (asked, cmd) = Step(m, Key(key, alt: alt));

        Assert.NotNull(cmd);
        Assert.Equal(1, asked.AssistRequestId);
        Assert.Equal("Reading dbo.uspGetBillOfMaterials…", asked.Notice);
        Assert.Single(asked.Buffers);
    }

    [Fact]
    public void The_definition_opens_in_a_new_buffer_on_the_same_connection_in_the_objects_database()
    {
        var m = Model("EXEC dbo.uspGet|BillOfMaterials");
        var asked = Send(m, Key(ConsoleKey.F12));
        var key = asked.ServerKey;

        var opened = Send(asked, new DefinitionReadMsg(asked.AssistRequestId, DefinitionMode.Open, key, asked.ActiveId, ProcDefinition()));

        Assert.Equal(2, opened.Buffers.Count);
        Assert.Equal(1, opened.ActiveIndex);
        Assert.Equal("CREATE OR ALTER PROCEDURE dbo.uspGetBillOfMaterials\nAS\nSELECT 1;", opened.Editor.FullText);
        Assert.Equal("dbo.uspGetBillOfMaterials", opened.Editor.DisplayName);
        Assert.Equal(asked.NextQueryNumber, opened.NextQueryNumber);
        Assert.False(opened.Editor.IsDirty);
        Assert.Null(opened.Editor.Path);
        Assert.Equal(Adventure, opened.Info!.Database);
        Assert.Same(m.Opener, opened.Opener);
        Assert.Same(m.Catalog, opened.Catalog);
        Assert.Null(opened.Session);
        // The buffer it was asked from is as it was.
        Assert.Equal("EXEC dbo.uspGetBillOfMaterials", opened.Buffers[0].Editor.FullText);
    }

    [Fact]
    public void A_second_go_to_definition_opens_a_second_buffer_and_an_older_reply_is_dropped()
    {
        var m = Send(Model("EXEC dbo.uspGet|BillOfMaterials"), Key(ConsoleKey.F12));
        var firstId = m.AssistRequestId;
        m = Send(m, Key(ConsoleKey.F12));

        var late = Send(m, new DefinitionReadMsg(firstId, DefinitionMode.Open, m.ServerKey, m.ActiveId, ProcDefinition()));
        Assert.Single(late.Buffers);

        var opened = Send(m, new DefinitionReadMsg(m.AssistRequestId, DefinitionMode.Open, m.ServerKey, m.ActiveId, ProcDefinition()));
        Assert.Equal(2, opened.Buffers.Count);
    }

    [Fact]
    public void A_failed_read_is_a_notice_and_opens_nothing()
    {
        var m = Send(Model("EXEC dbo.uspGet|BillOfMaterials"), Key(ConsoleKey.F12));
        var failed = Send(m, new DefinitionFailedMsg(m.AssistRequestId, DefinitionMode.Open, "No such object"));

        Assert.Single(failed.Buffers);
        Assert.True(failed.NoticeIsError);
        Assert.Contains("No such object", failed.Notice);
    }

    [Fact]
    public void A_column_goes_to_its_table_and_a_cte_or_a_linked_server_says_why_not()
    {
        var column = Send(Model("SELECT p.Na|me FROM Production.Product p"), Key(ConsoleKey.F12));
        Assert.Equal(1, column.AssistRequestId);
        Assert.Equal("Reading Production.Product…", column.Notice);

        var cte = Send(Model("WITH c AS (SELECT 1 AS x) SELECT * FROM |c"), Key(ConsoleKey.F12));
        Assert.Equal(0, cte.AssistRequestId);
        Assert.Contains("no definition", cte.Notice);

        var linked = Send(Model("SELECT * FROM LS1.Alpha.dbo.Remote|One"), Key(ConsoleKey.F12));
        Assert.Equal(0, linked.AssistRequestId);
    }

    [Fact]
    public void A_name_in_another_database_is_read_there()
    {
        var m = Model("EXEC AdventureWorks2022.dbo.uspGet|BillOfMaterials");
        var (waiting, cmd) = Step(m, Key(ConsoleKey.F12));

        // Its schema has not been read: the answer is waited for, and the read is on its way.
        Assert.NotNull(waiting.AssistWaiting);
        Assert.True(waiting.Schemas[KilnModel.SchemaKey(m.ServerKey!, Adventure)].Loading);
        Assert.NotNull(cmd);

        var arrived = Send(waiting, new SchemaLoadedMsg(m.ServerKey!, Adventure, TestSchema.Snapshot, m.ActiveId));
        Assert.Null(arrived.AssistWaiting);
        Assert.Equal(1, arrived.AssistRequestId);
    }

    [Fact]
    public void A_waiting_assist_is_forgotten_when_the_cursor_moves()
    {
        var m = Model("EXEC AdventureWorks2022.dbo.uspGet|BillOfMaterials");
        var waiting = Send(m, Key(ConsoleKey.F12));
        Assert.NotNull(waiting.AssistWaiting);

        var moved = Send(waiting, Key(ConsoleKey.LeftArrow));
        Assert.Null(moved.AssistWaiting);
        var arrived = Send(moved, new SchemaLoadedMsg(m.ServerKey!, Adventure, TestSchema.Snapshot, m.ActiveId));
        Assert.Equal(0, arrived.AssistRequestId);
    }

    // ── Peek ─────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(true, ConsoleKey.F12)]
    [InlineData(true, ConsoleKey.P)]
    public void Peek_opens_a_box_that_fills_when_the_text_arrives(bool alt, ConsoleKey key)
    {
        var m = Send(Model("EXEC dbo.uspGet|BillOfMaterials"), Key(key, alt: alt));
        var peek = Assert.IsType<PeekOverlay>(m.Overlay);
        Assert.Null(peek.Definition);

        var lines = ConsoleForge.Styling.StyledText.Lines("CREATE OR ALTER PROCEDURE x\nAS\nSELECT 1;", []);
        var shown = Send(m, new DefinitionReadMsg(peek.RequestId, DefinitionMode.Peek, m.ServerKey, m.ActiveId, ProcDefinition(), lines));
        var filled = Assert.IsType<PeekOverlay>(shown.Overlay);
        Assert.NotNull(filled.Definition);
        Assert.Equal(3, filled.Lines!.Count);
        Assert.Single(shown.Buffers);
    }

    [Fact]
    public void Esc_closes_the_peek_and_enter_opens_it_in_a_buffer()
    {
        var m = Send(Model("EXEC dbo.uspGet|BillOfMaterials"), AltKey(ConsoleKey.F12));
        var id = ((PeekOverlay)m.Overlay!).RequestId;
        m = Send(m, new DefinitionReadMsg(id, DefinitionMode.Peek, m.ServerKey, m.ActiveId, ProcDefinition(), ConsoleForge.Styling.StyledText.Lines("x", [])));

        // Enter before the text arrives does nothing; the arrow keys scroll without leaving.
        var scrolled = Send(m, Key(ConsoleKey.DownArrow));
        Assert.IsType<PeekOverlay>(scrolled.Overlay);

        Assert.Null(Send(m, Key(ConsoleKey.Escape)).Overlay);
        Assert.Single(Send(m, Key(ConsoleKey.Escape)).Buffers);

        var opened = Send(m, Key(ConsoleKey.Enter, '\r'));
        Assert.Null(opened.Overlay);
        Assert.Equal(2, opened.Buffers.Count);
        Assert.Equal("dbo.uspGetBillOfMaterials", opened.Editor.DisplayName);
    }

    [Fact]
    public void Enter_in_a_peek_that_has_no_text_yet_keeps_it_open_and_an_error_shows_in_it()
    {
        var m = Send(Model("EXEC dbo.uspGet|BillOfMaterials"), AltKey(ConsoleKey.F12));
        Assert.IsType<PeekOverlay>(Send(m, Key(ConsoleKey.Enter, '\r')).Overlay);

        var failed = Send(m, new DefinitionFailedMsg(m.AssistRequestId, DefinitionMode.Peek, "boom"));
        Assert.Equal("boom", ((PeekOverlay)failed.Overlay!).Error);
    }

    // ── Expanding * ──────────────────────────────────────────────────────────

    [Fact]
    public void Alt_x_replaces_the_star_with_the_columns_in_one_undo_step()
    {
        var m = Model("SELECT |* FROM Production.Product");
        var expanded = Send(m, AltKey(ConsoleKey.X));

        Assert.Equal("SELECT ProductID,\n       Name,\n       ListPrice,\n       order_id FROM Production.Product", expanded.Editor.FullText);
        Assert.True(expanded.Editor.IsDirty);
        Assert.StartsWith("Expanded to 4 columns", expanded.Notice);

        var undone = Send(expanded, new UndoMsg());
        Assert.Equal("SELECT * FROM Production.Product", undone.Editor.FullText);
    }

    [Fact]
    public void Alt_x_qualifies_with_the_aliases_when_there_are_several_sources()
    {
        var expanded = Send(Model("SELECT |* FROM Sales.Customer c JOIN Sales.SalesOrderHeader h ON h.CustomerID = c.CustomerID"), AltKey(ConsoleKey.X));
        Assert.StartsWith("SELECT c.CustomerID,", expanded.Editor.FullText);
        Assert.Contains("h.TotalDue", expanded.Editor.FullText);
        Assert.DoesNotContain("*", expanded.Editor.FullText);
    }

    [Fact]
    public void Alt_x_off_a_star_says_so_and_changes_nothing()
    {
        var m = Model("SELECT Na|me FROM Production.Product");
        var said = Send(m, AltKey(ConsoleKey.X));
        Assert.Equal(m.Editor.FullText, said.Editor.FullText);
        Assert.Equal(m.Editor.Version, said.Editor.Version);
        Assert.NotNull(said.Notice);
    }

    [Fact]
    public void The_columns_of_a_remote_table_are_asked_for_and_the_star_is_expanded_when_they_arrive()
    {
        var m = Model("SELECT |* FROM LS1.Alpha.dbo.RemoteOne");
        var (waiting, cmd) = Step(m, AltKey(ConsoleKey.X));

        Assert.Equal("Loading columns…", waiting.Notice);
        Assert.NotNull(waiting.AssistWaiting);
        Assert.Equal("SELECT * FROM LS1.Alpha.dbo.RemoteOne", waiting.Editor.FullText);
        Assert.NotNull(cmd);
        Assert.Contains(waiting.Remotes, e => e.Value.Loading);

        var key = new RemoteKey(RemoteKind.Columns, "LS1", "Alpha", "dbo", "RemoteOne");
        IReadOnlyList<SchemaColumn> columns = [new("Id", "int", false), new("Label", "nvarchar(20)", true)];
        var arrived = Send(waiting, new RemoteLoadedMsg(m.ServerKey!, key, columns, m.ActiveId));

        Assert.Equal("SELECT Id,\n       Label FROM LS1.Alpha.dbo.RemoteOne", arrived.Editor.FullText);
        Assert.Null(arrived.AssistWaiting);
    }

    [Fact]
    public void A_star_that_was_waiting_is_left_alone_when_the_text_changed_meanwhile()
    {
        var m = Model("SELECT |* FROM LS1.Alpha.dbo.RemoteOne");
        var waiting = Send(m, AltKey(ConsoleKey.X));
        var typed = Type(waiting, " ");

        var key = new RemoteKey(RemoteKind.Columns, "LS1", "Alpha", "dbo", "RemoteOne");
        IReadOnlyList<SchemaColumn> columns = [new("Id", "int", false)];
        var arrived = Send(typed, new RemoteLoadedMsg(m.ServerKey!, key, columns, m.ActiveId));
        Assert.Contains("*", arrived.Editor.FullText);
    }

    // ── Hover ────────────────────────────────────────────────────────────────

    [Fact]
    public void Alt_k_shows_the_hover_box_and_the_next_key_closes_it()
    {
        var m = Model("SELECT p.Na|me FROM Production.Product p");
        var hovered = Send(m, AltKey(ConsoleKey.K));

        Assert.NotNull(hovered.ActiveHover);
        var info = hovered.HoverText!;
        Assert.Equal("column", info.Kind);
        Assert.Contains(info.Lines, l => l.Contains("nvarchar(50)"));

        var typed = Send(hovered, Key(ConsoleKey.RightArrow));
        Assert.Null(typed.ActiveHover);
        Assert.Null(typed.Hover);
    }

    [Fact]
    public void Esc_only_closes_the_hover_and_does_not_cancel_a_running_query()
    {
        var hovered = Send(WithRun(Model("SELECT p.Na|me FROM Production.Product p")), AltKey(ConsoleKey.K));
        Assert.NotNull(hovered.ActiveHover);

        var (closed, cmd) = Step(hovered, Key(ConsoleKey.Escape));
        Assert.Null(closed.Hover);
        Assert.Null(cmd);
        Assert.NotNull(closed.Run);
    }

    [Fact]
    public void A_routine_hover_asks_for_the_defaults_once_and_shows_them_when_they_arrive()
    {
        var m = Model("EXEC dbo.uspGetBill|OfMaterials");
        var (hovered, cmd) = Step(m, AltKey(ConsoleKey.K));
        Assert.NotNull(cmd);
        Assert.Single(hovered.RoutineDefaults);

        // The same hover again does not read the text again.
        var again = Send(Send(hovered, Key(ConsoleKey.RightArrow)), AltKey(ConsoleKey.K));
        Assert.Single(again.RoutineDefaults);

        var read = Send(hovered, new DefaultsReadMsg(m.ServerKey!, "master", new RoutineRef(null, "dbo", "uspGetBillOfMaterials"),
            new Dictionary<string, string> { ["@CheckDate"] = "NULL" }, m.ActiveId));
        Assert.NotNull(read.ActiveHover);
        Assert.Contains(read.HoverText!.Lines, l => l.Contains("@CheckDate") && l.Contains("NULL"));
    }

    [Fact]
    public void The_hover_closes_when_the_text_changes_under_it()
    {
        var hovered = Send(Model("SELECT p.Na|me FROM Production.Product p"), AltKey(ConsoleKey.K));
        var edited = hovered with { Editor = hovered.Editor.Insert("x", out _) };
        Assert.Null(edited.ActiveHover);
    }

    // ── Signature help ───────────────────────────────────────────────────────

    private static KilnModel Typing(string text) => Type(Model("|"), text);

    [Fact]
    public void Typing_an_exec_shows_the_parameters_with_the_first_one_current()
    {
        var m = Typing("EXEC dbo.uspGetBillOfMaterials ");
        var sig = m.ActiveSignature;

        Assert.NotNull(sig);
        Assert.Equal(0, sig!.Help!.Active);
        Assert.Equal(["@StartProductID int", "@CheckDate datetime", "@Total int OUTPUT"], sig.Help.Parameters);
    }

    [Fact]
    public void A_comma_moves_the_current_parameter_on_and_a_call_in_parentheses_closes_with_the_paren()
    {
        var m = Typing("EXEC dbo.uspGetBillOfMaterials 1, ");
        Assert.Equal(1, m.ActiveSignature!.Help!.Active);

        var fn = Typing("SELECT dbo.ufnGetStock(");
        Assert.NotNull(fn.ActiveSignature);
        Assert.True(fn.ActiveSignature!.Help!.Parenthesized);
        Assert.Null(Type(fn, "1)").ActiveSignature);
    }

    [Fact]
    public void A_newline_ends_the_exec_call()
    {
        var m = Type(Typing("EXEC dbo.uspGetBillOfMaterials 1"), "\n");
        Assert.Null(m.ActiveSignature);
    }

    [Fact]
    public void Esc_closes_the_signature_help_for_this_call_but_the_next_call_gets_its_own()
    {
        var m = Typing("EXEC dbo.uspGetBillOfMaterials 1, ");
        var closed = Send(m, Key(ConsoleKey.Escape));
        Assert.Null(closed.ActiveSignature);

        // Typing on in the same call keeps it closed.
        Assert.Null(Type(closed, "2").ActiveSignature);

        var next = Type(Type(closed, "\n"), "SELECT dbo.ufnGetStock(");
        Assert.NotNull(next.ActiveSignature);
    }

    [Fact]
    public void The_completion_list_has_precedence_over_the_signature_help()
    {
        var m = Typing("EXEC dbo.uspGetBillOfMaterials ");
        Assert.NotNull(m.ActiveSignature);

        var listed = Send(m, Key(ConsoleKey.Spacebar, ' ', ctrl: true));
        Assert.NotNull(listed.ActiveCompletion);
        Assert.Null(listed.ActiveSignature);

        // Esc closes the list first; the help is back.
        var closed = Send(listed, Key(ConsoleKey.Escape));
        Assert.Null(closed.ActiveCompletion);
        Assert.NotNull(closed.ActiveSignature);
    }

    [Fact]
    public void Signature_help_follows_the_autocomplete_setting()
    {
        var m = Typing("EXEC dbo.uspGetBillOfMaterials ");
        var off = Send(m, new ToggleAutocompleteMsg());
        Assert.Null(off.ActiveSignature);
    }

    [Fact]
    public void An_unknown_routine_has_no_signature_help()
    {
        Assert.Null(Typing("EXEC dbo.nothingHere ").ActiveSignature);
    }

    // ── Vim ──────────────────────────────────────────────────────────────────

    private static KilnModel Keys(KilnModel m, string keys) =>
        keys.Aggregate(m, (acc, ch) => Send(acc, ch == '\n' ? Key(ConsoleKey.Enter, '\r') : Key(ConsoleKey.A, ch)));

    [Fact]
    public void Vim_gd_goes_to_the_definition_and_leaves_no_pending_g()
    {
        var m = Model("EXEC dbo.uspGet|BillOfMaterials", vim: true);
        var defined = Keys(m, "gd");

        Assert.Equal(1, defined.AssistRequestId);
        Assert.Equal("", defined.Editor.Vim!.PendingKeys);
        Assert.Equal(m.Editor.FullText, defined.Editor.FullText);
    }

    [Fact]
    public void Vim_K_shows_the_hover_in_Normal_mode_only()
    {
        var m = Model("SELECT p.Na|me FROM Production.Product p", vim: true);
        Assert.NotNull(Keys(m, "K").ActiveHover);

        // In Insert mode a capital K is a letter.
        var typed = Keys(Keys(m, "i"), "K");
        Assert.Null(typed.ActiveHover);
        Assert.Contains("K", typed.Editor.FullText);
    }

    [Fact]
    public void Vim_def_and_peek_take_a_name_or_use_the_cursor()
    {
        var m = Model("|SELECT 1", vim: true);
        var named = Keys(m, ":def dbo.uspGetBillOfMaterials\n");
        Assert.Equal(1, named.AssistRequestId);
        Assert.Equal("Reading dbo.uspGetBillOfMaterials…", named.Notice);

        var peeked = Keys(m, ":peek dbo.uspGetBillOfMaterials\n");
        Assert.IsType<PeekOverlay>(peeked.Overlay);

        // A name the schema does not know is the server's to say (a trigger, a synonym, something created since).
        var unknown = Keys(m, ":def NoSuchThing\n");
        Assert.Equal(1, unknown.AssistRequestId);
    }

    // ── Keys and the palette ─────────────────────────────────────────────────

    [Fact]
    public void The_assists_are_in_the_palette_in_the_editor_and_not_while_the_find_bar_has_the_keys()
    {
        var m = Model("SELECT 1|");
        var entries = CommandPaletteState.From(KilnKeys.For(m.KeyContext)).Entries;
        foreach (var name in new[] { "go to definition", "peek definition", "expand * to columns", "hover info" })
            Assert.Contains(entries, e => e.Description == name);

        var finding = Send(m, new FindMsg());
        Assert.DoesNotContain(CommandPaletteState.From(KilnKeys.For(finding.KeyContext)).Entries, e => e.Description == "go to definition");
    }

    [Fact]
    public void No_assist_key_is_also_another_commands_key()
    {
        var all = new[] { KilnKeys.GoToDefinition, KilnKeys.PeekDefinition, KilnKeys.ExpandStar, KilnKeys.Hover }.SelectMany(b => b.Patterns).ToList();
        // Alt+1..9 switch buffers: none of the assists takes a digit.
        Assert.DoesNotContain(all, p => p.Key is >= ConsoleKey.D1 and <= ConsoleKey.D9);
        Assert.Equal(all.Count, all.Distinct().Count());
    }

    [Fact]
    public void The_explorers_m_is_modify_for_procedures_functions_and_views_only()
    {
        KeyContext Context(Kiln.Explorer.ExplorerKind node) => new(Pane.Explorer, false, false, false, ExplorerShown: true, Node: node);

        foreach (var kind in new[] { Kiln.Explorer.ExplorerKind.Procedure, Kiln.Explorer.ExplorerKind.Function, Kiln.Explorer.ExplorerKind.View })
            Assert.IsType<ExplorerModifyMsg>(KilnKeys.For(Context(kind)).Handle(Key(ConsoleKey.M, 'm')));
        Assert.Null(KilnKeys.For(Context(Kiln.Explorer.ExplorerKind.Column)).Handle(Key(ConsoleKey.M, 'm')));
    }
}
