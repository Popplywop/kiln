using ConsoleForge.Core;

using Kiln.Connection;
using Kiln.Data.Execution;
using Kiln.Editor;
using Kiln.Results;
using Kiln.Running;
using Kiln.Views;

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

    [Fact]
    public void Main_screen_has_gutter_text_tabs_status_and_help()
    {
        var screen = Draw(Model("select 1\nfrom t"));
        Assert.StartsWith(" 1 select 1", screen[0]);
        Assert.StartsWith(" 2 from t", screen[1]);
        Assert.Contains(screen, l => l.Contains("Results") && l.Contains("Messages"));
        Assert.Contains("srv · master · spid 55", screen[^2]);
        Assert.Contains("demo.sql", screen[^2]);
        Assert.Contains("F5 run", screen[^1]);
    }

    [Fact]
    public void Gutter_grows_with_the_line_count_and_numbers_stay_real_when_scrolled()
    {
        var text = string.Join('\n', Enumerable.Range(1, 120).Select(i => "row" + i));
        var m = Model(text);
        Assert.StartsWith("   1 row1", Draw(m)[0]);

        m = (KilnModel)m.Update(new KeyMsg(ConsoleKey.End, null, Ctrl: true)).Model;
        var screen = Draw(m);
        Assert.Contains(screen, l => l.StartsWith(" 120 row120"));
        Assert.DoesNotContain(screen, l => l.StartsWith("   1 row1"));
    }

    [Fact]
    public void Cursor_is_drawn_after_the_gutter()
    {
        var m = Model("ab\ncd");
        m = (KilnModel)m.Update(new KeyMsg(ConsoleKey.RightArrow, null)).Model;
        var (_, cursor) = TextScreen.DrawWithCursor(m.View(), m.Width, m.Height);

        // Marker column, one digit, one space: text starts at column 3, so Col 1 is at 4.
        Assert.Equal((4, 0), (cursor?.Col, cursor?.Row));

        m = (KilnModel)m.Update(new KeyMsg(ConsoleKey.DownArrow, null)).Model;
        Assert.Equal(1, TextScreen.DrawWithCursor(m.View(), m.Width, m.Height).Cursor?.Row);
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
        Assert.StartsWith("▶1 select 1", screen[0]);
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
        var m = Model("selec 1") with { Width = 140 };
        m = (KilnModel)m.Update(new DiagnosticsMsg(m.Editor.Version, [new Kiln.Data.Scripting.ScriptError(1, 1, 0, "Incorrect syntax near 'selec'.")])).Model;
        var screen = Draw(m);
        Assert.StartsWith("●1 selec 1", screen[0]);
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
        var m = (KilnModel)Model().Update(new OpenFileMsg()).Model;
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
        var m = (KilnModel)Model().Update(new OpenFileMsg()).Model;
        m = (KilnModel)m.Update(new DirectoryListedMsg(m.BaseDirectory, [new Kiln.Files.DirEntry("a.sql", false)], null)).Model;
        m = (KilnModel)m.Update(new KeyMsg(ConsoleKey.Z, 'z')).Model;
        Assert.Contains(Draw(m), l => l.Contains("no matches"));
    }
}
