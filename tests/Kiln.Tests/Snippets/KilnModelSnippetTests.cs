using ConsoleForge.Core;

using Kiln.Data.Scripting;
using Kiln.Settings;

using static Kiln.Tests.Buffers.BufferTests;

namespace Kiln.Tests.Snippets;

/// <summary>Snippets in the model: Tab on a name, filling in the stops, mirrors, the list, undo, Vim.</summary>
public class KilnModelSnippetTests
{
    // Autocomplete is off unless asked for, so Tab is only ever a snippet's or the editor's and not the list's.
    private static KilnModel Model(string text = "", bool vim = false, KilnSettings? settings = null)
    {
        var m = InMain(text);
        m = m with
        {
            StoredSettings = settings ?? new KilnSettings { Autocomplete = false },
            SettingsPath = Path.Combine(Path.GetTempPath(), "kiln-snippet-tests-" + Guid.NewGuid().ToString("N") + ".json"),
        };
        m = m with { Editor = m.Editor.WithCursorAt(text.Length) };
        // `A` appends at the end of the line, in Insert mode.
        return vim ? Send(m with { Editor = m.Editor.WithVim(true) }, Key(ConsoleKey.A, 'A', shift: true)) : m;
    }

    private static KeyMsg Tab => Key(ConsoleKey.Tab, '\t');
    private static KeyMsg ShiftTab => Key(ConsoleKey.Tab, null, shift: true);
    private static KeyMsg Enter => Key(ConsoleKey.Enter, '\r');
    private static KeyMsg Esc => Key(ConsoleKey.Escape);

    private static string Text(KilnModel m) => m.Editor.FullText;
    private static string Selected(KilnModel m) => m.Editor.Text.HasSelection ? m.Editor.Text.SelectedText : "";

    private static KilnSettings WithSnippets(params (string Name, string Body)[] snippets) => new()
    {
        Snippets = snippets.ToDictionary(s => s.Name, s => (SnippetSetting?)new SnippetSetting { Body = s.Body }),
    };

    // ── Expanding a name ─────────────────────────────────────────────────────

    [Fact]
    public void Tab_on_a_name_typed_in_full_expands_it_and_selects_the_first_placeholder()
    {
        var m = Send(Type(Model(), "sel"), Tab);
        Assert.Equal("SELECT TOP (100) * FROM table", Text(m));
        Assert.Equal("table", Selected(m));
        Assert.NotNull(m.Editor.Snippet);
    }

    [Fact]
    public void The_name_is_matched_without_regard_to_case_and_replaces_only_the_word()
    {
        var m = Send(Type(Model("SELECT 1;\n"), "SEL"), Tab);
        Assert.Equal("SELECT 1;\nSELECT TOP (100) * FROM table", Text(m));
    }

    [Fact]
    public void Typing_replaces_the_placeholder()
    {
        var m = Type(Send(Type(Model(), "sel"), Tab), "Orders");
        Assert.Equal("SELECT TOP (100) * FROM Orders", Text(m));
        Assert.Equal("", Selected(m));
    }

    [Fact]
    public void Tab_goes_to_the_next_stop_then_to_the_end_and_the_session_is_over()
    {
        var m = Send(Type(Model(), "ins"), Tab);
        Assert.Equal("INSERT INTO table (columns)\nVALUES (values);", Text(m));
        Assert.Equal("table", Selected(m));

        m = Type(m, "dbo.T");
        m = Send(m, Tab);
        Assert.Equal("columns", Selected(m));
        m = Type(m, "a, b");
        m = Send(m, Tab);
        Assert.Equal("values", Selected(m));
        m = Send(Type(m, "1, 2"), Tab);

        Assert.Equal("INSERT INTO dbo.T (a, b)\nVALUES (1, 2);", Text(m));
        Assert.Equal((1, 14), (m.Editor.Text.CursorRow, m.Editor.Text.CursorCol));
        Assert.False(m.Editor.Text.HasSelection);
        Assert.Null(m.Editor.Snippet);
    }

    [Fact]
    public void Tab_at_the_last_stop_goes_to_dollar_zero()
    {
        var m = Send(Type(Model(), "ift"), Tab);
        m = Send(Send(m, Tab), Tab);
        Assert.Equal("IF EXISTS (SELECT 1 FROM table WHERE condition)\nBEGIN\n    \nEND", Text(m));
        Assert.Equal((2, 4), (m.Editor.Text.CursorRow, m.Editor.Text.CursorCol));
        Assert.Null(m.Editor.Snippet);
    }

