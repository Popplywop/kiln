using ConsoleForge.Core;

using Kiln.Connection;
using Kiln.Data.Execution;
using Kiln.Editor;
using Kiln.Keys;
using Kiln.Results;
using Kiln.Running;
using Kiln.Views;
using ConsoleForge.Styling;

namespace Kiln.Tests.Views;

public class KilnViewTests
{
    private static readonly ColumnInfo[] Columns =
    [
        new(0, "id", "int", 4, 10, 0, false),
        new(1, "name", "nvarchar", 20, null, null, true),
    ];

    private static KilnModel Model(string text = "select 1") =>
        (KilnModel.Start(new ConnectState(), EditorState.Open("demo.sql", text)) with
        {
            Screen = Screen.Main,
            Info = new SessionInfo("srv", "master", 55),
            Width = 80,
            Height = 24,
        }).Relayout();

    private static string[] Draw(KilnModel m) => TextScreen.Draw(m.View(), m.Width, m.Height);

    private static KilnModel WithGrid()
    {
        var m = Model();
        m = m with { Run = new RunState { Id = 1, Handle = new RunHandle(), Script = "x", Started = default, Now = default } };
        m = (KilnModel)m.Update(new QueryEventMsg(1, new ResultSetStarted(0, 0, Columns))).Model;
        return (KilnModel)m.Update(new QueryEventMsg(1, new RowsReceived(0, 0, [new object?[] { 1, "ada" }, new object?[] { 2, "bob" }]))).Model;
    }

    [Fact]
    public void The_focused_grid_draws_its_selected_row_in_the_themes_row_background_and_an_unfocused_one_dimmer()
    {
        var m = WithGrid();
        TextScreen Paint(KilnModel model) => TextScreen.Paint(model.View(), model.Width, model.Height, Theming.Theme);
        static int RowOf(TextScreen s, string text) => Array.FindIndex(s.Lines, l => l.Contains(text));
        static int ColOf(TextScreen s, string text) => s.Lines[RowOf(s, text)].IndexOf(text, StringComparison.Ordinal);

        var unfocused = Paint(m with { Focus = Pane.Editor });
        var focused = Paint(m with { Focus = Pane.Results });

        // "ada" is in the name column; the cell cursor is on the id column of the same row.
        var (row, col) = (RowOf(focused, "ada"), ColOf(focused, "ada"));
        Assert.True(row >= 0);
        Assert.Equal(Theming.Theme.SelectedRowStyle.Bg, focused.StyleAt(col, row).Bg);
        Assert.Equal(Theming.Theme.SelectedRowInactiveStyle.Bg, unfocused.StyleAt(col, row).Bg);
        Assert.NotEqual(Theming.Theme.SelectedRowStyle.Bg, Theming.Theme.SelectedRowInactiveStyle.Bg);
        // The cell cursor is a step brighter than its row, in either.
        var idCol = Enumerable.Range(0, m.Width).First(c => Equals(focused.StyleAt(c, row).Bg, Theming.Theme.SelectedCellStyle.Bg));
        Assert.Equal('1', focused.Lines[row][idCol..].TrimStart()[0]);
        Assert.True(idCol > focused.Lines[row].IndexOf('1')); // past the row number, in the id column
        Assert.Equal(Theming.Theme.SelectedCellStyle.Bg, focused.StyleAt(idCol, row).Bg);
        Assert.NotEqual(unfocused.StyleAt(col, row).Bg, unfocused.StyleAt(idCol, row).Bg);
        // Other rows have no background; nothing is reverse video.
        Assert.Null(focused.StyleAt(ColOf(focused, "bob"), RowOf(focused, "bob")).Bg);
        Assert.False(focused.AnyReverse);
        Assert.False(unfocused.AnyReverse);
    }

    [Fact]
    public void The_grid_keeps_its_cursor_and_key_when_the_editor_has_the_keys()
    {
        var m = WithGrid() with { Focus = Pane.Editor };
        var table = Frame.Focusable<ConsoleForge.Widgets.Table>(m.View()).Single();
        Assert.Equal(ResultGrid.Key, table.FocusKey);
        Assert.False(table.HasFocus);
        Assert.Equal(0, table.SelectedIndex);
    }

