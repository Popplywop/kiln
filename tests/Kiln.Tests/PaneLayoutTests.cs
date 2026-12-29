using ConsoleForge.Core;

using Kiln.Connection;
using Kiln.Data.Execution;
using Kiln.Editor;
using Kiln.Tests.Views;
using Kiln.Keys;

namespace Kiln.Tests;

public class PaneLayoutTests
{
    private static KilnModel InMain(int height = 30) =>
        (KilnModel.Start(new ConnectState(), EditorState.Open(null, string.Join('\n', Enumerable.Range(0, 100).Select(i => "line " + i)))) with
        {
            Screen = Screen.Main,
            Info = new SessionInfo("srv", "master", 55),
            Width = 80,
            Height = height,
        }).Relayout();

    private static KilnModel Send(KilnModel m, IMsg msg) => (KilnModel)m.Update(msg).Model;

    private static KeyMsg CtrlArrow(ConsoleKey key) => new(key, null, false, false, true);
    private static KeyMsg AltShiftArrow(ConsoleKey key) => new(key, null, true, true, false);

    [Fact]
    public void The_default_split_is_unchanged()
    {
        Assert.Equal(new PaneLayout(15, 13), PaneLayout.Compute(30, null));
        Assert.Equal(new PaneLayout(28, 0), PaneLayout.Compute(30, Pane.Editor));
        Assert.Equal(new PaneLayout(0, 28), PaneLayout.Compute(30, Pane.Results));
        // Tiny windows keep a row each, as before.
        Assert.Equal(new PaneLayout(1, 1), PaneLayout.Compute(4, null));
        Assert.Equal(new PaneLayout(2, 2), PaneLayout.Compute(6, null));
    }

    [Theory]
    [InlineData(0, 3)]
    [InlineData(2, 3)]
    [InlineData(10, 10)]
    [InlineData(25, 25)]
    [InlineData(26, 25)]
    [InlineData(99, 25)]
    public void A_chosen_editor_height_is_clamped_so_each_pane_keeps_three_rows(int wanted, int expected)
    {
        var layout = PaneLayout.Compute(30, null, wanted); // 28 free rows
        Assert.Equal(expected, layout.EditorRows);
        Assert.Equal(28 - expected, layout.ResultsRows);
    }

    [Fact]
    public void A_window_too_short_for_two_minimum_panes_still_splits()
    {
        Assert.Equal(new PaneLayout(1, 3), PaneLayout.Compute(6, null, 1));
        Assert.Equal(new PaneLayout(3, 1), PaneLayout.Compute(6, null, 99));
    }

    [Fact]
    public void Ctrl_Down_gives_the_editor_two_rows_and_Ctrl_Up_gives_them_back()
    {
        var m = InMain();
        var start = m.Layout.EditorRows;
        var taller = Send(m, CtrlArrow(ConsoleKey.DownArrow));
        Assert.Equal(start + 2, taller.Layout.EditorRows);
        Assert.Equal(m.Layout.ResultsRows - 2, taller.Layout.ResultsRows);
        Assert.Equal(taller.Layout.EditorInnerRows, Frame.Settle(taller).Editor.Viewport);
        Assert.Equal(taller.Layout.LogRows, taller.Results.LogScroll.ViewportHeight);
        Assert.Equal(start, Send(taller, CtrlArrow(ConsoleKey.UpArrow)).Layout.EditorRows);
    }

    [Fact]
    public void Alt_Shift_Up_and_Down_do_the_same()
    {
        var m = InMain();
        Assert.Equal(m.Layout.EditorRows + 2, Send(m, AltShiftArrow(ConsoleKey.DownArrow)).Layout.EditorRows);
        Assert.Equal(m.Layout.EditorRows - 2, Send(m, AltShiftArrow(ConsoleKey.UpArrow)).Layout.EditorRows);
    }