    [Fact]
    public void Shift_Tab_goes_back_a_stop()
    {
        var m = Send(Type(Model(), "upd"), Tab);
        m = Send(Send(m, Tab), Tab);
        Assert.Equal("value", Selected(m));
        m = Send(m, ShiftTab);
        Assert.Equal("column", Selected(m));
        m = Send(Send(m, ShiftTab), ShiftTab);
        Assert.Equal("table", Selected(m));
    }

    [Fact]
    public void Editing_a_stop_does_not_lose_the_ones_after_it()
    {
        var m = Send(Type(Model(), "upd"), Tab);
        m = Type(m, "dbo.Customers");          // longer than "table"
        m = Send(m, Key(ConsoleKey.Backspace, '\b'));   // and shorter again
        m = Send(m, Tab);
        Assert.Equal("column", Selected(m));
        m = Send(Type(m, "Name"), Tab);
        Assert.Equal("value", Selected(m));
        Assert.Equal("UPDATE dbo.Customer\nSET Name = value\nWHERE condition;", Text(m));
    }

    [Fact]
    public void Later_lines_are_indented_like_the_line_the_snippet_starts_on()
    {
        var m = Model("BEGIN\n    ");
        m = Send(Type(m, "ift"), Tab);
        Assert.Equal("BEGIN\n    IF EXISTS (SELECT 1 FROM table WHERE condition)\n    BEGIN\n        \n    END", Text(m));
        m = Send(Send(m, Tab), Tab);
        Assert.Equal((3, 8), (m.Editor.Text.CursorRow, m.Editor.Text.CursorCol));
    }

    [Fact]
    public void The_indent_setting_is_one_level()
    {
        var m = Model("", settings: new KilnSettings { Format = new FormatSettings { Indent = 2 } });
        m = Send(Type(m, "tc"), Tab);
        Assert.Equal("BEGIN TRY\n  \nEND TRY\nBEGIN CATCH\n  THROW;\nEND CATCH", Text(m));
    }

    [Theory]
    [InlineData(KeywordCase.Lower, "select top (100) * from table")]
    [InlineData(KeywordCase.Pascal, "Select Top (100) * From table")]
    [InlineData(KeywordCase.Upper, "SELECT TOP (100) * FROM table")]
    public void Built_in_snippets_are_written_in_the_keyword_case(KeywordCase c, string expected)
    {
        var m = Model("", settings: new KilnSettings { Format = new FormatSettings { KeywordCase = c } });
        Assert.Equal(expected, Text(Send(Type(m, "sel"), Tab)));
    }

    [Fact]
    public void A_users_own_snippet_is_written_as_they_wrote_it()
    {
        var m = Model("", settings: new KilnSettings
        {
            Format = new FormatSettings { KeywordCase = KeywordCase.Lower },
            Snippets = new Dictionary<string, SnippetSetting?> { ["inv"] = new SnippetSetting { Body = "SELECT * FROM ${1:t} WHERE Id = $2" } },
        });
        Assert.Equal("SELECT * FROM t WHERE Id = ", Text(Send(Type(m, "inv"), Tab)));
    }

    [Fact]
    public void A_snippet_with_nothing_to_fill_in_leaves_the_cursor_where_dollar_zero_was()
    {
        var m = Send(Type(Model(), "tc"), Tab);
        Assert.Equal("BEGIN TRY\n    \nEND TRY\nBEGIN CATCH\n    THROW;\nEND CATCH", Text(m));
        Assert.Equal((1, 4), (m.Editor.Text.CursorRow, m.Editor.Text.CursorCol));
        Assert.Null(m.Editor.Snippet);
    }

    [Fact]
    public void An_expansion_is_one_undo_step_that_gives_back_the_name()
    {
        var m = Type(Model("SELECT 1;\n"), "sel");
        m = Send(m, Tab);
        m = Send(m, new UndoMsg());
        Assert.Equal("SELECT 1;\nsel", Text(m));
        Assert.Null(m.Editor.Snippet);
    }

    // ── Where Tab is not a snippet's ─────────────────────────────────────────

