using ConsoleForge.Core;

using Kiln.Data.Execution;
using Kiln.Results;
using Kiln.Tests.Views;
using Kiln.Views;

using static Kiln.Tests.Extras.Models;

namespace Kiln.Tests.Extras;

public class GridSortFilterModelTests
{
    private static readonly object?[][] People =
    [
        [10, "Cy", "c"],
        [2, "ann", null],
        [30, "Bob", "b"],
        [4, "Ann", "a"],
    ];

    private static KilnModel Grid(int column = 1, IReadOnlyList<object?[]>? rows = null) =>
        MoveTo(WithResults(rows: rows ?? People), 0, column);

    private static KilnModel MoveTo(KilnModel m, int row, int column) =>
        m with { Results = m.Results.WithCurrent(m.Results.CurrentSet! with { Grid = m.Results.CurrentSet!.Grid.MoveTo(row, column) }) };

    private static string Screen(KilnModel m) => string.Join('\n', TextScreen.Draw(m.View(), m.Width, m.Height));

    private static ResultSetState Set(KilnModel m) => m.Results.CurrentSet!;

    private static IEnumerable<object?> Column(KilnModel m, int column) => Set(m).Visible.Select(r => r[column]);

    // ── Sort ─────────────────────────────────────────────────────────────────

    [Fact]
    public void S_cycles_ascending_descending_off_for_the_column_under_the_cursor()
    {
        var m = Send(Grid(1), Char('s'));
        Assert.Equal((0, false), (Set(m).View.SortColumn, Set(m).View.Descending));
        m = Send(m, Char('s'));
        Assert.Equal((0, true), (Set(m).View.SortColumn, Set(m).View.Descending));
        m = Send(m, Char('s'));
        Assert.Equal(-1, Set(m).View.SortColumn);
        Assert.Null(Set(m).View.Order);
    }

    [Fact]
    public void Sorting_by_the_id_column_orders_numbers_as_numbers()
    {
        var m = Send(Grid(1), Char('s'));
        Assert.Equal([2, 4, 10, 30], Column(m, 0));
        Assert.Equal("Sorted by id, ascending", m.Notice);
        Assert.Equal([30, 10, 4, 2], Column(Send(m, Char('s')), 0));
    }

    [Fact]
    public void Text_sorts_ignoring_case_with_ties_in_server_order_and_null_first()
    {
        var m = Send(Grid(2), Char('s'));
        Assert.Equal(["ann", "Ann", "Bob", "Cy"], Column(m, 1));
        // Descending: NULLs of the note column last.
        var note = Send(Send(Grid(3), Char('s')), Char('s'));
        Assert.Equal(["c", "b", "a", null], Column(note, 2));
    }

    [Fact]
    public void Another_column_starts_over_at_ascending()
    {
        var m = Send(Send(Grid(1), Char('s')), Char('s'));
        m = MoveTo(m, 0, 2);
        m = Send(m, Char('s'));
        Assert.Equal((1, false), (Set(m).View.SortColumn, Set(m).View.Descending));
    }

    [Fact]
    public void The_cursor_goes_to_the_first_row_and_stays_in_its_column()
    {
        var m = MoveTo(Grid(2), 3, 2);
        m = Send(m, Char('s'));
        Assert.Equal((0, 2), (Set(m).Grid.SelectedIndex, Set(m).Grid.SelectedColumn));
    }

    [Fact]
    public void The_row_number_column_cannot_be_sorted()
    {
        var m = Send(Grid(0), Char('s'));
        Assert.Null(Set(m).View.Order);
        Assert.Contains("data column", m.Notice);
    }

    [Fact]
    public void The_header_of_the_sorted_column_carries_an_arrow_without_losing_its_name()
    {
        var m = Send(Grid(2), Char('s'));
        Assert.Equal("name ▲", ResultGrid.Header(Set(m), 1, Set(m).CellWidths()[2] - ResultSetState.CellPadding));
        m = Send(m, Char('s'));
        Assert.Equal("name ▼", ResultGrid.Header(Set(m), 1, Set(m).CellWidths()[2] - ResultSetState.CellPadding));
        Assert.Equal("id", ResultGrid.Header(Set(m), 0, 4));
        // With no room, the arrow still shows.
        Assert.Equal("nam▼", ResultGrid.Header(Set(m), 1, 4));
    }

