using ConsoleForge.Core;

using Kiln.Editor;
using Kiln.Explorer;
using Kiln.Keys;
using Kiln.Results;
using Kiln.Settings;
using Kiln.Tests.Explorer;

using static Kiln.Tests.Extras.Models;

namespace Kiln.Tests;

/// <summary>Moving the focus to the pane on one side: Alt+Arrow, and Vim's Ctrl+W.</summary>
public sealed class PaneNavigationTests
{
    private static readonly KeyMsg CtrlW = new(ConsoleKey.W, '\x17', Ctrl: true);

    private static KilnModel InMain(Pane focus = Pane.Editor, bool vim = false, string text = "select one, two")
    {
        var m = KilnModelExplorerTests.WithTable(text: text);
        return (m with { Editor = m.Editor.WithVim(vim) }) with { Focus = focus };
    }

    private static KeyMsg Alt(ConsoleKey key) => new(key, null, Alt: true);

    private static KilnModel Window(KilnModel m, char key) => Send(Send(m, CtrlW), Char(key));

    private static KilnModel Hidden(KilnModel m) => m with { StoredSettings = m.StoredSettings with { Explorer = m.StoredSettings.Explorer with { Visible = false } } };

    // Alt+Arrow without Vim, and Ctrl+W with a letter or an arrow with it, are the same moves.
    public static TheoryData<string> Ways => ["alt", "letter", "arrow", "held"];

    private static KilnModel Move(KilnModel m, string way, ConsoleKey arrow)
    {
        if (way == "alt") return Send(m, Alt(arrow));
        var letter = arrow switch { ConsoleKey.LeftArrow => 'h', ConsoleKey.DownArrow => 'j', ConsoleKey.UpArrow => 'k', _ => 'l' };
        return Send(Send(m, CtrlW), way switch
        {
            "letter" => Char(letter),
            "held" => new KeyMsg(ConsoleKey.A + (letter - 'a'), (char)(letter - 'a' + 1), Ctrl: true),
            _ => new KeyMsg(arrow, null),
        });
    }

    [Theory]
    [MemberData(nameof(Ways))]
    public void Each_direction_goes_to_the_pane_on_that_side(string way)
    {
        var m = InMain(vim: way != "alt");
        Assert.Equal(Pane.Results, Move(m, way, ConsoleKey.DownArrow).Focus);
        Assert.Equal(Pane.Explorer, Move(m, way, ConsoleKey.LeftArrow).Focus);
        Assert.Equal(Pane.Editor, Move(m with { Focus = Pane.Results }, way, ConsoleKey.UpArrow).Focus);
        Assert.Equal(Pane.Explorer, Move(m with { Focus = Pane.Results }, way, ConsoleKey.LeftArrow).Focus);
    }

    [Theory]
    [MemberData(nameof(Ways))]
    public void Right_goes_back_to_the_pane_that_had_the_focus_last(string way)
    {
        var m = InMain(vim: way != "alt");
        Assert.Equal(Pane.Editor, Move(Move(m, way, ConsoleKey.LeftArrow), way, ConsoleKey.RightArrow).Focus);
        var fromResults = Move(Move(m, way, ConsoleKey.DownArrow), way, ConsoleKey.LeftArrow);
        Assert.Equal(Pane.Explorer, fromResults.Focus);
        // Whatever is done in the explorer meanwhile.
        fromResults = Send(fromResults, new KeyMsg(ConsoleKey.UpArrow, null));
        Assert.Equal(Pane.Results, Move(fromResults, way, ConsoleKey.RightArrow).Focus);
    }

