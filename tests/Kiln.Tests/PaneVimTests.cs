using ConsoleForge.Core;

using Kiln.Keys;
using Kiln.Tests.Explorer;

using static Kiln.Tests.Extras.Models;

namespace Kiln.Tests;

public sealed class PaneVimTests
{
    private static readonly object?[][] Rows = [.. Enumerable.Range(0, 100).Select(i => new object?[] { i, "n" + i, null })];

    private static KilnModel Grid(bool vim = true)
    {
        var m = WithResults(rows: Rows);
        m = m with { Editor = m.Editor.WithVim(vim), Focus = Pane.Results };
        return m with { Results = m.Results.WithCurrent(m.Results.CurrentSet! with { Grid = m.Results.CurrentSet!.Grid.MoveTo(0, 0) }) };
    }

    private static KilnModel Typed(KilnModel m, string keys) => keys.Aggregate(m, (acc, c) => Send(acc, Char(c)));

    private static (int Row, int Column) At(KilnModel m) => m.Results.CurrentSet!.Grid.SelectedCell;

    [Theory]
    [InlineData("j", 1, 0)]
    [InlineData("jjk", 1, 0)]
    [InlineData("12j", 12, 0)]
    [InlineData("10j", 10, 0)]
    [InlineData("2l", 0, 2)]
    [InlineData("llh", 0, 1)]
    [InlineData("jl0", 1, 0)]
    [InlineData("j$", 1, 3)]
    [InlineData("G", 99, 0)]
    [InlineData("Glgg", 0, 1)]
    [InlineData("7G", 6, 0)]
    [InlineData("G7gg", 6, 0)]
    [InlineData("5gj", 5, 0)]
    public void Vim_keys_move_in_the_grid(string keys, int row, int column) => Assert.Equal((row, column), At(Typed(Grid(), keys)));

    [Fact]
    public void Without_Vim_they_do_nothing() => Assert.Equal((0, 0), At(Typed(Grid(vim: false), "5jlG")));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Ctrl_D_and_U_move_half_a_page_whether_or_not_the_terminal_sends_the_letter(bool letter)
    {
        KeyMsg Ctrl(ConsoleKey key, char c) => new(key, letter ? c : null, Ctrl: true);
        var m = Send(Grid(), Ctrl(ConsoleKey.D, 'd'));
        Assert.True(At(m).Row > 1);
        m = Send(m, Ctrl(ConsoleKey.U, 'u'));
        Assert.Equal(0, At(m).Row);
        Assert.Null(m.Overlay);
    }

    [Fact]
    public void A_count_is_forgotten_when_the_focus_changes()
    {
        var m = Send(Typed(Grid(), "5"), new KeyMsg(ConsoleKey.Tab, null)) with { Focus = Pane.Results };
        Assert.Equal(1, At(Typed(m, "j")).Row);
    }

    [Fact]
    public void They_move_open_and_close_in_the_explorer()
    {
        var m = KilnModelExplorerTests.WithTable();
        m = m with { Editor = m.Editor.WithVim(true) };
        var table = m.Explorer.Selected!.Id;

        m = Typed(m, "h");
        Assert.Equal(Kiln.Explorer.ExplorerKind.Tables, ExplorerKindOf(m));
        m = Typed(m, "l");
        Assert.Equal(table, m.Explorer.Selected!.Id);
        m = Typed(m, "gg");
        Assert.Equal(Kiln.Explorer.ExplorerKind.Server, ExplorerKindOf(m));
        Assert.NotEqual(Kiln.Explorer.ExplorerKind.Server, ExplorerKindOf(Typed(m, "G")));
    }

    private static Kiln.Explorer.ExplorerKind ExplorerKindOf(KilnModel m) => m.Explorer.Selected!.Kind;
}