    [Fact]
    public void A_name_that_is_not_where_a_statement_starts_is_just_text()
    {
        var m = Send(Type(Model(), "SELECT del"), Tab);
        Assert.Equal("SELECT del  ", Text(m));
        Assert.Null(m.Editor.Snippet);
    }

    [Theory]
    [InlineData("SELECT t.sel")]
    [InlineData("SELECT @sel")]
    [InlineData("SELECT #sel")]
    [InlineData("SELECT [sel")]
    public void A_name_after_a_dot_or_a_sigil_is_not_a_snippet(string typed)
    {
        var m = Send(Type(Model(), typed), Tab);
        Assert.Equal(typed.PadRight((typed.Length / 4 + 1) * 4), Text(m));
    }

    [Fact]
    public void A_name_in_the_middle_of_a_word_or_with_more_letters_is_not_one()
    {
        Assert.Equal("selx    ", Text(Send(Type(Model(), "selx"), Tab)));
        var m = Model("sel");
        m = m with { Editor = m.Editor.WithCursorAt(2) };
        Assert.Equal("se  l", Text(Send(m, Tab)));
    }

    [Fact]
    public void A_name_inside_a_comment_or_a_string_is_not_one()
    {
        Assert.Equal("-- sel  ", Text(Send(Type(Model(), "-- sel"), Tab)));
        Assert.Equal("SELECT 'sel ", Text(Send(Type(Model(), "SELECT 'sel"), Tab)));
    }

    [Fact]
    public void Tab_with_a_selection_and_no_session_still_indents()
    {
        var m = Model("sel");
        m = Send(m, new SelectAllMsg());
        Assert.Equal("    ", Text(Send(m, Tab)));
    }

    // ── The completion list ──────────────────────────────────────────────────

    [Fact]
    public void Snippets_are_in_the_list_where_a_statement_starts_and_picking_one_expands_it()
    {
        var m = Type(Model(settings: new KilnSettings()), "selc");
        Assert.NotNull(m.ActiveCompletion);
        var picked = m.ActiveCompletion!.Picked;
        Assert.Equal(Data.Completion.CompletionKind.Snippet, picked.Kind);
        Assert.Equal("selc", picked.SnippetName);
        Assert.Equal("SELECT COUNT(*) FROM", picked.Detail);

        m = Send(m, Enter);
        Assert.Equal("SELECT COUNT(*) FROM table", Text(m));
        Assert.Equal("table", Selected(m));
        Assert.Null(m.ActiveCompletion);
    }

    [Fact]
    public void A_keyword_typed_as_the_name_still_leads_the_list_but_Tab_asks_for_the_snippet()
    {
        var m = Type(Model(settings: new KilnSettings()), "sel");
        Assert.NotNull(m.ActiveCompletion);
        Assert.Equal("SELECT", m.ActiveCompletion!.Picked.Label);
        Assert.Contains(m.ActiveCompletion.Items, i => i.SnippetName == "sel");

        Assert.Equal("SELECT TOP (100) * FROM table", Text(Send(m, Tab)));
    }

    [Fact]
    public void Snippets_are_not_offered_in_the_middle_of_a_statement()
    {
        var m = Type(Model("SELECT * FROM Sales.", settings: new KilnSettings()), "sel");
        Assert.True(m.ActiveCompletion is null || m.ActiveCompletion.Items.All(i => i.SnippetName is null));
    }

    [Fact]
    public void Tab_takes_the_pick_while_the_list_is_open_in_a_placeholder_and_the_next_Tab_moves_on()
    {
        var m = Model("", settings: new KilnSettings());
        m = m with { Schemas = m.Schemas.SetItem(KilnModel.SchemaKey("srv", "master"), new Kiln.Completion.SchemaEntry(Completion.TestSchema.Snapshot)) };
        m = Send(Type(m, "upd"), Tab);
        m = Type(m, "Cust");
        Assert.NotNull(m.ActiveCompletion);

        m = Send(m, Tab);
        Assert.StartsWith("UPDATE Sales.Customer\nSET column", Text(m));
        Assert.NotNull(m.Editor.Snippet);

        m = Send(m, Tab);
        Assert.Equal("column", Selected(m));
    }

    // ── User snippets ────────────────────────────────────────────────────────