    [Theory]
    [InlineData(nameof(Pane.Editor), ConsoleKey.UpArrow)]
    [InlineData(nameof(Pane.Editor), ConsoleKey.RightArrow)]
    [InlineData(nameof(Pane.Results), ConsoleKey.DownArrow)]
    [InlineData(nameof(Pane.Results), ConsoleKey.RightArrow)]
    [InlineData(nameof(Pane.Explorer), ConsoleKey.LeftArrow)]
    [InlineData(nameof(Pane.Explorer), ConsoleKey.UpArrow)]
    [InlineData(nameof(Pane.Explorer), ConsoleKey.DownArrow)]
    public void With_nothing_on_that_side_nothing_moves(string pane, ConsoleKey key)
    {
        var focus = Enum.Parse<Pane>(pane);
        var m = InMain(focus, text: "one\ntwo\nthree");
        m = m with { Editor = m.Editor.WithCursorAt(5) };
        foreach (var way in new[] { "alt", "letter", "arrow" })
        {
            var from = m with { Editor = m.Editor.WithVim(way != "alt") };
            var after = Move(from, way, key);
            Assert.Equal(focus, after.Focus);
            Assert.Equal(from.Editor.CursorOffset, after.Editor.CursorOffset);
            Assert.Equal(from.Explorer.Nav.SelectedId, after.Explorer.Nav.SelectedId);
        }
    }

    [Theory]
    [MemberData(nameof(Ways))]
    public void Left_shows_a_hidden_explorer_and_remembers_it(string way)
    {
        var m = Hidden(InMain(vim: way != "alt"));
        Assert.False(m.ExplorerShown);
        var after = Move(m, way, ConsoleKey.LeftArrow);
        Assert.True(after.ExplorerShown);
        Assert.True(after.StoredSettings.Explorer.Visible);
        Assert.Equal(Pane.Explorer, after.Focus);
    }

    [Fact]
    public void Left_says_so_when_the_window_has_no_room_for_the_explorer()
    {
        var after = Send(InMain() with { Width = 50 }, Alt(ConsoleKey.LeftArrow));
        Assert.Equal(Pane.Editor, after.Focus);
        Assert.Contains("too small", after.Notice);
    }

    [Fact]
    public void Going_to_a_pane_hidden_by_maximizing_restores_the_split()
    {
        var m = Send(InMain(), new ToggleMaximizeMsg());
        Assert.Equal(0, m.Layout.ResultsRows);
        var after = Send(m, Alt(ConsoleKey.DownArrow));
        Assert.Null(after.Maximized);
        Assert.Equal(Pane.Results, after.Focus);

        // The explorer is beside the maximized pane, so there is nothing to restore on the way there and back.
        var there = Send(m, Alt(ConsoleKey.LeftArrow));
        Assert.Equal((Pane.Explorer, Pane.Editor), (there.Focus, there.Maximized));
        var back = Send(there, Alt(ConsoleKey.RightArrow));
        Assert.Equal((Pane.Editor, Pane.Editor), (back.Focus, back.Maximized));
    }

    [Fact]
    public void Alt_Arrow_neither_resizes_nor_switches_the_result_set_and_brackets_still_do()
    {
        var m = InMain(Pane.Results);
        Assert.Equal(m.Layout, Send(m, Alt(ConsoleKey.UpArrow)).Layout);
        Assert.Null(KilnKeys.For(m.KeyContext).Handle(Alt(ConsoleKey.LeftArrow)) as MoveResultSetMsg);
        Assert.Equal(new MoveResultSetMsg(-1), KilnKeys.For(m.KeyContext).Handle(Char('[')));
        Assert.Equal(new MoveResultSetMsg(1), KilnKeys.For(m.KeyContext).Handle(Char(']')));
    }

    [Fact]
    public void The_moves_work_from_the_find_bar_and_the_filter_lines()
    {
        Assert.Equal(Pane.Results, Send(Send(InMain(), new FindMsg()), Alt(ConsoleKey.DownArrow)).Focus);
        Assert.Equal(Pane.Editor, Send(Send(InMain(Pane.Explorer), Char('/')), Alt(ConsoleKey.RightArrow)).Focus);
        Assert.Equal(Pane.Editor, Send(Send(WithResults(), Char('/')), Alt(ConsoleKey.UpArrow)).Focus);
    }

    // ── Ctrl+W with Vim keys ─────────────────────────────────────────────────

