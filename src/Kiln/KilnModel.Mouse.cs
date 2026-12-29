using ConsoleForge.Core;
using ConsoleForge.Layout;

using Kiln.Editor;
using Kiln.Keys;
using Kiln.Results;
using Kiln.Views;

namespace Kiln;

/// <summary>Where the framework last put the two panes whose cells a click has to be mapped into, in terminal cells.</summary>
/// <param name="Editor">The editor's text area.</param>
/// <param name="Grid">The result grid, header row included.</param>
internal readonly record struct MouseRegions(Region? Editor = null, Region? Grid = null);

// The mouse: click to put the cursor, select a cell, pick a tab or a buffer; the wheel to scroll. Mouse reports
// come in as MouseMsg with terminal coordinates (button events only: no drag, no motion).
internal sealed partial record KilnModel
{
    /// <summary>The regions layout last reported for the editor and the grid (<c>RegionChangedMsg</c>).</summary>
    public MouseRegions Regions { get; init; }

    /// <summary>Lines a wheel notch scrolls.</summary>
    public const int WheelLines = 3;

    private readonly record struct Rect(int Col, int Row, int Width, int Height)
    {
        public bool Contains(int col, int row) => col >= Col && col < Col + Width && row >= Row && row < Row + Height;
    }

    private Rect EditorRect => new(ExplorerShown ? ExplorerWidth : 0, 0, Width - (ExplorerShown ? ExplorerWidth : 0), Layout.EditorRows);

    private Rect ResultsRect => new(ExplorerShown ? ExplorerWidth : 0, Layout.EditorRows, Width - (ExplorerShown ? ExplorerWidth : 0), Layout.ResultsRows);

    private Rect ExplorerRect => new(0, 0, ExplorerShown ? ExplorerWidth : 0, Layout.EditorRows + Layout.ResultsRows);

    // Region.Contains is internal to the framework.
    private static bool Inside(Region r, int col, int row) => col >= r.Col && col < r.Col + r.Width && row >= r.Row && row < r.Row + r.Height;

    private Step OnMouse(MouseMsg mouse)
    {
        // A dialog has the screen; what is behind it is not there to be clicked.
        if (Overlay is not null) return this;
        return mouse switch
        {
            { Button: MouseButton.Left, Action: MouseAction.Press } => Clicked(mouse),
            { Button: MouseButton.ScrollUp } => Wheel(mouse, -1),
            { Button: MouseButton.ScrollDown } => Wheel(mouse, 1),
            _ => this,
        };
    }

    // ── Clicks ───────────────────────────────────────────────────────────────

    private Step Clicked(MouseMsg click)
    {
        var (col, row) = (click.Col, click.Row);
        if (EditorRect.Contains(col, row)) return ClickedEditor(click, EditorRect);
        if (ResultsRect.Contains(col, row)) return ClickedResults(click, ResultsRect);
        return this;
    }

    private Step ClickedEditor(MouseMsg click, Rect pane)
    {
        var model = this with { Focus = Pane.Editor, Maximized = Maximized == Pane.Results ? null : Maximized };

        // The tabs in the top edge of the box, once there is more than one buffer.
        if (Layout.Boxed && Buffers.Count > 1 && click.Row == pane.Row)
        {
            // Border corner, a border cell, the title's padding: the strip starts three cells in.
            var tab = BufferStrip.TabAt(Tabs, BufferStrip.Budget(this).Budget, click.Col - (pane.Col + 3));
            return tab >= 0 ? SwitchTo(tab) : this;
        }

        if (Regions.Editor is not { } area || !Inside(area, click.Col, click.Row)) return model;
        // The Vim `:` and `/` lines have the keyboard; a click would leave them half typed.
        if (Editor.SyncedVim is { Prompt: not null }) return model;

        var focused = Focus == Pane.Editor && Find is null;
        var (line, column) = EditorHit.At(Editor.Text.Lines, Editor.ScrollRow, Editor.Text.CursorRow, Editor.Text.CursorCol, focused, area.Width, click.Col - area.Col, click.Row - area.Row);
        column = VimClamped(line, column);
        var moved = Editor.With(Editor.Text with { CursorRow = line, CursorCol = column, SelectionAnchor = null }, out _);
        return model with { Editor = moved };
    }

    // Normal mode has no cursor past the last character.
    private int VimClamped(int line, int column) =>
        Editor.Vim is { Mode: VimMode.Normal or VimMode.Visual or VimMode.VisualLine }
            ? Math.Min(column, Math.Max(0, Editor.Text.Lines[line].Length - 1))
            : column;

