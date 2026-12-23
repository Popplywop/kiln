using ConsoleForge.Core;

using Kiln.Completion;
using Kiln.Connection;
using Kiln.Data.Catalog;
using Kiln.Data.Completion;
using Kiln.Data.Scripting;
using Kiln.Editor;
using Kiln.Keys;
using Kiln.Settings;

using static Kiln.Tests.Buffers.BufferTests;

namespace Kiln.Tests.Completion;

/// <summary>The completion list in the model: when it opens, how it follows the typing, how it is picked and closed.</summary>
public class KilnModelCompletionTests
{
    private static readonly string Key0 = KilnModel.SchemaKey("srv", "master");

    // A main screen whose database has been read, so completions have a schema.
    private static KilnModel Model(string text = "", bool vim = false, bool autocomplete = true)
    {
        var m = InMain(text);
        m = m with
        {
            Schemas = m.Schemas.SetItem(Key0, new SchemaEntry(TestSchema.Snapshot)),
            StoredSettings = new KilnSettings { Autocomplete = autocomplete },
            SettingsPath = Path.Combine(Path.GetTempPath(), "kiln-completion-tests-" + Guid.NewGuid().ToString("N") + ".json"),
        };
        // The cursor goes to the end, as typing would leave it.
        m = m with { Editor = m.Editor.WithCursorAt(text.Length) };
        // `A`: append at the end of the line, in Insert mode.
        return vim ? Send(m with { Editor = m.Editor.WithVim(true) }, Key(ConsoleKey.A, 'A', shift: true)) : m;
    }

    private static KeyMsg Esc => Key(ConsoleKey.Escape);
    private static KeyMsg Enter => Key(ConsoleKey.Enter, '\r');
    private static KeyMsg Tab => Key(ConsoleKey.Tab, '\t');
    private static KeyMsg Down => Key(ConsoleKey.DownArrow);
    private static KeyMsg Up => Key(ConsoleKey.UpArrow);
    private static KeyMsg CtrlSpace => Key(ConsoleKey.Spacebar, ' ', ctrl: true);

    private static string[] Labels(KilnModel m) => [.. m.ActiveCompletion!.Items.Select(i => i.Label)];

    // ── Opening ──────────────────────────────────────────────────────────────

    [Fact]
    public void Two_letters_open_the_list_and_one_does_not()
    {
        var m = Type(Model("SELECT * FROM "), "C");
        Assert.Null(m.ActiveCompletion);

        m = Type(m, "u");
        Assert.NotNull(m.ActiveCompletion);
        Assert.Contains("Customer", Labels(m));
        Assert.Equal("Cu", m.ActiveCompletion!.Prefix);
    }

    [Fact]
    public void A_dot_opens_it_with_the_columns_of_what_is_before_it()
    {
        var m = Type(Model("SELECT  FROM Sales.SalesOrderHeader soh").WithCursorAfter("SELECT "), "soh.");
        Assert.Contains("OrderDate", Labels(m));
        Assert.Equal("", m.ActiveCompletion!.Prefix);
    }

    [Fact]
    public void The_list_follows_each_letter_and_closes_when_nothing_matches_or_the_word_ends()
    {
        var m = Type(Model("SELECT * FROM Sales."), "Sa");
        var all = Labels(m);
        m = Type(m, "lesO");
        Assert.True(Labels(m).Length < all.Length);
        Assert.Equal("SalesOrderDetail", Labels(m)[0]);

        Assert.Null(Type(m, "zzz").ActiveCompletion);
        Assert.Null(Type(m, " ").ActiveCompletion);
        Assert.Null(Type(Type(m, "ail"), ",").ActiveCompletion);
    }

    [Fact]
    public void Backspace_widens_the_list_again_and_closes_it_at_the_start_of_the_word()
    {
        var m = Type(Model("SELECT * FROM Sales."), "SalesOr");
        var narrow = Labels(m).Length;
        m = Send(m, Key(ConsoleKey.Backspace, '\b'));
        Assert.True(Labels(m).Length >= narrow);
        Assert.Equal("SalesO", m.ActiveCompletion!.Prefix);

        // Back at the dot it is still a list of what the schema holds; one more and it is a different word.
        m = Type(Model("SELECT * FROM Sales."), "Sa");
        m = Send(Send(m, Key(ConsoleKey.Backspace, '\b')), Key(ConsoleKey.Backspace, '\b'));
        Assert.Equal("", m.ActiveCompletion!.Prefix);
        Assert.Null(Send(m, Key(ConsoleKey.Backspace, '\b')).ActiveCompletion);
    }