    [Fact]
    public void Layout_gives_the_grid_a_region_whose_height_is_the_pane_less_its_tab_bar()
    {
        // The grid's viewport is whatever the framework reports for this key; it is the Body of the
        // Tabs, which lays its body out, so layout finds the grid there.
        var m = Model();
        m = m with { Run = new RunState { Id = 1, Handle = new RunHandle(), Script = "x", Started = default, Now = default } };
        m = (KilnModel)m.Update(new QueryEventMsg(1, new ResultSetStarted(0, 0, Columns))).Model;

        var view = m.View();
        var layout = ConsoleForge.Layout.LayoutEngine.Resolve(view, m.Width, m.Height);
        var grid = ConsoleForge.Core.FocusManager.CollectFocusable(view).Single(f => f.FocusKey == ResultGrid.Key);

        Assert.True(layout.TryGetRegion(grid, out var region));
        // Border, tab bar; the set strip is in the border's top edge, and the Table's own header row is still inside the region.
        Assert.Equal(m.Layout.ResultsRows - PaneLayout.BorderRows - PaneLayout.TabBarRows, region.Height);
        Assert.Equal(m.Width - 2, region.Width);
    }

    [Fact]
    public void Main_screen_has_gutter_text_tabs_status_and_help()
    {
        var screen = Draw(Model("select 1\nfrom t"));
        Assert.StartsWith("╭─ demo.sql ", screen[0]);
        Assert.StartsWith("│ 1 select 1", screen[1]);
        Assert.StartsWith("│ 2 from t", screen[2]);
        Assert.Contains(screen, l => l.Contains("Results") && l.Contains("Messages"));
        Assert.Contains("srv · master · spid 55", screen[^2]);
        Assert.Contains("demo.sql", screen[^2]);
        Assert.Contains("F5 run", screen[^1]);
    }

    [Fact]
    public void Gutter_grows_with_the_line_count_and_numbers_stay_real_when_scrolled()
    {
        var text = string.Join('\n', Enumerable.Range(1, 120).Select(i => "row" + i));
        var m = Frame.Settle(Model(text));
        Assert.StartsWith("│   1 row1", Draw(m)[1]);

        m = (KilnModel)m.Update(new KeyMsg(ConsoleKey.End, null, Ctrl: true)).Model;
        var screen = Draw(m);
        Assert.Contains(screen, l => l.StartsWith("│ 120 row120"));
        Assert.DoesNotContain(screen, l => l.StartsWith("│   1 row1"));
    }

    [Fact]
    public void Cursor_is_drawn_after_the_gutter()
    {
        var m = Model("ab\ncd");
        m = (KilnModel)m.Update(new KeyMsg(ConsoleKey.RightArrow, null)).Model;
        var (_, cursor) = TextScreen.DrawWithCursor(m.View(), m.Width, m.Height);

        // Border, marker column, one digit, one space: text starts at column 4, so Col 1 is at 5, one row down.
        Assert.Equal((5, 1), (cursor?.Col, cursor?.Row));

        m = (KilnModel)m.Update(new KeyMsg(ConsoleKey.DownArrow, null)).Model;
        Assert.Equal(2, TextScreen.DrawWithCursor(m.View(), m.Width, m.Height).Cursor?.Row);
    }

    [Fact]
    public void Dirty_marker_and_cursor_position_are_in_the_status_bar()
    {
        var m = Model("ab");
        m = (KilnModel)m.Update(new KeyMsg(ConsoleKey.C, 'c')).Model;
        var bar = Draw(m)[^2];
        Assert.Contains("demo.sql [+]", bar);
        Assert.Contains("Ln 1, Col 2", bar);
    }

    [Fact]
    public void Result_grid_shows_header_and_formatted_rows()
    {
        var m = Model() with { Run = new RunState { Id = 1, Handle = new RunHandle(), Script = "x" } };
        m = (KilnModel)m.Update(new QueryEventMsg(1, new ResultSetStarted(0, 0, Columns))).Model;
        m = (KilnModel)m.Update(new QueryEventMsg(1, new RowsReceived(0, 0, [new object?[] { 1, "ann" }, new object?[] { 2, null }]))).Model;
        var screen = Draw(m);

        Assert.Contains(screen, l => l.Contains("Set 1 of 1 · 2 rows"));
        Assert.Contains(screen, l => l.Contains("id") && l.Contains("name"));
        Assert.Contains(screen, l => l.Contains("1") && l.Contains("ann"));
        Assert.Contains(screen, l => l.Contains("2") && l.Contains("NULL"));
    }