    [Theory]
    [InlineData(nameof(Pane.Explorer), nameof(Pane.Editor))]
    [InlineData(nameof(Pane.Editor), nameof(Pane.Results))]
    [InlineData(nameof(Pane.Results), nameof(Pane.Explorer))]
    public void W_goes_to_the_next_pane(string start, string next)
    {
        var (from, to) = (Enum.Parse<Pane>(start), Enum.Parse<Pane>(next));
        Assert.Equal(to, Window(InMain(from, vim: true), 'w').Focus);
        Assert.Equal(to, Send(Send(InMain(from, vim: true), CtrlW), CtrlW).Focus);
    }

    [Fact]
    public void O_maximizes_and_restores_and_equals_resets()
    {
        var m = InMain(vim: true);
        var maximized = Window(m, 'o');
        Assert.Equal(Pane.Editor, maximized.Maximized);
        Assert.Null(Window(maximized, 'o').Maximized);
        Assert.Contains("cannot be maximized", Window(m with { Focus = Pane.Explorer }, 'o').Notice);

        var resized = Send(m, new ResizeSplitMsg(2));
        Assert.NotEqual(m.Layout, resized.Layout);
        Assert.Equal(m.Layout, Window(resized, '=').Layout);
        Assert.Equal(m.Layout, Window(maximized, '=').Layout);
    }

    [Theory]
    [InlineData(nameof(Pane.Editor))]
    [InlineData(nameof(Pane.Results))]
    [InlineData(nameof(Pane.Explorer))]
    public void Ctrl_W_alone_closes_nothing_and_Q_after_it_does(string pane)
    {
        var focus = Enum.Parse<Pane>(pane);
        var two = Send(InMain(vim: true), new NewBufferMsg()) with { Focus = focus };
        Assert.Equal(2, two.Buffers.Count);
        var pressed = Send(two, CtrlW);
        Assert.Equal(2, pressed.Buffers.Count);
        Assert.True(pressed.WindowPrefix);
        Assert.Single(Send(pressed, Char('q')).Buffers);
    }

    [Fact]
    public void Without_Vim_Ctrl_W_still_closes()
    {
        var after = Send(Send(InMain(), new NewBufferMsg()), CtrlW);
        Assert.Single(after.Buffers);
        Assert.False(after.WindowPrefix);
    }

    [Fact]
    public void In_Insert_mode_it_deletes_the_word_before_the_cursor()
    {
        var m = Type(InMain(vim: true, text: ""), "iselect two");
        var after = Send(m, CtrlW);
        Assert.Equal("select ", after.Editor.FullText);
        Assert.False(after.WindowPrefix);
        Assert.Equal(VimMode.Insert, after.Editor.Vim!.Mode);
    }

    [Fact]
    public void The_lines_that_are_typed_in_delete_a_word_too()
    {
        var find = Send(Type(Send(InMain(vim: true, text: "x"), new FindMsg()), "one two"), CtrlW);
        Assert.Equal("one ", find.Find!.Query.Value);

        var explorer = Send(Type(InMain(Pane.Explorer, vim: true), "/one two"), CtrlW);
        Assert.Equal("one ", explorer.Explorer.Filter.Value);

        var grid = WithResults();
        grid = Send(Type(grid with { Editor = grid.Editor.WithVim(true) }, "/one two"), CtrlW);
        Assert.Equal("one ", grid.Results.CurrentSet!.FilterInput!.Value);

        var command = Send(Type(InMain(vim: true), ":set novim"), CtrlW);
        Assert.Equal("set ", command.Editor.Vim!.CommandInput.Value);

        Assert.All(new[] { find, explorer, grid, command }, m => { Assert.False(m.WindowPrefix); Assert.Single(m.Buffers); });
    }