    [Fact]
    public void With_autocomplete_off_nothing_opens_by_itself_but_Ctrl_Space_does()
    {
        var m = Type(Model("SELECT * FROM ", autocomplete: false), "Cust");
        Assert.Null(m.ActiveCompletion);

        m = Send(m, CtrlSpace);
        Assert.Contains("Customer", Labels(m));

        // Once open it follows the typing, whatever opened it.
        Assert.Equal("Custo", Type(m, "o").ActiveCompletion!.Prefix);
    }

    [Fact]
    public void Ctrl_Space_on_nothing_says_so()
    {
        var m = Send(Model("SELECT 'abc"), CtrlSpace);
        Assert.Null(m.ActiveCompletion);
        Assert.Equal("No completions here.", m.Notice);
    }

    [Fact]
    public void Ctrl_Space_with_no_text_offers_the_statement_starters()
    {
        var m = Send(Model(""), CtrlSpace);
        Assert.Equal("SELECT", Labels(m)[0]);
    }

    [Fact]
    public void Keyword_case_comes_from_the_format_setting()
    {
        var m = Model("") with { StoredSettings = new KilnSettings { Format = new FormatSettings { KeywordCase = KeywordCase.Lower } } };
        m = Type(m, "sel");
        Assert.Equal("select", m.ActiveCompletion!.Items[0].InsertText);
    }

    [Theory]
    [MemberData(nameof(CompleteKeys))]
    public void Ctrl_Space_is_bound_however_a_terminal_sends_it(KeyMsg key)
    {
        // NUL arrives as Ctrl+2 from the decoder; the Kitty protocol sends Ctrl+Space as it is; Alt+/ is the fallback.
        var map = KilnKeys.For(Model("").KeyContext);
        Assert.IsType<CompleteMsg>(map.Handle(key));
    }

    public static TheoryData<KeyMsg> CompleteKeys => new()
    {
        new KeyMsg(ConsoleKey.D2, null, Ctrl: true),
        new KeyMsg(ConsoleKey.Spacebar, ' ', Ctrl: true),
        new KeyMsg(ConsoleKey.Divide, '/', Alt: true),
    };

    // ── Taking and closing ───────────────────────────────────────────────────

    [Fact]
    public void Enter_replaces_the_word_with_the_pick_and_does_not_type_a_newline()
    {
        var m = Type(Model("SELECT * FROM "), "Cust");
        m = Send(m, Enter);

        Assert.Equal("SELECT * FROM Sales.Customer", m.Editor.FullText);
        Assert.Null(m.ActiveCompletion);
        Assert.Equal(m.Editor.FullText.Length, m.Editor.CursorOffset);
        Assert.Single(m.Editor.Text.Lines);
    }

    [Fact]
    public void Tab_takes_the_pick_too()
    {
        var m = Send(Type(Model("SELECT * FROM "), "Cust"), Tab);
        Assert.Equal("SELECT * FROM Sales.Customer", m.Editor.FullText);
    }

    [Fact]
    public void Up_and_Down_move_the_pick_and_wrap()
    {
        var m = Type(Model("SELECT * FROM Sales."), "Sa");
        var count = Labels(m).Length;
        Assert.Equal(0, m.ActiveCompletion!.Pick.SelectedIndex);

        Assert.Equal(1, Send(m, Down).ActiveCompletion!.Pick.SelectedIndex);
        Assert.Equal(count - 1, Send(m, Up).ActiveCompletion!.Pick.SelectedIndex);
        var last = Enumerable.Range(0, count - 1).Aggregate(m, (acc, _) => Send(acc, Down));
        Assert.Equal(count - 1, last.ActiveCompletion!.Pick.SelectedIndex);
        Assert.Equal(0, Send(last, Down).ActiveCompletion!.Pick.SelectedIndex);

        // The pick is what Enter takes.
        var second = Send(Send(m, Down), Enter);
        Assert.Equal("SELECT * FROM Sales." + m.ActiveCompletion.Items[1].InsertText, second.Editor.FullText);
    }