    private Step ClickedResults(MouseMsg click, Rect pane)
    {
        var model = this with { Focus = Pane.Results, Maximized = Maximized == Pane.Editor ? null : Maximized };

        var boxed = Layout.Boxed;
        var barRow = pane.Row + (boxed ? 1 : 0);
        if (click.Row == barRow)
        {
            var tab = ResultTabs.TabAt(ResultTabs.Labels(Results), click.Col - (pane.Col + (boxed ? 1 : 0)));
            return ResultTabs.At(Results, tab) is { } clicked ? model with { Results = Results.WithTab(clicked) } : model;
        }

        // A click on a Messages line puts the cursor there, and goes to the line of the error it is part of.
        if (Results.Tab == ResultsTab.Messages)
        {
            var row = Results.LogScroll.ScrollOffset + click.Row - (barRow + PaneLayout.TabBarRows);
            if (click.Row < barRow + PaneLayout.TabBarRows || row >= Results.Log.Count) return model;
            var selected = model with { Results = Results with { LogScroll = Results.LogScroll.MoveTo(row) } };
            return selected.Results.SelectedErrorLine is null ? selected : selected.GoToLogLine(row);
        }

        if (Results.Tab == ResultsTab.Results && Results.CurrentSet is { } set && Regions.Grid is { } grid && Inside(grid, click.Col, click.Row))
            return model with { Results = Results.WithCurrent(set with { Grid = ClickedCell(set, grid, click) }) };
        return model;
    }

    // The cell under the click: the row from the scroll offset and the row inside the grid (the header is the
    // grid's first row, which keeps the selected row), the column by walking the widths from the first drawn one.
    private static ConsoleForge.Core.TableState ClickedCell(ResultSetState set, Region grid, MouseMsg click)
    {
        var g = set.Grid;
        var row = click.Row - grid.Row == 0 ? g.SelectedIndex : g.ScrollOffset + (click.Row - grid.Row - 1);
        if (row < 0 || row >= g.RowCount) row = g.SelectedIndex;

        var column = g.SelectedColumn;
        if (g.ColumnWidths is { } widths)
        {
            var x = click.Col - grid.Col;
            for (var c = g.ColumnOffset; c < widths.Count; c++)
            {
                if (x < widths[c]) { column = c; break; }
                x -= widths[c] + g.ColumnGap;
                // A click on the separator belongs to the column before it.
                if (x < 0) { column = c; break; }
            }
        }
        // The row number column is not a thing to select, but Home goes there, so a click can too: only when asked for by clicking it.
        return g.MoveTo(row, column);
    }

    // ── The wheel ────────────────────────────────────────────────────────────

    private Step Wheel(MouseMsg wheel, int direction)
    {
        if (EditorRect.Contains(wheel.Col, wheel.Row)) return ScrolledEditor(direction * WheelLines);
        if (ResultsRect.Contains(wheel.Col, wheel.Row)) return ScrolledResults(direction);
        if (ExplorerRect.Contains(wheel.Col, wheel.Row) && ExplorerShown)
        {
            // The tree moves its selection a row at a time; the wheel is the arrow keys.
            var key = new KeyMsg(direction < 0 ? ConsoleKey.UpArrow : ConsoleKey.DownArrow, null);
            var model = this;
            for (var i = 0; i < WheelLines; i++) model = (KilnModel)model.ExplorerKey(key).Model;
            return model;
        }
        return this;
    }

    // The view moves, and the cursor with it when it would be left outside: the editor keeps its cursor on screen.
    private Step ScrolledEditor(int lines)
    {
        var text = Editor.Text;
        var view = Math.Max(1, Editor.Viewport);
        var top = Math.Clamp(Editor.ScrollRow + lines, 0, Math.Max(0, text.Lines.Count - view));
        if (top == Editor.ScrollRow) return this;

        var row = Math.Clamp(text.CursorRow, top, Math.Min(text.Lines.Count - 1, top + view - 1));
        var col = Math.Min(text.CursorCol, text.Lines[row].Length);
        var moved = row == text.CursorRow ? Editor : Editor.With(text with { CursorRow = row, CursorCol = VimClamped(row, col) }, out _);
        return this with { Editor = moved with { ScrollRow = top } };
    }

    private Step ScrolledResults(int direction)
    {
        switch (Results.Tab)
        {
            case ResultsTab.Plan:
                {
                    var plan = Results.Plan;
                    for (var i = 0; i < WheelLines; i++) plan = plan.HandleKey(new KeyMsg(direction < 0 ? ConsoleKey.UpArrow : ConsoleKey.DownArrow, null));
                    return this with { Results = Results with { Plan = plan } };
                }
            case ResultsTab.References:
                {
                    var references = Results.References;
                    for (var i = 0; i < WheelLines; i++) references = references.HandleKey(new KeyMsg(direction < 0 ? ConsoleKey.UpArrow : ConsoleKey.DownArrow, null));
                    return WithReferences(references);
                }
            case ResultsTab.Stats:
                return this with { Results = Results with { Stats = Results.Stats.Scrolled(direction * WheelLines) } };
            case ResultsTab.Messages:
                return this with { Results = Results with { LogScroll = direction < 0 ? Results.LogScroll.MoveUp(WheelLines) : Results.LogScroll.MoveDown(WheelLines) } };
        }
        if (Results.CurrentSet is not { Rows.Count: > 0 } set) return this;
        var g = set.Grid;
        return this with { Results = Results.WithCurrent(set with { Grid = g.MoveTo(g.SelectedIndex + direction * WheelLines, g.SelectedColumn) }) };
    }
}