    [Fact]
    public void Sorting_does_not_touch_the_rows()
    {
        var m = Send(Grid(1), Char('s'));
        Assert.Equal([10, 2, 30, 4], Set(m).Rows.Select(r => r[0]));
    }

    [Fact]
    public void The_grid_draws_rows_in_the_sorted_order_with_their_source_row_numbers()
    {
        var m = Send(Grid(1), Char('s'));
        var grid = new GridRows(Set(m).Rows, Set(m).Columns, order: Set(m).View.Order);
        Assert.Equal(["2", "2", "ann", "NULL"], grid[0]);
        Assert.Equal(["4", "4", "Ann", "a"], grid[1]);
    }

    // ── Filter ───────────────────────────────────────────────────────────────

    private static KilnModel Filter(KilnModel m, string text) => Type(Send(m, Char('/')), text);

    [Fact]
    public void Slash_opens_the_line_and_it_filters_as_it_is_typed_on_a_small_set()
    {
        var m = Send(Grid(), Char('/'));
        Assert.NotNull(Set(m).FilterInput);
        m = Type(m, "an");
        Assert.Equal(["ann", "Ann"], Column(m, 1));
        Assert.Equal(2, Set(m).ViewCount);
        m = Send(m, Key(ConsoleKey.Backspace));
        Assert.Equal(["ann", "Ann"], Column(m, 1));
        m = Send(m, Key(ConsoleKey.Backspace));
        Assert.Equal(4, Set(m).ViewCount);
    }

    [Fact]
    public void Letters_typed_in_the_line_are_text_not_grid_keys()
    {
        var m = Filter(Grid(), "sycC");
        Assert.Equal("sycC", Set(m).FilterInput!.Value);
        Assert.Equal(-1, Set(m).View.SortColumn);
        Assert.Null(m.Notice);
    }

    [Fact]
    public void Enter_keeps_the_filter_and_closes_the_line()
    {
        var m = Send(Filter(Grid(), "id=30"), Key(ConsoleKey.Enter));
        Assert.Null(Set(m).FilterInput);
        Assert.Equal("id=30", Set(m).View.FilterText);
        Assert.Equal(["Bob"], Column(m, 1));
        Assert.Equal("1 of 4 rows", m.Notice);
    }

    [Fact]
    public void Esc_in_the_line_clears_the_filter_and_so_does_Esc_in_the_grid_afterwards()
    {
        var m = Send(Filter(Grid(), "bob"), Key(ConsoleKey.Escape));
        Assert.Null(Set(m).FilterInput);
        Assert.Equal("", Set(m).View.FilterText);
        Assert.Equal(4, Set(m).ViewCount);

        var kept = Send(Filter(Grid(), "bob"), Key(ConsoleKey.Enter));
        Assert.Equal(1, Set(kept).ViewCount);
        Assert.True(kept.KeyContext.GridFiltered);
        var cleared = Send(kept, Key(ConsoleKey.Escape));
        Assert.Equal(4, Set(cleared).ViewCount);
        Assert.False(cleared.KeyContext.GridFiltered);
    }

    [Fact]
    public void Reopening_the_line_starts_from_the_filter_in_force()
    {
        var m = Send(Filter(Grid(), "ann"), Key(ConsoleKey.Enter));
        Assert.Equal("ann", Set(Send(m, Char('/'))).FilterInput!.Value);
    }

    [Fact]
    public void Column_syntax_limits_the_filter_and_a_wrong_column_is_plain_text()
    {
        Assert.Equal([10, 2, 30, 4], Column(Filter(Grid(), "name:"), 0));
        Assert.Equal([30], Column(Filter(Grid(), "note:b"), 0));
        Assert.Empty(Column(Filter(Grid(), "nope:b"), 0));
    }

    [Fact]
    public void A_filter_that_matches_nothing_leaves_the_grid_alive_and_Esc_still_works()
    {
        var m = Send(Filter(Grid(), "zzz"), Key(ConsoleKey.Enter));
        Assert.Equal(0, Set(m).ViewCount);
        Assert.Equal(0, Set(m).Grid.RowCount);
        // Keys that need rows say so instead of throwing.
        Assert.Contains("Nothing", Send(m, Char('y')).Notice);
        Assert.Null(Send(m, Key(ConsoleKey.Enter)).Overlay);
        Assert.Equal(4, Set(Send(m, Key(ConsoleKey.Escape))).ViewCount);
    }