    [Fact]
    public void Page_keys_move_by_the_rows_shown()
    {
        var m = Send(Model("SELECT "), CtrlSpace);
        Assert.True(m.ActiveCompletion!.Items.Count > CompletionState.Rows);
        Assert.Equal(CompletionState.Rows, Send(m, Key(ConsoleKey.PageDown)).ActiveCompletion!.Pick.SelectedIndex);
    }

    [Fact]
    public void Accepting_is_one_undo_step_that_gives_back_the_word_as_typed()
    {
        var m = Send(Type(Model("SELECT * FROM "), "Cust"), Enter);
        m = Send(m, new UndoMsg());
        Assert.Equal("SELECT * FROM Cust", m.Editor.FullText);
    }

    [Fact]
    public void Accepting_a_schema_leaves_the_dot_and_offers_what_is_in_it()
    {
        var m = Type(Model("SELECT * FROM "), "Sal");
        Assert.Equal("Sales", m.ActiveCompletion!.Picked.Label);

        m = Send(m, Enter);
        Assert.Equal("SELECT * FROM Sales.", m.Editor.FullText);
        Assert.Contains("SalesOrderHeader", Labels(m));
    }

    [Fact]
    public void Accepting_a_bracketed_name_takes_the_closing_bracket_too()
    {
        var m = Model("SELECT * FROM dbo.[Ord]") with { };
        m = m with { Editor = m.Editor.WithCursorAt("SELECT * FROM dbo.[Ord".Length) };
        m = Send(m, CtrlSpace);
        m = Send(m, Down);
        var picked = m.ActiveCompletion!.Picked.Label;
        m = Send(m, Enter);
        Assert.Equal("SELECT * FROM dbo.[" + picked + "]", m.Editor.FullText);
    }

    [Fact]
    public void Esc_closes_the_list_only_and_does_not_cancel_a_query()
    {
        var m = WithRun(Type(Model("SELECT * FROM "), "Cust"));
        var after = Send(m, Esc);

        Assert.Null(after.ActiveCompletion);
        Assert.NotNull(after.Run);
        Assert.False(after.Run!.Cancelling);
        Assert.Equal("SELECT * FROM Cust", after.Editor.FullText);

        // With the list gone, Esc is the query's again.
        Assert.True(Send(after, Esc).Run!.Cancelling);
    }

    [Fact]
    public void A_key_that_moves_the_cursor_closes_the_list()
    {
        var m = Type(Model("SELECT * FROM "), "Cust");
        Assert.Null(Send(m, Key(ConsoleKey.LeftArrow)).ActiveCompletion);
        Assert.Null(Send(m, Key(ConsoleKey.Home)).ActiveCompletion);
        Assert.Null(Send(m, new UndoMsg()).ActiveCompletion);
    }

    [Fact]
    public void Keys_the_list_does_not_own_are_typed_as_usual()
    {
        var m = Type(Model("SELECT * FROM "), "Cust");
        // Ctrl+Enter is "run statement", not an accept.
        var run = Send(m, Key(ConsoleKey.Enter, '\r', ctrl: true));
        Assert.Equal("SELECT * FROM Cust", run.Editor.FullText);
    }

    [Fact]
    public void The_help_bar_lists_the_list_keys_while_it_is_open()
    {
        var m = Type(Model("SELECT * FROM "), "Cust");
        Assert.True(m.KeyContext.Completing);
        Assert.Contains(KilnKeys.Help(m.KeyContext), b => b.HelpDescription == "accept");
        Assert.DoesNotContain(KilnKeys.Help(Send(m, Esc).KeyContext), b => b.HelpDescription == "accept");
    }

    // ── Other parts of the screen ────────────────────────────────────────────