    [Fact]
    public void Resizing_stops_where_a_pane_would_have_fewer_than_three_rows_inside_its_border()
    {
        var m = InMain();
        for (var i = 0; i < 40; i++) m = Send(m, CtrlArrow(ConsoleKey.DownArrow));
        const int min = PaneLayout.MinPaneRows + PaneLayout.BorderRows;
        Assert.Equal(min, m.Layout.ResultsRows);
        Assert.Equal(m.SplitEditorRows, m.Layout.EditorRows);
        // More presses change nothing.
        Assert.Equal(m.Layout.EditorRows, Send(m, CtrlArrow(ConsoleKey.DownArrow)).Layout.EditorRows);

        for (var i = 0; i < 40; i++) m = Send(m, CtrlArrow(ConsoleKey.UpArrow));
        Assert.Equal(min, m.Layout.EditorRows);
        Assert.Equal(min, Send(m, CtrlArrow(ConsoleKey.UpArrow)).Layout.EditorRows);
    }

    [Fact]
    public void The_choice_is_remembered_and_refitted_when_the_window_changes()
    {
        var m = Send(Send(InMain(), CtrlArrow(ConsoleKey.DownArrow)), CtrlArrow(ConsoleKey.DownArrow)); // 15 -> 19
        Assert.Equal(19, m.Layout.EditorRows);

        var smaller = Send(m, new WindowResizeMsg(80, 14)); // 12 free rows: at most 9 for the editor
        Assert.Equal(9, smaller.Layout.EditorRows);
        Assert.Equal(3, smaller.Layout.ResultsRows);
        // 14 rows is too short for borders, so the small window gives its rows to text.
        Assert.False(smaller.Layout.Boxed);
        Assert.Equal(smaller.Layout.EditorInnerRows, Frame.Settle(smaller).Editor.Viewport);

        var back = Send(smaller, new WindowResizeMsg(80, 30));
        Assert.Equal(19, back.Layout.EditorRows); // the request is kept, not the clamped value
    }

    [Fact]
    public void Ctrl_F9_maximizes_and_restores_the_chosen_split()
    {
        var m = Send(InMain(), CtrlArrow(ConsoleKey.DownArrow));
        var chosen = m.Layout;
        var maxed = Send(m, new KeyMsg(ConsoleKey.F9, null, Ctrl: true));
        Assert.Equal(0, maxed.Layout.ResultsRows);
        Assert.Equal(chosen, Send(maxed, new KeyMsg(ConsoleKey.F9, null, Ctrl: true)).Layout);
    }

    [Fact]
    public void Resizing_a_maximized_pane_restores_the_split_first()
    {
        var m = Send(InMain(), new KeyMsg(ConsoleKey.F9, null, Ctrl: true));
        var resized = Send(m, CtrlArrow(ConsoleKey.UpArrow));
        Assert.Null(resized.Maximized);
        Assert.Equal(PaneLayout.Compute(30, null).EditorRows - 2, resized.Layout.EditorRows);
    }

    [Fact]
    public void Resizing_works_from_the_results_pane_too_and_reset_goes_back_to_the_default()
    {
        var m = Send(Send(InMain(), new SwitchFocusMsg()), CtrlArrow(ConsoleKey.UpArrow));
        Assert.Equal(Pane.Results, m.Focus);
        Assert.Equal(13, m.Layout.EditorRows);
        var reset = Send(m, new ResetSplitMsg());
        Assert.Null(reset.SplitEditorRows);
        Assert.Equal(15, reset.Layout.EditorRows);
    }

    [Fact]
    public void The_find_bar_stays_inside_the_editor_pane_when_the_split_moves()
    {
        var m = Send(Send(InMain(), new KeyMsg(ConsoleKey.F, 'f', Ctrl: true)), CtrlArrow(ConsoleKey.DownArrow));
        Assert.Equal(m.Layout.EditorInnerRows - 1, Frame.Settle(m).Editor.Viewport);
    }

    [Fact]
    public void The_keys_are_in_the_palette()
    {
        var entries = Assert.IsType<PaletteOverlay>(Send(InMain(), new OpenPaletteMsg()).Overlay).State.Entries;
        Assert.Contains(entries, e => e.Description == "taller editor");
        Assert.Contains(entries, e => e.Description == "taller results");
        Assert.Contains(entries, e => e.Description == "reset pane sizes");
    }
}