    [Fact]
    public void A_user_snippet_replaces_a_built_in_one_of_the_same_name_and_is_in_the_list()
    {
        var m = Model("", settings: WithSnippets(("sel", "SELECT * FROM $0"), ("mine", "x")));
        Assert.Equal("SELECT * FROM ", Text(Send(Type(m, "sel"), Tab)));
        Assert.Contains(Type(Model("", settings: WithSnippets(("mine", "x")) with { Autocomplete = true }), "mi").ActiveCompletion!.Items, i => i.SnippetName == "mine");
    }

    [Fact]
    public void An_empty_user_body_switches_a_built_in_snippet_off()
    {
        var m = Model("", settings: WithSnippets(("sel", "")) with { Autocomplete = false });
        Assert.Equal("sel ", Text(Send(Type(m, "sel"), Tab)));
        Assert.DoesNotContain(Type(Model("", settings: WithSnippets(("sel", "")) with { Autocomplete = true }), "se").ActiveCompletion!.Items, i => i.SnippetName == "sel");
    }

    // ── Mirrors ──────────────────────────────────────────────────────────────

    [Fact]
    public void Typing_in_a_stop_repeats_it_in_its_mirrors_and_the_cursor_stays_in_the_typed_one()
    {
        var m = Send(Type(Model(), "ifo"), Tab);
        Assert.Equal("IF OBJECT_ID(N'dbo.table', N'U') IS NOT NULL\n    DROP TABLE dbo.table;", Text(m));

        m = Type(m, "t1");
        Assert.Equal("IF OBJECT_ID(N't1', N'U') IS NOT NULL\n    DROP TABLE t1;", Text(m));
        Assert.Equal((0, 17), (m.Editor.Text.CursorRow, m.Editor.Text.CursorCol));

        m = Type(m, "x");
        Assert.Equal("IF OBJECT_ID(N't1x', N'U') IS NOT NULL\n    DROP TABLE t1x;", Text(m));
        m = Send(m, Key(ConsoleKey.Backspace, '\b'));
        m = Send(m, Key(ConsoleKey.Backspace, '\b'));
        Assert.Equal("IF OBJECT_ID(N't', N'U') IS NOT NULL\n    DROP TABLE t;", Text(m));
    }

    [Fact]
    public void Emptying_a_stop_empties_its_mirrors_and_typing_again_fills_them()
    {
        var m = Send(Type(Model(), "ifo"), Tab);
        m = Send(m, Key(ConsoleKey.Backspace, '\b'));   // the selection goes
        Assert.Equal("IF OBJECT_ID(N'', N'U') IS NOT NULL\n    DROP TABLE ;", Text(m));
        m = Type(m, "a");
        Assert.Equal("IF OBJECT_ID(N'a', N'U') IS NOT NULL\n    DROP TABLE a;", Text(m));
    }

    [Fact]
    public void A_keystroke_and_the_mirror_edits_it_caused_are_one_undo_step()
    {
        var m = Send(Type(Model(), "ifo"), Tab);
        m = Type(m, "ab");
        Assert.Equal("IF OBJECT_ID(N'ab', N'U') IS NOT NULL\n    DROP TABLE ab;", Text(m));
        m = Send(m, new UndoMsg());
        Assert.Equal("IF OBJECT_ID(N'a', N'U') IS NOT NULL\n    DROP TABLE a;", Text(m));
    }

    [Fact]
    public void The_cursor_loop_keeps_three_places_in_step_and_the_rest_unchanged()
    {
        var m = Send(Type(Model(), "cur"), Tab);
        m = Type(m, "@n");          // $1, three places
        m = Send(m, Tab);
        m = Send(m, Tab);           // $3
        m = Type(m, "c");
        var text = Text(m);
        Assert.Contains("DECLARE @n INT;", text);
        Assert.Contains("DECLARE c CURSOR", text);
        Assert.Contains("OPEN c;", text);
        Assert.Equal(2, text.Split("FETCH NEXT FROM c INTO @n;").Length - 1);
        Assert.Contains("CLOSE c;\nDEALLOCATE c;", text);
    }

    // ── Ending a session ─────────────────────────────────────────────────────

    [Fact]
    public void Moving_out_of_the_snippet_ends_the_session_and_Tab_is_a_tab_again()
    {
        var m = Send(Type(Model("SELECT 1;\n"), "sel"), Tab);
        m = Send(m, Key(ConsoleKey.UpArrow));
        Assert.Null(m.Editor.Snippet);
        m = Send(m, Key(ConsoleKey.Home));
        Assert.Equal("    SELECT 1;", Text(Send(m, Tab)).Split('\n')[0]);
    }

