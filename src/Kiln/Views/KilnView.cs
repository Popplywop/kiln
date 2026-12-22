using System.Globalization;

using ConsoleForge.Core;
using ConsoleForge.Layout;
using ConsoleForge.Styling;
using ConsoleForge.Widgets;

using Kiln.Connection;
using Kiln.Editor;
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
        panes.Add(m.Overlay is null && m.Editor.SyncedVim is { Prompt: { } prompt } vim
            ? StatusBar.CommandLine(prompt, vim)
            : new HelpBar(KilnKeys.Help(m.KeyContext)) { KeyStyle = Theming.Accent });

        IWidget main = new Container(Axis.Vertical, [.. panes]);
        return m.Overlay is null ? main : new ZStack([main, OverlayView.Render(m)]);
    }

    /// <summary>The editor's <c>FocusKey</c>: it makes layout report the editor's region, the viewport.</summary>
    public const string EditorKey = "editor";

    private static readonly StyledText ErrorMarker = new([new StyledSpan("●", Theming.Error)]);
    private static readonly StyledText RunningMarker = new([new StyledSpan("▶", Theming.Success)]);

    private static IWidget EditorPane(KilnModel m, int rows)
    {
        var e = m.Editor;
        var bar = m.FindBarRows;
        var vim = e.SyncedVim;
        var text = new TextArea(vim?.DisplayText ?? e.Text, e.ScrollRow)
        {
            // The bar has the keyboard while it is open; the editor's own cursor would fight its.
            // So does Vim's `:` line, which draws its own cursor in the status bar.
            FocusKey = EditorKey,
            HasFocus = m.Focus == Pane.Editor && m.Overlay is null && m.Find is null && vim?.Prompt is null,
            CursorShape = vim?.CursorShape ?? ConsoleForge.Layout.CursorShape.Default,
            // DisplayText keeps the real cursor and puts only the far end of a Visual selection in the
            // anchor; the highlight runs on past the cursor to this end, so it covers the cursor's character.
            SelectionEnd = vim?.HighlightEnd,
            StyledLines = Styled(m),
            LineNumbers = true,
            GutterMarkers = Markers(e, rows - bar),
            GutterStyle = Theming.Muted,
            Height = SizeConstraint.Fixed(rows - bar),
        };
        if (bar == 0 || m.Find is not { } find) return text;
        var focused = m.Focus == Pane.Editor && m.Overlay is null;
        return new Container(Axis.Vertical, [text, .. FindBar.Render(find, e, focused, bar)]) { Height = SizeConstraint.Fixed(rows) };
    }

    /// <summary>The lines as the editor draws them: syntax colours, with the find matches laid over when the bar has any for this text.</summary>
    internal static IReadOnlyList<StyledText>? Styled(KilnModel m) =>
        m.Find is { Matches.Count: > 0 } f && f.MatchedVersion == m.Editor.Version
            ? new MatchHighlight(m.Editor.Text.Lines, m.Editor.Highlight, f.Matches, f.CurrentIn(m.Editor.Text), Theming.Match, Theming.CurrentMatch)
            : m.Editor.Highlight;

    // Only the lines in view are looked at: a run covering a 10 000-line script would otherwise cost
    // a dictionary that size every frame. A non-null map reserves the marker column even when empty,
    // so the text does not shift as errors come and go. An error wins over the running marker.
    private static Dictionary<int, StyledText> Markers(Editor.EditorState e, int rows)
    {
        var markers = new Dictionary<int, StyledText>();
        var last = Math.Min(e.Text.Lines.Count, e.ScrollRow + rows);
        for (var row = e.ScrollRow; row < last; row++)
        {
            var line = row + 1;
            if (e.ErrorLines.Contains(line)) markers[row] = ErrorMarker;
            else if (e.RunLines is { } r && line >= r.From && line <= r.To) markers[row] = RunningMarker;
        }
        return markers;
    }

    private static IWidget ResultsPane(KilnModel m, int rows)
    {
        var r = m.Results;
        var results = r.Sets.Count > 0 ? $"Results ({r.Sets.Count})" : "Results";
        var messages = r.ErrorCount > 0 ? $"Messages ({r.ErrorCount} error{(r.ErrorCount == 1 ? "" : "s")})" : "Messages";
        var focused = m.Focus == Pane.Results && m.Overlay is null;
        // The body is the tab bar's sibling, not its Tabs.Body: Tabs does not implement
        // ISingleBodyWidget, so layout would never allocate the grid's Table a region and its
        // RegionChangedMsg (the grid's viewport) would never be sent.
        return new Container(Axis.Vertical,
        [
            new Tabs
            {
                Labels = [results, messages],
                ActiveIndex = r.Tab == ResultsTab.Results ? 0 : 1,
                Height = SizeConstraint.Fixed(PaneLayout.TabBarRows),
            },
            r.Tab == ResultsTab.Results ? GridBody(r, focused) : MessagesBody(r),
        ]) { Height = SizeConstraint.Fixed(rows) };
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