    [Fact]
    public void Messages_tab_shows_errors_and_the_error_count_in_its_label()
    {
        var m = Model() with { Run = new RunState { Id = 1, Handle = new RunHandle(), Script = "x" } };
        m = (KilnModel)m.Update(new QueryEventMsg(1, new QueryError { BatchIndex = 0, Number = 208, Severity = 16, State = 1, LineNumber = 1, ScriptLine = 1, Message = "Invalid object name 'x'." })).Model;
        m = (KilnModel)m.Update(new QueryEventMsg(1, new QueryCompleted(TimeSpan.Zero, 1))).Model;
        var screen = Draw(m);

        Assert.Contains(screen, l => l.Contains("Messages (1 error)"));
        Assert.Contains(screen, l => l.Contains("Msg 208, Level 16, State 1, Line 1"));
        Assert.Contains(screen, l => l.Contains("Invalid object name 'x'."));
    }

    [Fact]
    public void Running_state_and_gutter_marker_show_while_a_query_runs()
    {
        var m = Model("select 1") with
        {
            Run = new RunState { Id = 1, Handle = new RunHandle(), Script = "select 1", Started = DateTimeOffset.UnixEpoch, Now = DateTimeOffset.UnixEpoch.AddSeconds(3) },
        };
        m = m with { Editor = m.Editor with { RunLines = (1, 1) } };
        var screen = Draw(m);
        Assert.Contains("running 0:03.0", screen[^2]);
        Assert.StartsWith("│▶1 select 1", screen[1]);
        Assert.Contains("esc cancel", screen[^1]);
    }

    [Fact]
    public void Maximizing_a_pane_hides_the_other()
    {
        var m = (KilnModel)Model().Update(new ToggleMaximizeMsg()).Model;
        Assert.DoesNotContain(Draw(m), l => l.Contains("Messages"));
    }

    [Fact]
    public void Parse_errors_mark_the_gutter_and_the_status_bar()
    {
        // 140 columns shows the explorer by default; this is about the editor's own left edge.
        var m = Model("selec 1") with { Width = 140, StoredSettings = new Kiln.Settings.KilnSettings { Explorer = new() { Visible = false } } };
        m = (KilnModel)m.Update(new DiagnosticsMsg(m.Editor.Version, [new Kiln.Data.Scripting.ScriptError(1, 1, 0, "Incorrect syntax near 'selec'.")])).Model;
        var screen = Draw(m);
        Assert.StartsWith("│●1 selec 1", screen[1]);
        Assert.Contains("✗ 1 parse error", screen[^2]);
        Assert.Contains("Incorrect syntax near 'selec'.", screen[^2]);
    }

    [Fact]
    public void Password_prompt_never_draws_the_password()
    {
        var target = ConnectionTarget.FromConnectionString("Server=x;User Id=bob");
        var m = KilnModel.Start(ConnectState.For(target, []), new EditorState()) with { Width = 80, Height = 24 };
        foreach (var ch in "hunter2") m = (KilnModel)m.Update(new KeyMsg(ConsoleKey.A, ch)).Model;
        var text = string.Join('\n', Draw(m));
        Assert.DoesNotContain("hunter2", text);
        Assert.Contains("•••••••", text);
        Assert.Contains("as bob", text);
    }

    [Fact]
    public void Password_field_keeps_the_real_text_and_offers_no_way_to_copy_it()
    {
        var target = ConnectionTarget.FromConnectionString("Server=x;User Id=bob");
        var m = KilnModel.Start(ConnectState.For(target, []), new EditorState()) with { Width = 80, Height = 24 };
        foreach (var ch in "hunter2") m = (KilnModel)m.Update(new KeyMsg(ConsoleKey.A, ch)).Model;
        m = (KilnModel)m.Update(new KeyMsg(ConsoleKey.LeftArrow, null, Shift: true)).Model;
        Assert.Equal("hunter2", m.Connect.Password.Value);

        // Ctrl+X on a selected password: no clipboard command, nothing cut. (Ctrl+C on this screen quits,
        // so it never reaches the field.)
        var (next, cmd) = m.Update(new KeyMsg(ConsoleKey.X, null, Ctrl: true));
        Assert.Null(cmd);
        Assert.Equal("hunter2", ((KilnModel)next).Connect.Password.Value);
        Assert.DoesNotContain("hunter2", string.Join('\n', Draw(m)));
    }