    [Fact]
    public void The_list_does_not_open_over_the_find_bar_or_the_palette()
    {
        var m = Send(Model("SELECT * FROM Cust"), new FindMsg());
        m = Type(m, "Cu");
        Assert.Null(m.ActiveCompletion);

        var palette = Send(Type(Model("SELECT * FROM "), "Cust"), new OpenPaletteMsg());
        Assert.Null(palette.ActiveCompletion);
        Assert.Null(Send(palette, Esc).ActiveCompletion);
    }

    [Fact]
    public void The_list_belongs_to_its_buffer()
    {
        var m = Type(Model("SELECT * FROM "), "Cust");
        var other = Send(m, new NewBufferMsg());
        Assert.Null(other.ActiveCompletion);
        var back = Send(other, new SwitchBufferMsg(0));
        Assert.Null(back.ActiveCompletion);
    }

    [Fact]
    public void Focus_in_the_results_hides_the_list()
    {
        var m = Type(Model("SELECT * FROM "), "Cust");
        Assert.Null((m with { Focus = Pane.Results }).ActiveCompletion);
    }

    [Fact]
    public void A_paste_closes_the_list()
    {
        var m = Type(Model("SELECT * FROM "), "Cust");
        Assert.Null(Send(m, new PasteMsg("omer")).ActiveCompletion);
    }

    // ── Vim ──────────────────────────────────────────────────────────────────

    [Fact]
    public void With_Vim_the_list_opens_in_Insert_mode_only()
    {
        var insert = Type(Model("SELECT * FROM ", vim: true), "Cust");
        Assert.NotNull(insert.ActiveCompletion);

        // Normal mode: Ctrl+Space is not bound, and typing is commands.
        var normal = Send(Model("SELECT * FROM Cust", vim: true), Esc);
        Assert.Equal(VimMode.Normal, normal.Editor.Vim!.Mode);
        Assert.IsNotType<CompleteMsg>(KilnKeys.For(normal.KeyContext).Handle(CtrlSpace));
        Assert.Null(normal.ActiveCompletion);
    }

    [Fact]
    public void With_Vim_the_first_Esc_closes_the_list_and_the_second_leaves_Insert_mode()
    {
        var m = Type(Model("SELECT * FROM ", vim: true), "Cust");
        var first = Send(m, Esc);
        Assert.Null(first.ActiveCompletion);
        Assert.Equal(VimMode.Insert, first.Editor.Vim!.Mode);

        var second = Send(first, Esc);
        Assert.Equal(VimMode.Normal, second.Editor.Vim!.Mode);
    }

    [Fact]
    public void With_Vim_Enter_takes_the_pick_instead_of_breaking_the_line()
    {
        var m = Send(Type(Model("SELECT * FROM ", vim: true), "Cust"), Enter);
        Assert.Equal("SELECT * FROM Sales.Customer", m.Editor.FullText);
        Assert.Equal(VimMode.Insert, m.Editor.Vim!.Mode);
    }

    [Fact]
    public void With_Vim_a_command_in_Normal_mode_never_opens_a_list()
    {
        var m = Send(Send(Model("SELECT * FROM Cust", vim: true), Esc), Key(ConsoleKey.X, 'x'));
        Assert.Null(m.ActiveCompletion);
    }

    // ── The schema cache ─────────────────────────────────────────────────────

    private static KilnModel Connected(string text = "") =>
        InMain(text) with { Catalog = new CatalogClient("Server=nowhere;User Id=u;Password=p;TrustServerCertificate=true") };

    [Fact]
    public void The_schema_is_asked_for_once_and_then_kept()
    {
        var (m, cmd) = Step(Connected(), new WindowResizeMsg(80, 24));
        Assert.NotNull(cmd);
        Assert.True(m.Schemas[Key0].Loading);

        // While it is on its way, nobody asks again.
        var (again, second) = Step(m, new ClockMsg(DateTimeOffset.UnixEpoch));
        Assert.Null(second);

        var loaded = Send(again, new SchemaLoadedMsg("srv", "master", TestSchema.Snapshot, again.ActiveId));
        Assert.False(loaded.Schemas[Key0].Loading);
        Assert.Same(TestSchema.Snapshot, loaded.CurrentSchema);
        Assert.Null(Step(loaded, new ClockMsg(DateTimeOffset.UnixEpoch)).Cmd);
    }