    [Theory]
    [InlineData('x')]
    [InlineData('d')]
    [InlineData('/')]
    public void Another_key_ends_the_prefix_and_does_nothing(char key)
    {
        foreach (var focus in Enum.GetValues<Pane>())
        {
            var m = InMain(focus, vim: true);
            var after = Window(m, key);
            Assert.False(after.WindowPrefix);
            Assert.Equal((m.Focus, m.Editor.FullText, m.Explorer.Filtering), (after.Focus, after.Editor.FullText, after.Explorer.Filtering));
            Assert.Null(after.Overlay);
        }
    }

    [Fact]
    public void Esc_ends_the_prefix_and_does_not_cancel_the_query()
    {
        var m = InMain(vim: true) with { Run = new Running.RunState { Id = 1, Handle = new Running.RunHandle(), Script = "x" } };
        var after = Send(Send(m, CtrlW), new KeyMsg(ConsoleKey.Escape, '\x1b'));
        Assert.False(after.WindowPrefix);
        Assert.False(after.Run!.Cancelling);
    }

    [Fact]
    public void It_drops_a_half_typed_command_and_a_count()
    {
        var editor = Type(Window(Type(InMain(vim: true), "2d"), 'x'), "w");
        Assert.Equal("select one, two", editor.Editor.FullText);

        var grid = WithResults();
        grid = Type(grid with { Editor = grid.Editor.WithVim(true) }, "2");
        Assert.Equal(default, Send(grid, CtrlW).PanePending);
    }

    [Fact]
    public void The_prefix_does_not_outlive_a_click_a_dialog_a_paste_or_a_change_of_pane()
    {
        var m = Send(InMain(vim: true), CtrlW);
        Assert.True(m.WindowPrefix);
        IMsg[] between = [new MouseMsg(MouseButton.Left, MouseAction.Press, m.ExplorerWidth + 5, 3), new OpenPaletteMsg(), new PasteMsg("x"), new FocusPaneMsg(Pane.Results), new NewBufferMsg()];
        Assert.All(between, msg => Assert.False(Send(m, msg).WindowPrefix, msg.ToString()));
        // The rows of a running query come in all the time and are nothing to it.
        Assert.True(Send(m, new ClockMsg(DateTimeOffset.UnixEpoch)).WindowPrefix);

        var closed = Send(Send(m, new OpenPaletteMsg()), new KeyMsg(ConsoleKey.Escape, '\x1b'));
        Assert.Null(closed.Overlay);
        Assert.Equal(Pane.Editor, Send(closed, Char('j')).Focus);
    }

    [Fact]
    public void The_status_bar_shows_the_prefix() => Assert.Contains("^W", Views.StatusBarText(Send(InMain(vim: true), CtrlW)));

    private static class Views
    {
        public static string StatusBarText(KilnModel m) => Kiln.Views.StatusBar.Left(m);
    }

    // ── What is said about the keys ──────────────────────────────────────────

    [Fact]
    public void With_Vim_on_close_buffer_has_no_key_in_any_pane()
    {
        var close = KeyCommands.Find("buffer.close")!;
        Assert.Empty(KeyTable.Default.InUse(close, vim: true));
        Assert.NotEmpty(KeyTable.Default.InUse(close));
        Assert.All(KeyContexts.With(vim: true).Where(c => c.Surface == KeySurface.Window), c => Assert.Null(KeyTable.Default.Find(CtrlW, c)));
    }

    [Theory]
    [InlineData("file.save", "ctrl+w", "in every pane")]
    [InlineData("file.save", "ctrl+f", "in the editor (it works in Insert mode)")]
    [InlineData("file.save", "ctrl+u", "in the editor and most of the other panes")]
    public void Giving_away_one_of_Vims_keys_says_where_Vim_has_it(string command, string key, string where)
    {
        using var json = System.Text.Json.JsonDocument.Parse($$"""{ "{{command}}": "{{key}}" }""");
        var problems = KeySettings.Problems(new KilnSettings { Vim = true, Keys = KeyOverrides.Of(json.RootElement) });
        Assert.Contains(problems, p => p.Message.EndsWith("is one of Vim's keys, which come first " + where + ".", StringComparison.Ordinal));
    }
}