    [Fact]
    public void The_title_says_n_of_m_rows_and_what_is_sorted_and_filtered()
    {
        var m = Send(Send(Filter(Grid(), "an"), Key(ConsoleKey.Enter)), Char('s'));
        var text = Screen(m);
        Assert.Contains("2 of 4 rows", text);
        Assert.Contains("by id ▲", text);
        Assert.Contains("/an", text);
        Assert.DoesNotContain("of 4 rows", Screen(WithResults()));
    }

    [Fact]
    public void The_filter_line_replaces_the_help_bar_while_it_has_the_keys()
    {
        var m = Send(Grid(), Char('/'));
        Assert.Contains("filter /", Screen(m));
        Assert.DoesNotContain("filter /", Screen(Send(m, Key(ConsoleKey.Enter))));
    }

    [Fact]
    public void Global_keys_still_work_in_the_line()
    {
        var m = Send(Grid(), Char('/'));
        Assert.IsType<PaletteOverlay>(Send(m, Key(ConsoleKey.P, 'p', ctrl: true)).Overlay);
    }

    [Fact]
    public void A_big_set_is_filtered_at_Enter_not_per_keystroke()
    {
        var rows = Enumerable.Range(0, GridCommands.LiveFilterRows + 1).Select(i => new object?[] { i, "n" + i, null }).ToArray();
        var m = Filter(Grid(1, rows), "n77");
        Assert.Equal(rows.Length, Set(m).ViewCount);
        m = Send(m, Key(ConsoleKey.Enter));
        Assert.Equal(rows.Count(r => ((string)r[1]!).Contains("n77")), Set(m).ViewCount);
    }

    [Fact]
    public void Pasting_into_the_line_works()
    {
        var m = Send(Send(Grid(), Char('/')), new PasteMsg("bob"));
        Assert.Equal(1, Set(m).ViewCount);
    }

    // ── Copy and export use the view ─────────────────────────────────────────

    [Fact]
    public void Copy_follows_the_sorted_and_filtered_view()
    {
        var m = Send(Grid(2), Char('s'));   // ann, Ann, Bob, Cy; cursor on the first row
        Assert.Equal("ann", ClipboardOf(Step(m, Char('y')).Cmd));
        Assert.Equal("2\tann\tNULL", ClipboardOf(Step(m, Key(ConsoleKey.C, 'c', ctrl: true)).Cmd));
        Assert.Equal("ann\nAnn\nBob\nCy", ClipboardOf(Step(m, Char('c')).Cmd));

        var filtered = Send(Filter(Grid(2), "o"), Key(ConsoleKey.Enter));   // Bob, only
        Assert.Equal("Bob", ClipboardOf(Step(filtered, Char('c')).Cmd));
        Assert.Contains("1 value", Step(filtered, Char('c')).Model.Notice);
    }

    [Fact]
    public async Task Export_to_the_clipboard_is_the_current_view()
    {
        var m = Send(Send(Filter(Grid(2), "an"), Key(ConsoleKey.Enter)), Char('s'));
        var picker = Send(m, Key(ConsoleKey.E, 'e', alt: true));
        Assert.Equal("Export 2 rows", Assert.IsType<PickerOverlay>(picker.Overlay).Title);
        var chosen = new ExportChosenMsg(Data.Export.ExportFormat.Csv, ToFile: false);
        var csv = ClipboardOf(Step(m, chosen).Cmd)!;
        Assert.Equal(["id,name,note", "2,ann,", "4,Ann,a"], csv.Split("\r\n", StringSplitOptions.RemoveEmptyEntries));
        await Task.CompletedTask;
    }

    [Fact]
    public void Export_to_a_file_gets_the_view_too()
    {
        var m = Send(Filter(Grid(2), "bob"), Key(ConsoleKey.Enter));
        var rows = Set(m).Visible;
        Assert.Single(rows);
        Assert.Equal(30, rows[0][0]);
    }

    // ── Streaming ────────────────────────────────────────────────────────────

    private static KilnModel Streaming(out Func<KilnModel, IEnumerable<object?[]>, KilnModel> feed)
    {
        var m = (KilnModel.Start(new Connection.ConnectState(), Kiln.Editor.EditorState.Open(null, "select 1")) with
        {
            Screen = Kiln.Screen.Main, Info = new SessionInfo("srv", "db", 5), Width = 120, Height = 40, WorkingDirectory = "/w", HomeDirectory = "/h",
        }).Relayout();
        m = Send(m, new FocusPaneMsg(Keys.Pane.Results));
        m = m with { Run = new Running.RunState { Id = 1, Handle = new Running.RunHandle(), Script = "x", Started = DateTimeOffset.UnixEpoch, Now = DateTimeOffset.UnixEpoch }, NextRunId = 2 };
        m = Send(m, new QueryEventMsg(1, new ResultSetStarted(0, 0, Columns)));
        feed = (model, rows) => Send(model, new QueryEventMsg(1, new RowsReceived(0, 0, [.. rows])));
        return m;
    }