    [Fact]
    public void Palette_overlay_draws_over_the_screen()
    {
        var m = (KilnModel)Model().Update(new OpenPaletteMsg()).Model;
        Assert.Contains(Draw(m), l => l.Contains("Commands"));
    }

    [Fact]
    public void Open_prompt_shows_the_typed_path_the_directory_and_the_matches()
    {
        // A short directory: the prompt cuts a long one, and the working directory can be anything.
        var m = (KilnModel)(Model() with { WorkingDirectory = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "w") }).Update(new OpenFileMsg()).Model;
        m = (KilnModel)m.Update(new DirectoryListedMsg(m.BaseDirectory,
            [new Kiln.Files.DirEntry("sub", true), new Kiln.Files.DirEntry("a.sql", false), new Kiln.Files.DirEntry("b.sql", false)], null)).Model;
        m = (KilnModel)m.Update(new KeyMsg(ConsoleKey.A, 'a')).Model;
        var screen = Draw(m);
        Assert.Contains(screen, l => l.Contains("Open file"));
        Assert.Contains(screen, l => l.Contains("│a "));
        Assert.Contains(screen, l => l.Contains(" in " + m.BaseDirectory));
        Assert.Contains(screen, l => l.Contains("a.sql"));
        Assert.DoesNotContain(screen, l => l.Contains("b.sql"));

    }

    [Fact]
    public void Open_prompt_with_nothing_matching_says_so()
    {
        // A short directory: the prompt cuts a long one, and the working directory can be anything.
        var m = (KilnModel)(Model() with { WorkingDirectory = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "w") }).Update(new OpenFileMsg()).Model;
        m = (KilnModel)m.Update(new DirectoryListedMsg(m.BaseDirectory, [new Kiln.Files.DirEntry("a.sql", false)], null)).Model;
        m = (KilnModel)m.Update(new KeyMsg(ConsoleKey.Z, 'z')).Model;
        Assert.Contains(Draw(m), l => l.Contains("no matches"));
    }

    // ── Find bar ─────────────────────────────────────────────────────────────

    private static KilnModel Finding(string text, string query, bool replace = false)
    {
        var m = (KilnModel)Model(text).Update(new KeyMsg(ConsoleKey.F, 'f', Ctrl: true)).Model;
        if (replace) m = (KilnModel)m.Update(new KeyMsg(ConsoleKey.H, 'h', Ctrl: true)).Model;
        else foreach (var ch in query) m = (KilnModel)m.Update(new KeyMsg(ConsoleKey.A, ch)).Model;
        return m;
    }

    [Fact]
    public void Find_bar_sits_at_the_bottom_of_the_editor_pane_with_the_count_and_toggles()
    {
        var m = Finding("select a\nfrom t\nselect b", "select");
        var screen = Draw(m);
        // The bar is inside the editor's box: the bottom border comes after it.
        var barRow = m.Layout.EditorRows - 2;
        Assert.Contains("Find", screen[barRow]);
        Assert.Contains("select", screen[barRow]);
        Assert.Contains("1 of 2", screen[barRow]);
        Assert.Contains("[Aa]", screen[barRow]);
        Assert.Contains("[W]", screen[barRow]);
        // The text above it is still the buffer, and the results tabs start right below the bar.
        Assert.StartsWith("│ 1 select a", screen[1]);
        Assert.StartsWith("╰", screen[barRow + 1]);
        Assert.Contains("Results", screen[barRow + 3]);
        // The help bar lists the bar's keys.
        Assert.Contains("enter next", screen[^1]);
        Assert.Contains("esc close", screen[^1]);
    }

    [Fact]
    public void Find_bar_says_when_nothing_matches()
    {
        Assert.Contains("no matches", Draw(Finding("abc", "zzz"))[Finding("abc", "zzz").Layout.EditorRows - 2]);
    }

    [Fact]
    public void Replace_row_shows_under_the_find_row()
    {
        var m = Finding("abc", "", replace: true);
        var screen = Draw(m);
        var last = m.Layout.EditorRows - 2;
        Assert.Contains("Find", screen[last - 1]);
        Assert.Contains("With", screen[last]);
        Assert.Contains("alt+a all", screen[last]);
    }

    [Fact]
    public void The_terminal_cursor_is_in_the_bar_while_it_has_the_keyboard()
    {
        var m = Finding("select a", "sel");
        var (_, cursor) = TextScreen.DrawWithCursor(m.View(), m.Width, m.Height);
        Assert.Equal(m.Layout.EditorRows - 2, cursor?.Row);
    }

    [Fact]
    public void Matches_are_highlighted_in_the_visible_lines_and_the_current_one_stands_out()
    {
        var m = Finding("foo bar foo\nbaz", "foo");
        var screen = TextScreen.Paint(m.View(), m.Width, m.Height, Theming.Theme);
        // Text starts after the border and the gutter (marker column, one digit, one space), on row 1.
        Style Cell(int col) => screen.StyleAt(4 + col, 1);
        // The current match (the first) is CurSearch, the other Search: the theme's backgrounds, never reverse video.
        Assert.Equal(Theming.Theme.CurrentSearchMatchStyle.Bg, Cell(0).Bg);
        Assert.Equal(Theming.Theme.CurrentSearchMatchStyle.Bg, Cell(2).Bg);
        Assert.Null(Cell(3).Bg); // the space after the first foo
        Assert.Null(Cell(5).Bg);
        Assert.Equal(Theming.Theme.SearchMatchStyle.Bg, Cell(8).Bg);
        Assert.Null(screen.StyleAt(4, 2).Bg);
        Assert.NotEqual(Cell(0).Bg, Cell(8).Bg);
        Assert.All([Cell(0), Cell(8)], s => Assert.False(TextScreen.IsReverse(s)));
    }

    [Fact]
    public void The_find_matches_are_passed_to_the_text_area_with_the_current_one()
    {
        var m = Finding("foo bar foo\nbaz foo", "foo");
        var area = Frame.Focusable<ConsoleForge.Widgets.TextArea>(m.View()).Single();
        Assert.Equal(
            [new ConsoleForge.Widgets.TextHighlight(0, 0, 3), new(0, 8, 11), new(1, 4, 7)],
            area.Highlights!);
        Assert.Equal(m.Find!.CurrentIn(m.Editor.Text), area.CurrentHighlight);
        Assert.Equal(0, area.CurrentHighlight);
    }

    [Fact]
    public void Matches_for_an_older_text_are_not_passed_to_the_text_area()
    {
        var m = Finding("foo", "foo");
        m = m with { Find = m.Find! with { MatchedVersion = m.Editor.Version - 1 } };
        var area = Frame.Focusable<ConsoleForge.Widgets.TextArea>(m.View()).Single();
        Assert.Null(area.Highlights);
        Assert.Equal(-1, area.CurrentHighlight);
    }

    [Fact]
    public void Match_highlight_composes_with_syntax_colours()
    {
        var m = Finding("select 1", "sel");
        m = m with { Editor = m.Editor.WithHighlight(m.Editor.Version, Highlighting.Compute(m.Editor.FullText)) };
        var screen = TextScreen.Paint(m.View(), m.Width, m.Height, Theming.Theme);
        var inside = screen.StyleAt(4, 1);      // "s" of select: a keyword and a match
        var outside = screen.StyleAt(7, 1);     // "e" of select: a keyword, not a match
        Assert.Equal(Theming.Theme.CurrentSearchMatchStyle.Bg, inside.Bg);
        Assert.Null(outside.Bg);
        Assert.False(TextScreen.IsReverse(inside));
        Assert.NotNull(outside.Fg);              // the keyword colour is still there beside the match
    }

    [Fact]
    public void Closing_the_bar_removes_the_highlight_and_gives_the_row_back()
    {
        var m = Finding("foo", "foo");
        m = (KilnModel)m.Update(new KeyMsg(ConsoleKey.Escape, null)).Model;
        var screen = TextScreen.Paint(m.View(), m.Width, m.Height, Theming.Theme);
        Assert.Null(m.Find);
        Assert.DoesNotContain("Find", Draw(m)[m.Layout.EditorRows - 1]);
        Assert.Null(Frame.Focusable<ConsoleForge.Widgets.TextArea>(m.View()).Single().Highlights);
        Assert.NotEqual(Theming.Theme.SearchMatchStyle.Bg, screen.StyleAt(4, 1).Bg);
        Assert.NotEqual(Theming.Theme.CurrentSearchMatchStyle.Bg, screen.StyleAt(4, 1).Bg);
    }

    // ── Saved connections ────────────────────────────────────────────────────

    private static KilnModel OnConnectScreen(params Kiln.Data.Connections.ConnectionProfile[] profiles) =>
        KilnModel.Start(ConnectState.Choose(profiles), new EditorState()) with { Width = 100, Height = 24 };

    private static KilnModel Press(KilnModel m, ConsoleKey key, char? c = null) => (KilnModel)m.Update(new KeyMsg(key, c)).Model;

    [Fact]
    public void Connect_screen_lists_profiles_and_the_keys_to_manage_them()
    {
        var m = OnConnectScreen(new Kiln.Data.Connections.ConnectionProfile("dev", "localhost", "master"), new Kiln.Data.Connections.ConnectionProfile("prod", "db"));
        var screen = Draw(m);
        Assert.Contains(screen, l => l.Contains("dev") && l.Contains("localhost/master"));
        Assert.Contains("n new", screen[^1]);
        Assert.Contains("e edit", screen[^1]);
        Assert.Contains("d delete", screen[^1]);

        Assert.Contains(Draw(OnConnectScreen()), l => l.Contains("Press n to add one"));
    }

    [Fact]
    public void Connect_screen_draws_the_form_with_no_password_field()
    {
        var m = Press(OnConnectScreen(new Kiln.Data.Connections.ConnectionProfile("dev", "localhost", "master", Kiln.Data.Connections.AuthenticationKind.SqlLogin, "sa")), ConsoleKey.E, 'e');
        var screen = Draw(m);
        Assert.Contains(screen, l => l.Contains("Edit connection"));
        Assert.Contains(screen, l => l.Contains("Name") && l.Contains("dev"));
        Assert.Contains(screen, l => l.Contains("Server") && l.Contains("localhost"));
        Assert.Contains(screen, l => l.Contains("Database") && l.Contains("master"));
        Assert.Contains(screen, l => l.Contains("Sign in") && l.Contains("SQL login"));
        Assert.Contains(screen, l => l.Contains("User") && l.Contains("sa"));
        Assert.DoesNotContain(screen, l => l.Contains("Password"));
        Assert.Contains("enter save", screen[^1]);

        // Integrated sign-in has no user row.
        var integrated = Press(Press(Press(Press(m, ConsoleKey.Tab), ConsoleKey.Tab), ConsoleKey.Tab), ConsoleKey.RightArrow);
        Assert.DoesNotContain(Draw(integrated), l => l.TrimStart().StartsWith("│User") || l.Contains(" User "));
        Assert.Contains(Draw(integrated), l => l.Contains("Windows integrated"));
    }

    [Fact]
    public void Connect_screen_asks_before_deleting()
    {
        var m = Press(OnConnectScreen(new Kiln.Data.Connections.ConnectionProfile("dev", "localhost")), ConsoleKey.D, 'd');
        Assert.Contains(Draw(m), l => l.Contains("Delete 'dev'?"));
    }

    [Fact]
    public void Save_connection_prompt_names_what_it_stores()
    {
        var m = Model() with { Connect = ConnectState.For(ConnectionTarget.FromConnectionString("Server=x;Integrated Security=true"), []) };
        m = (KilnModel)m.Update(new SaveConnectionMsg()).Model;
        var screen = Draw(m);
        Assert.Contains(screen, l => l.Contains("Save connection"));
        Assert.Contains(screen, l => l.Contains("never the password"));
    }
}
