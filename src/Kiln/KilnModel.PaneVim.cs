using ConsoleForge.Core;

using Kiln.Keys;
using Kiln.Results;

namespace Kiln;

// Vim's movement keys in the results pane and the explorer: each becomes the arrow or paging key the pane already knows.
internal sealed partial record KilnModel
{
    private const int MaxPaneCount = 99_999;

    /// <summary>The count and the <c>g</c> typed so far in a pane that is not the editor.</summary>
    internal (int Count, bool G) PanePending { get; init; }

    /// <summary>A key for the results pane or the explorer, read as Vim's when its keys are on.</summary>
    private Step PaneKey(KeyMsg key)
    {
        var (count, g) = PanePending;
        var model = this with { PanePending = default };
        if (Editor.Vim is null || key.Alt) return model.PlainPaneKey(key);

        if (key.Ctrl)
        {
            var half = Math.Max(1, (Focus == Pane.Explorer ? Explorer.Nav.ViewportHeight : Layout.LogRows) / 2);
            return key.Key switch
            {
                ConsoleKey.D => model.Pressed(ConsoleKey.DownArrow, half),
                ConsoleKey.U => model.Pressed(ConsoleKey.UpArrow, half),
                _ => model.PlainPaneKey(key),
            };
        }

        if (key.Character is not { } c) return model.PlainPaneKey(key);
        var onGrid = Focus == Pane.Results && Results.Tab == ResultsTab.Results;
        var times = Math.Max(1, count);
        switch (c)
        {
            case >= '1' and <= '9' or '0' when c != '0' || count > 0:
                return this with { PanePending = (Math.Min(MaxPaneCount, count * 10 + (c - '0')), false) };
            case 'g' when !g:
                return this with { PanePending = (count, true) };
            case 'j': return model.Pressed(ConsoleKey.DownArrow, times);
            case 'k': return model.Pressed(ConsoleKey.UpArrow, times);
            // In a tree these open and close, which a count has no meaning for.
            case 'h': return model.Pressed(ConsoleKey.LeftArrow, onGrid ? times : 1);
            case 'l': return model.Pressed(ConsoleKey.RightArrow, onGrid ? times : 1);
            case '0' when onGrid: return model.Pressed(ConsoleKey.Home);
            case '$' when onGrid: return model.Pressed(ConsoleKey.End);
            // The grid's Home and End are the ends of the row; with Ctrl they are the first and last row.
            case 'G' when count == 0: return model.Pressed(ConsoleKey.End, ctrl: onGrid);
            case 'g' or 'G':
                var (top, _) = model.Pressed(ConsoleKey.Home, ctrl: onGrid);
                return ((KilnModel)top).Pressed(ConsoleKey.DownArrow, times - 1);
            default: return model.PlainPaneKey(key);
        }
    }

    private Step PlainPaneKey(KeyMsg key) => Focus == Pane.Results ? ResultsKey(key) : ExplorerKey(key);

    private Step Pressed(ConsoleKey key, int times = 1, bool ctrl = false)
    {
        var (model, cmd) = (this, (ICmd?)null);
        for (var i = 0; i < times; i++)
        {
            var (next, also) = model.PlainPaneKey(new KeyMsg(key, null, Ctrl: ctrl));
            (model, cmd) = ((KilnModel)next, also is null ? cmd : Cmd.Batch(cmd, also));
        }
        return (model, cmd);
    }
}