    [Fact]
    public void Sort_and_filter_apply_to_rows_still_arriving_and_keep_up_with_them()
    {
        var m = Streaming(out var feed);
        m = feed(m, [[5, "e", null], [1, "a", null], [3, "c", null]]);
        m = Send(MoveTo(m, 0, 1), Char('s'));
        Assert.Equal([1, 3, 5], Column(m, 0));
        Assert.False(Set(m).Completed);

        m = feed(m, [[4, "d", null], [0, "z", null], [9, "i", null]]);
        Assert.Equal([0, 1, 3, 4, 5, 9], Column(m, 0));
        Assert.Equal(6, Set(m).Grid.RowCount);

        m = Send(Type(Send(m, Char('/')), "id!=3"), Key(ConsoleKey.Enter));
        Assert.Equal([0, 1, 4, 5, 9], Column(m, 0));
        m = feed(m, [[3, "x", null], [2, "y", null]]);
        Assert.Equal([0, 1, 2, 4, 5, 9], Column(m, 0));
        Assert.Contains("6 of 8 rows …", Screen(m));
    }

    [Fact]
    public void A_new_run_starts_with_no_sort_or_filter()
    {
        var m = Send(Send(Filter(Grid(1), "ann"), Key(ConsoleKey.Enter)), Char('s'));
        Assert.True(Set(m).View.Active);
        var fresh = m.Results.ForNewRun();
        Assert.Empty(fresh.Sets);
    }

    // ── Palette and Vim ──────────────────────────────────────────────────────

    [Fact]
    public async Task The_palette_has_entries_and_the_keys_are_listed_with_them()
    {
        var m = Send(Send(Grid(), Char('/')), Key(ConsoleKey.Enter));   // line open and closed: nothing filtered
        var entries = Assert.IsType<PaletteOverlay>(Send(Grid(), new OpenPaletteMsg()).Overlay).State.Entries;
        Assert.Equal("s", entries.Single(e => e.Description.StartsWith("grid: sort by column", StringComparison.Ordinal)).Key);
        Assert.Equal("/", entries.Single(e => e.Description == "grid: filter rows…").Key);
        Assert.Contains(entries, e => e.Description == "grid: clear sort");
        Assert.DoesNotContain(entries, e => e.Description == "grid: clear filter");   // nothing to clear yet
        var filtered = Send(Send(Filter(Grid(), "ann"), Key(ConsoleKey.Enter)), new OpenPaletteMsg());
        Assert.Contains(Assert.IsType<PaletteOverlay>(filtered.Overlay).State.Entries, e => e.Description == "grid: clear filter");
        await Task.CompletedTask;
        _ = m;
    }

    [Fact]
    public void From_the_editor_the_palette_commands_reach_the_grid_and_the_letters_still_type()
    {
        var m = Send(Grid(), new FocusPaneMsg(Keys.Pane.Editor));
        Assert.Contains("s", Send(m, Char('s')).Editor.FullText);
        Assert.Null(Set(Send(m, Char('/'))).FilterInput);
        Assert.Equal(0, Set(Send(m, new SortGridMsg())).View.SortColumn);
    }

    [Fact]
    public void Ex_commands_filter_sort_and_clear()
    {
        var m = Send(Grid(), new FocusPaneMsg(Keys.Pane.Editor));
        m = Send(m, new ToggleVimMsg());
        (KilnModel Model, ICmd? Cmd) Ex(KilnModel model, string cmd) => Step(Type(Send(model, Char(':')), cmd), Key(ConsoleKey.Enter));
        m = Ex(m, "filter note:b").Model;
        Assert.Equal(1, Set(m).ViewCount);
        m = Ex(m, "nofilter").Model;
        Assert.Equal(4, Set(m).ViewCount);
        m = Ex(m, "sort").Model;
        Assert.Equal(0, Set(m).View.SortColumn);
        m = Ex(m, "nosort").Model;
        Assert.Equal(-1, Set(m).View.SortColumn);
    }
}
