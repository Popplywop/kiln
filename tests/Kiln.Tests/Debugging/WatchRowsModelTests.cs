using System.Collections.Immutable;

using ConsoleForge.Core;

using Kiln.Connection;
using Kiln.Data.Connections;
using Kiln.Data.Debugging;
using Kiln.Data.Execution;
using Kiln.Debugging;
using Kiln.Editor;
using Kiln.Keys;
using Kiln.Results;
using Kiln.Settings;
using Kiln.Tests.Views;

using static Kiln.Tests.Buffers.BufferTests;
using static Kiln.Tests.Connections.BufferConnectionTests;
using static Kiln.Tests.Connections.ChangeConnectionTests;

namespace Kiln.Tests.Debugging;

/// <summary>A watch that is a query: its size in the Watch tab, and its rows in a popup that follows the steps.</summary>
public class WatchRowsModelTests
{
    private static readonly ColumnInfo[] Columns =
        [new(0, "id", "int", 4, null, null, false), new(1, "name", "nvarchar", 20, null, null, true)];

    private static WatchValue Table(params (int Id, string? Name)[] rows) => new("#t", null, "", null)
    {
        Rows = new WatchRows(Columns, [.. rows.Select(r => new object?[] { r.Id, r.Name })], false),
    };

    private static string Screen(KilnModel m) => string.Join('\n', TextScreen.Draw(m.View(), m.Width, m.Height));

    // Paused on line 1 with #t watched and evaluated, the Watch tab in front with the keys.
    private static KilnModel Watching(WatchValue value)
    {
        var m = WithSession(out _) with
        {
            Editor = EditorState.Open(null, "SELECT 1;\nSELECT 2;\nSELECT 3;"),
            Opener = new SessionOpener(Local, "local", ConnectionEnvironment.None),
            StoredSettings = new KilnSettings { Autocomplete = false },
            Width = 120,
            Height = 36,
        };
        m = Send(m, Key(ConsoleKey.F5, null, alt: true));
        m = Send(m, new AddWatchMsg("#t"));
        return Send(m, new WatchesEvaluatedMsg(m.Run!.Id, [value])) with { Focus = Pane.Results };
    }

    private static KilnModel Open(params (int Id, string? Name)[] rows) => Send(Watching(Table(rows)), Key(ConsoleKey.Enter, '\r'));

    private static WatchRowsOverlay Popup(KilnModel m) => Assert.IsType<WatchRowsOverlay>(m.Overlay);

    // F10, the statement's answer, then the watches'.
    private static KilnModel Step(KilnModel m, WatchValue value)
    {
        m = Send(m, Key(ConsoleKey.F10));
        m = Send(m, new DebugStepDoneMsg(m.Run!.Id, new DebugOutcome(true, ImmutableDictionary<string, object?>.Empty, new SystemValues(RowCount: 1))));
        return Send(m, new WatchesEvaluatedMsg(m.Run!.Id, [value]));
    }

    [Fact]
    public void The_watch_tab_shows_how_many_rows_and_columns()
    {
        Assert.Contains("(2 rows × 2 columns)", Screen(Watching(Table((1, "a"), (2, "b")))));
        var more = Table((1, "a"));
        Assert.Contains("(1+ rows × 2 columns)", Screen(Watching(more with { Rows = more.Rows! with { More = true } })));
    }

    [Fact]
    public void A_query_with_one_cell_shows_its_value()
    {
        var count = new WatchValue("#t", null, "", null) { Rows = new WatchRows([Columns[0]], [[42]], false) };
        var screen = Screen(Watching(count));
        Assert.Contains("42", screen);
        Assert.DoesNotContain("(1 row", screen);
    }

    [Fact]
    public void Enter_opens_the_rows_and_esc_closes_them()
    {
        var m = Open((1, "ann"), (2, null));
        var screen = Screen(m);
        Assert.Contains("Watch · #t", screen);
        Assert.Contains("ann", screen);
        Assert.Contains("NULL", screen);
        Assert.Contains("paused at line 1", screen);
        Assert.Null(Send(m, Key(ConsoleKey.Escape)).Overlay);
    }

    [Fact]
    public void Enter_on_a_value_or_an_error_opens_nothing()
    {
        Assert.Null(Send(Watching(new WatchValue("#t", 4, "int", null)), Key(ConsoleKey.Enter, '\r')).Overlay);
        var failed = Send(Watching(new WatchValue("#t", null, "", "Invalid object name '#t'.")), Key(ConsoleKey.Enter, '\r'));
        Assert.Null(failed.Overlay);
        Assert.True(failed.NoticeIsError);
    }

