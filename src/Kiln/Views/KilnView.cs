using System.Globalization;

using ConsoleForge.Core;
using ConsoleForge.Layout;
using ConsoleForge.Styling;
using ConsoleForge.Widgets;

using Kiln.Connection;
using Kiln.Keys;
using Kiln.Results;

namespace Kiln.Views;

/// <summary>Draws the model. Pure: the same model always gives the same widget tree.</summary>
internal static class KilnView
{
    /// <summary>The root widget.</summary>
    public static IWidget Render(KilnModel m)
    {
        if (m.Screen == Screen.Connect) return ConnectView.Render(m);

        var layout = m.Layout;
        var panes = new List<IWidget>();
        if (layout.EditorRows > 0) panes.Add(EditorPane(m, layout.EditorRows));
        if (layout.ResultsRows > 0) panes.Add(ResultsPane(m, layout.ResultsRows));
        panes.Add(StatusBar.Render(m));
        panes.Add(new HelpBar(KilnKeys.Help(m.KeyContext)) { KeyStyle = Theming.Accent });

        IWidget main = new Container(Axis.Vertical, [.. panes]);
        return m.Overlay is null ? main : new ZStack([main, OverlayView.Render(m)]);
    }

    private static IWidget EditorPane(KilnModel m, int rows)
    {
        var e = m.Editor;
        var area = new TextArea(e.Text, e.ScrollRow)
        {
            HasFocus = m.Focus == Pane.Editor && m.Overlay is null,
            StyledLines = e.Highlight,
            Height = SizeConstraint.Fixed(rows),
        };
        var gutter = Gutter(e, rows);
        return new Container(Axis.Horizontal, [gutter.Widget, area]) { Height = SizeConstraint.Fixed(rows) };
    }

    private static (IWidget Widget, int Width) Gutter(Editor.EditorState e, int rows)
    {
        var lines = e.Text.Lines.Count;
        var digits = lines.ToString(CultureInfo.InvariantCulture).Length;
        var width = digits + 3; // marker, digits, space before the text, and one for the cursor
        var spans = new List<StyledSpan>();
        for (var i = 0; i < rows; i++)
        {
            var line = e.ScrollRow + i + 1;
            if (line > lines) { spans.Add(new StyledSpan(i < rows - 1 ? "\n" : "")); continue; }
            var error = e.ErrorLines.Contains(line);
            var running = e.RunLines is { } r && line >= r.From && line <= r.To;
            var marker = error ? "●" : running ? "▶" : " ";
            var style = error ? Theming.Error : running ? Theming.Success : line == e.Text.CursorRow + 1 ? Theming.Accent : Theming.Muted;
            var number = line.ToString(CultureInfo.InvariantCulture).PadLeft(digits);
            spans.Add(new StyledSpan(marker + number + " " + (i < rows - 1 ? "\n" : ""), style));
        }
        return (new TextBlock(new StyledText(spans)) { Wrap = false, Width = SizeConstraint.Fixed(width), Height = SizeConstraint.Fixed(rows) }, width);
    }

    private static IWidget ResultsPane(KilnModel m, int rows)
    {
        var r = m.Results;
        var results = r.Sets.Count > 0 ? $"Results ({r.Sets.Count})" : "Results";
        var messages = r.ErrorCount > 0 ? $"Messages ({r.ErrorCount} error{(r.ErrorCount == 1 ? "" : "s")})" : "Messages";
        var focused = m.Focus == Pane.Results && m.Overlay is null;
        return new Tabs
        {
            Labels = [results, messages],
            ActiveIndex = r.Tab == ResultsTab.Results ? 0 : 1,
            Height = SizeConstraint.Fixed(rows),
            Body = r.Tab == ResultsTab.Results ? GridBody(r, focused) : MessagesBody(r),
        };
    }

    private static IWidget GridBody(ResultsState r, bool focused)
    {
        if (r.CurrentSet is not { } set)
            return new TextBlock("No result sets. Run a query with F5, or F8 for the statement under the cursor.", Theming.Muted);

        var rowsText = set.Rows.Count.ToString("N0", CultureInfo.InvariantCulture) + (set.Rows.Count == 1 ? " row" : " rows");
        var strip = $" Set {r.Current + 1} of {r.Sets.Count} · {rowsText}{(set.Completed ? "" : " …")} · {set.Columns.Count} columns"
            + (set.Rows.Count > 0 ? $" · row {set.Grid.SelectedIndex + 1}, column {Math.Max(1, set.Grid.SelectedColumn)}" : "");
        return new Container(Axis.Vertical,
        [
            new TextBlock(strip, Theming.Muted) { Wrap = false },
            ResultGrid.Build(set, focused),
        ]);
    }

    private static IWidget MessagesBody(ResultsState r)
    {
        if (r.Log.Count == 0) return new TextBlock("No messages.", Theming.Muted);
        var first = Math.Min(r.LogScroll.ScrollOffset, Math.Max(0, r.Log.Count - 1));
        var count = Math.Min(Math.Max(1, r.LogScroll.ViewportHeight), r.Log.Count - first);
        var spans = new List<StyledSpan>(count);
        for (var i = 0; i < count; i++)
        {
            var line = r.Log[first + i];
            var style = line.Kind switch
            {
                LogKind.Error => Theming.Error,
                LogKind.Rows or LogKind.Meta => Theming.Muted,
                _ => Style.Default,
            };
            spans.Add(new StyledSpan(line.Text + (i < count - 1 ? "\n" : ""), style));
        }
        return new TextBlock(new StyledText(spans)) { Wrap = false };
    }
}