    [Fact]
    public void Another_database_has_its_own_schema_read_when_the_buffer_gets_there()
    {
        var m = Send(Send(Connected(), new WindowResizeMsg(80, 24)), new SchemaLoadedMsg("srv", "master", TestSchema.Snapshot, 1));
        var (moved, cmd) = Step(m, new DatabaseChangedMsg("AdventureWorks2022", m.ActiveId));

        Assert.NotNull(cmd);
        Assert.True(moved.Schemas[KilnModel.SchemaKey("srv", "AdventureWorks2022")].Loading);
        // Back in master the first reading is still there.
        Assert.NotNull(moved.Schemas[Key0].Snapshot);
        Assert.Null(moved.CurrentSchema);
    }

    [Fact]
    public void Refresh_reads_it_again_keeping_the_old_one_until_the_new_arrives()
    {
        var m = Send(Send(Connected(), new WindowResizeMsg(80, 24)), new SchemaLoadedMsg("srv", "master", TestSchema.Snapshot, 1));
        var (refreshing, cmd) = Step(m, new RefreshSchemaMsg());

        Assert.NotNull(cmd);
        Assert.True(refreshing.Schemas[Key0].Loading);
        Assert.Same(TestSchema.Snapshot, refreshing.CurrentSchema);

        var done = Send(refreshing, new SchemaLoadedMsg("srv", "master", SchemaSnapshot.Empty, 1));
        Assert.Equal("IntelliSense cache refreshed", done.Notice);
        Assert.Same(SchemaSnapshot.Empty, done.CurrentSchema);
    }

    [Fact]
    public void The_palette_has_the_refresh_command()
    {
        var map = KilnKeys.For(Model("").KeyContext);
        Assert.Contains(map.Bindings, b => b.HelpDescription == "Refresh IntelliSense cache");
        Assert.Contains(map.Bindings, b => b.HelpDescription == "toggle autocomplete");
    }

    [Fact]
    public void A_failed_read_is_said_once_and_not_retried_until_refreshed()
    {
        var m = Send(Connected(), new WindowResizeMsg(80, 24));
        var failed = Send(m, new SchemaLoadFailedMsg("srv", "master", "login failed", m.ActiveId));

        Assert.True(failed.NoticeIsError);
        Assert.Contains("login failed", failed.Notice);
        Assert.Null(Step(failed, new ClockMsg(DateTimeOffset.UnixEpoch)).Cmd);
        Assert.NotNull(Step(failed, new RefreshSchemaMsg()).Cmd);
    }

    [Fact]
    public void A_script_that_changes_the_catalog_has_its_schema_read_again_once_it_has_run()
    {
        var m = Send(Send(Connected(), new WindowResizeMsg(80, 24)), new SchemaLoadedMsg("srv", "master", TestSchema.Snapshot, 1));
        m = WithRun(m, 7) with { Run = WithRun(m, 7).Run! with { Script = "CREATE TABLE dbo.t (a int)" } };
        var (done, cmd) = Step(m, new RunFinishedMsg(7, "master"));

        Assert.NotNull(cmd);
        Assert.True(done.Schemas[Key0].Loading);
        Assert.Same(TestSchema.Snapshot, done.CurrentSchema);

        // A plain query does not.
        // History off: its write is a command of its own, and this is about the schema read.
        var noHistory = Connected() with { StoredSettings = Connected().StoredSettings with { History = false } };
        var plain = WithRun(Send(Send(noHistory, new WindowResizeMsg(80, 24)), new SchemaLoadedMsg("srv", "master", TestSchema.Snapshot, 1)), 8);
        Assert.Null(Step(plain, new RunFinishedMsg(8, "master")).Cmd);
    }