    [Fact]
    public void Moving_within_the_snippet_keeps_the_session()
    {
        var m = Send(Type(Model(), "upd"), Tab);
        m = Send(m, Key(ConsoleKey.DownArrow));
        Assert.NotNull(m.Editor.Snippet);
    }

    [Fact]
    public void Replacing_the_whole_script_ends_the_session()
    {
        var m = Send(Type(Model(), "sel"), Tab);
        m = Send(m, new SelectAllMsg());
        m = Send(m, Char('x'));
        Assert.Null(m.Editor.Snippet);
    }

    private static KeyMsg Char(char c) => Key(ConsoleKey.A, c);

    [Fact]
    public void Each_buffer_has_its_own_session()
    {
        var m = Send(Type(Model(), "upd"), Tab);
        m = NewBuffer(m);
        Assert.Null(m.Editor.Snippet);
        m = Send(m, new SwitchBufferMsg(0));
        Assert.NotNull(m.Editor.Snippet);
        Assert.Equal("table", Selected(m));
    }

    // ── The palette and Vim ──────────────────────────────────────────────────

    [Fact]
    public void Insert_snippet_lists_them_and_picking_one_puts_it_at_the_cursor()
    {
        var m = Send(Model("SELECT 1;\n"), new OpenSnippetsMsg());
        var picker = Assert.IsType<PickerOverlay>(m.Overlay);
        Assert.Contains(picker.State.Matches, e => e.Key == "tran");

        m = m with { Overlay = null };
        m = Send(m, new InsertSnippetMsg("del"));
        Assert.Equal("SELECT 1;\nDELETE FROM table\nWHERE condition;", Text(m));
        Assert.Equal("table", Selected(m));
    }

    [Fact]
    public void Inserting_a_snippet_over_a_selection_replaces_it()
    {
        var m = Model("old text");
        m = Send(m, new SelectAllMsg());
        m = Send(m, new InsertSnippetMsg("selc"));
        Assert.Equal("SELECT COUNT(*) FROM table", Text(m));
    }

    [Fact]
    public void An_unknown_snippet_says_so()
    {
        var m = Send(Model(), new InsertSnippetMsg("nope"));
        Assert.True(m.NoticeIsError);
        Assert.Contains("nope", m.Notice);
    }

    [Fact]
    public void In_Vim_Insert_mode_Tab_expands_and_walks_the_stops()
    {
        var m = Send(Type(Model(vim: true), "sel"), Tab);
        Assert.Equal("SELECT TOP (100) * FROM table", Text(m));
        Assert.Equal("table", Selected(m));
        m = Type(m, "T1");
        Assert.Equal("SELECT TOP (100) * FROM T1", Text(m));

        m = Send(Type(Model(vim: true), "upd"), Tab);
        m = Send(m, Tab);
        Assert.Equal("column", Selected(m));
        m = Send(m, ShiftTab);
        Assert.Equal("table", Selected(m));
    }

    [Fact]
    public void In_Vim_Insert_mode_mirrors_follow_the_typing()
    {
        var m = Send(Type(Model(vim: true), "ifo"), Tab);
        m = Type(m, "z");
        Assert.Equal("IF OBJECT_ID(N'z', N'U') IS NOT NULL\n    DROP TABLE z;", Text(m));
    }

    [Fact]
    public void Leaving_Insert_mode_ends_the_session_and_Tab_in_Normal_mode_is_not_a_snippets()
    {
        var m = Send(Type(Model(vim: true), "upd"), Tab);
        m = Send(m, Esc);
        Assert.Null(m.Editor.Snippet);
        Assert.Equal(VimMode.Normal, m.Editor.Vim!.Mode);
        var before = Text(m);
        Assert.Equal(before, Text(Send(m, Tab)));
    }

    [Fact]
    public void The_snippet_command_in_Vim_inserts_it_in_Insert_mode_ready_to_fill_in()
    {
        var m = Model("", vim: true);
        m = Send(m, Esc);
        m = Send(m, Char(':'));
        m = Type(m, "snippet del");
        m = Send(m, Enter);
        Assert.Equal("DELETE FROM table\nWHERE condition;", Text(m));
        Assert.Equal(VimMode.Insert, m.Editor.Vim!.Mode);
        Assert.Equal("table", Selected(m));
    }
}