    [Fact]
    public void Stepping_with_the_popup_open_refreshes_it_and_keeps_the_cursor_sort_and_filter()
    {
        var m = Open((1, "ann"), (2, "bob"), (3, "abe"));
        m = Send(Send(m, Key(ConsoleKey.S, 's')), Key(ConsoleKey.S, 's'));              // id, descending
        m = Send(Type(Send(m, Key(ConsoleKey.Oem2, '/')), "a"), Key(ConsoleKey.Enter, '\r'));
        m = Send(m, Key(ConsoleKey.DownArrow));
        Assert.Equal([3, 1], Popup(m).Set.Visible.Select(r => r[0]));

        m = Step(m, Table((1, "ann"), (2, "bob"), (3, "abe"), (4, "ada")));

        var set = Popup(m).Set;
        Assert.Equal([4, 3, 1], set.Visible.Select(r => r[0]));
        Assert.Equal(1, set.Grid.SelectedIndex);
        Assert.Contains("paused at line 2", Screen(m));
    }

    [Fact]
    public void An_emptied_table_that_fills_again_has_a_cursor()
    {
        var m = Step(Step(Open((1, "a")), Table()), Table((7, "b")));
        Assert.Equal(0, Popup(m).Set.Grid.SelectedIndex);
    }

    [Fact]
    public void New_columns_start_the_grid_over()
    {
        var m = Send(Open((1, "a"), (2, "b")), Key(ConsoleKey.S, 's'));
        var other = new WatchValue("#t", null, "", null) { Rows = new WatchRows([Columns[1]], [["z"]], false) };
        Assert.Equal(-1, Popup(Step(m, other)).Set.View.SortColumn);
    }

    [Fact]
    public void A_table_dropped_by_the_step_says_so_over_the_last_rows()
    {
        var m = Step(Open((1, "ann")), new WatchValue("#t", null, "", "Invalid object name '#t'."));
        var screen = Screen(m);
        Assert.Contains("Invalid object name '#t'.", screen);
        Assert.Contains("ann", screen);
    }

    [Fact]
    public void An_error_that_stops_the_session_closes_the_popup_so_the_messages_show()
    {
        var m = Send(Open((1, "a")), Key(ConsoleKey.F10));
        m = Send(m, new DebugStepDoneMsg(m.Run!.Id, new DebugOutcome(true, ImmutableDictionary<string, object?>.Empty, new SystemValues(Error: 8134),
            Error: new CaughtError(8134, "Divide by zero error encountered."))));
        Assert.Null(m.Overlay);
        Assert.Equal(ResultsTab.Messages, m.Results.Tab);
    }

    [Fact]
    public void A_cell_viewed_from_the_popup_returns_to_it()
    {
        var m = Send(Open((1, "ann")), Key(ConsoleKey.Enter, '\r'));
        Assert.IsType<CellViewerOverlay>(m.Overlay);
        Popup(Send(m, Key(ConsoleKey.Escape)));
    }

    [Fact]
    public void Moving_past_the_popups_rows_scrolls_it()
    {
        var m = Open([.. Enumerable.Range(1, 100).Select(i => (i, (string?)$"name{i}"))]);
        Assert.DoesNotContain("name100", Screen(m));
        m = Send(m, Key(ConsoleKey.End, null, ctrl: true));
        for (var i = 0; i < 99; i++) m = Send(m, Key(ConsoleKey.DownArrow));
        Assert.Contains("name100", Screen(m));
    }

    [Fact]
    public void Y_copies_the_cell_and_says_so()
    {
        var m = Send(Open((1, "ann")), Key(ConsoleKey.Y, 'y'));
        Assert.Equal("Copied cell id, row 1", Popup(m).Note);
    }

    [Fact]
    public void The_filter_line_takes_the_letters_that_are_commands()
    {
        var m = Type(Send(Open((1, "sys"), (2, "bob")), Key(ConsoleKey.Oem2, '/')), "sy");
        Assert.Equal("sy", Popup(m).Set.FilterInput!.Value);
        Assert.Single(Popup(m).Set.Visible);
        var cleared = Popup(Send(m, Key(ConsoleKey.Escape)));
        Assert.Null(cleared.Set.FilterInput);
        Assert.Equal(2, cleared.Set.ViewCount);
    }
}