    [Fact]
    public void A_reply_for_another_buffer_fills_the_cache_without_touching_the_one_in_front()
    {
        var m = Type(Connected("SELECT * FROM "), "Cust") with { };
        var first = m.ActiveId;
        var two = Send(m, new NewBufferMsg());
        Assert.NotEqual(first, two.ActiveId);

        var failed = Send(two, new SchemaLoadFailedMsg("srv", "master", "boom", first));
        Assert.Equal(two.Notice, failed.Notice);
        Assert.Equal("boom", failed.Schemas[Key0].Error);

        var loaded = Send(two, new SchemaLoadedMsg("srv", "master", TestSchema.Snapshot, first));
        Assert.Same(TestSchema.Snapshot, loaded.CurrentSchema);
        Assert.Equal(two.ActiveId, loaded.ActiveId);
        Assert.Null(loaded.ActiveCompletion);
    }

    [Fact]
    public void A_reply_for_a_buffer_that_is_gone_is_still_kept()
    {
        var m = Connected();
        var loaded = Send(m, new SchemaLoadedMsg("srv", "master", TestSchema.Snapshot, 999));
        Assert.Same(TestSchema.Snapshot, loaded.CurrentSchema);
    }

    [Fact]
    public void Keywords_are_offered_until_the_schema_arrives_and_the_open_list_then_gains_its_tables()
    {
        var m = Connected("SELECT * FROM ");
        m = m with { Editor = m.Editor.WithCursorAt(m.Editor.FullText.Length) };
        m = Type(Send(m, new WindowResizeMsg(80, 24)), "Cu");
        Assert.Null(m.ActiveCompletion);

        m = Send(m, new SchemaLoadedMsg("srv", "master", TestSchema.Snapshot, m.ActiveId));
        m = Send(m, CtrlSpace);
        Assert.Contains("Customer", Labels(m));
    }

    [Fact]
    public void Toggling_autocomplete_is_remembered_and_closes_the_list_when_turned_off()
    {
        var m = Type(Model("SELECT * FROM "), "Cust");
        var (off, cmd) = Step(m, new ToggleAutocompleteMsg());

        Assert.False(off.StoredSettings.Autocomplete);
        Assert.Null(off.ActiveCompletion);
        Assert.NotNull(cmd);
        Assert.Equal("Autocomplete off", off.Notice);
        Assert.True(Send(off, new ToggleAutocompleteMsg()).StoredSettings.Autocomplete);
    }

    // ── Variables ────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void An_at_sign_opens_the_list_of_variables_and_tab_takes_one(bool vim)
    {
        var m = Type(Model("DECLARE @total int, @from date; SELECT ", vim), "@");
        Assert.Equal(["@total", "@from"], Labels(m));
        m = Send(Type(m, "f"), Tab);
        Assert.EndsWith("SELECT @from", m.Editor.FullText);
        Assert.Null(m.ActiveCompletion);
    }

    [Fact]
    public void Naming_a_variable_opens_nothing_so_enter_and_tab_stay_the_editors()
    {
        var m = Type(Model("DECLARE @total int, "), "@to");
        Assert.Null(m.ActiveCompletion);
        Assert.EndsWith("@to\n", Send(m, Enter).Editor.FullText);
    }

    [Fact]
    public void Enter_after_a_whole_name_is_a_new_line_and_not_a_longer_name()
    {
        var m = Type(Model("DECLARE @i int, @id int; SELECT "), "@i");
        Assert.Equal(["@i", "@id"], Labels(m));
        Assert.EndsWith("SELECT @i\n", Send(m, Enter).Editor.FullText);
        // Unless the longer one was chosen.
        Assert.EndsWith("SELECT @id", Send(Send(m, Down), Enter).Editor.FullText);
    }

    [Fact]
    public void Enter_after_a_whole_column_name_is_a_new_line_too()
    {
        var m = Type(Model("SELECT * FROM Sales.SalesOrderHeader soh WHERE soh."), "OrderDate");
        Assert.Equal("OrderDate", Labels(m)[0]);
        Assert.EndsWith("soh.OrderDate\n", Send(m, Enter).Editor.FullText);
    }
}

internal static class ModelCompletionExtensions
{
    // The cursor moved to just after `text`, which must be at the start of the script.
    public static KilnModel WithCursorAfter(this KilnModel m, string text) =>
        m with { Editor = m.Editor.WithCursorAt(text.Length) };
}
