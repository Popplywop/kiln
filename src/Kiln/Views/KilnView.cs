using System.Globalization;

using ConsoleForge.Core;
using ConsoleForge.Layout;
using ConsoleForge.Styling;
using ConsoleForge.Widgets;

using Kiln.Connection;
using Kiln.Editor;
using Kiln.Explorer;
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
        var stacked = new List<IWidget>();
        if (layout.EditorRows > 0) stacked.Add(EditorPane(m, layout.EditorRows));
        if (layout.ResultsRows > 0) stacked.Add(ResultsPane(m, layout.ResultsRows));
        if (m.ExplorerShown)
        {
            // The explorer takes the full height beside the stack of editor and results; the status and
            // help bars stay full width below both.
            var rows = layout.EditorRows + layout.ResultsRows;
            panes.Add(new Container(Axis.Horizontal,
            [
                ExplorerPane(m, rows),
                new Container(Axis.Vertical, [.. stacked]) { Width = SizeConstraint.Flex(1) },
            ])
            { Height = SizeConstraint.Fixed(rows) });
        }
        else
        {
            panes.AddRange(stacked);
        }
        panes.Add(StatusBar.Render(m));
        panes.Add(m.Overlay is null && m.Editor.SyncedVim is { Prompt: { } prompt } vim
            ? StatusBar.CommandLine(prompt, vim)
            : m.Overlay is null && m.ExplorerShown && m.Focus == Pane.Explorer && m.Explorer.Filtering
                ? FilterLine(m.Explorer)
                : m.Overlay is null && m.Focus == Pane.Results && m.Results is { Tab: ResultsTab.Results, CurrentSet.FilterInput: { } rowFilter }
                    ? GridFilterLine(rowFilter)
                    : new HelpBar(KilnKeys.Help(m.KeyContext, m.KeysInUse)) { KeyStyle = Theming.Accent });

        IWidget main = new Container(Axis.Vertical, [.. panes]);
        // The completion list is the top layer; a dialog (which has the keys) takes it away, so they never meet.
        main = CompletionView.Over(m, AssistView.Over(m, main));
        return m.Overlay is null ? main : new ZStack([main, OverlayView.Render(m)]);
    }

    /// <summary>The editor's <c>FocusKey</c>: it makes layout report the editor's region, the viewport.</summary>
    public const string EditorKey = "editor";

    /// <summary>The explorer tree's <c>FocusKey</c>: layout reports its region, the rows a page key moves.</summary>
    public const string ExplorerKey = "explorer";

    private static readonly StyledText ErrorMarker = new([new StyledSpan("●", Theming.Error)]);
    private static readonly StyledText WarningMarker = new([new StyledSpan("●", Theming.Warning)]);
    private static readonly StyledText RunErrorMarker = new([new StyledSpan("✗", Theming.Error)]);
    private static readonly StyledText RunningMarker = new([new StyledSpan("▶", Theming.Success)]);

    private static IWidget EditorPane(KilnModel m, int rows)
    {
        var e = m.Editor;
        var boxed = m.Layout.Boxed;
        var gap = m.TabGapRows;
        var inner = (boxed ? m.Layout.EditorInnerRows : rows) - gap;
        var bar = m.FindBarRows;
        var vim = e.SyncedVim;
        var matches = Matches(m);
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
            StyledLines = e.Highlight,
            // The statement the debugger is paused on: a background of its own, under the find matches and the selection.
            Marks = DebugView.Marks(m),
            // Find matches are the framework's search highlights: the theme's Search and CurSearch backgrounds over the
            // syntax colours, drawn whether or not the editor has the keys (the find bar has them while it is open).
            Highlights = matches,
            CurrentHighlight = m.Find is { } searching && matches is not null ? searching.CurrentIn(e.Text) : -1,
            LineNumbers = true,
            // Vim's cursorline: the theme's tint across the cursor's row and its number, drawn only while the editor has the keys.
            HighlightCursorLine = m.StoredSettings.CursorLine,
            GutterMarkers = Markers(m, inner - bar),
            GutterStyle = Theming.Muted,
            Height = SizeConstraint.Fixed(inner - bar),
        };
        var focused = m.Focus == Pane.Editor && m.Overlay is null;
        IWidget body = text;
        if (bar > 0 && m.Find is { } find)
            body = new Container(Axis.Vertical, [text, .. FindBar.Render(m, find, e, focused, bar)]) { Height = SizeConstraint.Fixed(inner) };
        if (!boxed) return body;
        if (gap > 0)
            body = new Container(Axis.Vertical, [new TextBlock("") { Height = SizeConstraint.Fixed(gap) }, body]) { Height = SizeConstraint.Fixed(inner + gap) };

        // The box is the pane's chrome: the border colour says where the keys go, and the top edge says
        // what is in it. One buffer shows its file name and dirty marker; several show a strip of tabs
        // with the database of the one in front at the right-hand end.
        var title = $" {e.DisplayName}{(e.IsDirty ? " ●" : "")} ";
        var box = new BorderBox(title, body, Theming.EnvBorder(m.Env, focused)) { Height = SizeConstraint.Fixed(rows) };
        if (m.Buffers.Count < 2)
        {
            // The connection is part of the buffer: its server and database sit opposite the file name, as they do
            // among the tabs, when the name leaves room for them.
            var room = m.Width - (m.ExplorerShown ? m.ExplorerWidth : 0) - 4;
            return box with { StyledTitleRight = BufferStrip.RightTitle(m, room, title.Length + 2) };
        }

        var (budget, right) = BufferStrip.Budget(m);
        return box with { Title = "", StyledTitle = BufferStrip.Build(m.Tabs, budget), StyledTitleRight = right };
    }

    /// <summary>The find bar's matches when they are for this text, else null.</summary>
    internal static IReadOnlyList<ConsoleForge.Widgets.TextHighlight>? Matches(KilnModel m) =>
        m.Find is { Matches.Count: > 0 } f && f.MatchedVersion == m.Editor.Version ? new FindHighlights(f.Matches) : null;

    // Only the lines in view are looked at: a run covering a 10 000-line script would otherwise cost
    // a dictionary that size every frame. A non-null map reserves the marker column even when empty,
    // so the text does not shift as errors come and go. An error wins over the running marker.
    private static Dictionary<int, StyledText> Markers(KilnModel m, int rows)
    {
        var e = m.Editor;
        var markers = new Dictionary<int, StyledText>();
        var last = Math.Min(e.Text.Lines.Count, e.ScrollRow + rows);
        for (var row = e.ScrollRow; row < last; row++)
        {
            var line = row + 1;
            if (e.RunErrorLines.Contains(line)) markers[row] = RunErrorMarker;
            else if (e.ErrorOn(line) is { } error) markers[row] = error.IsWarning ? WarningMarker : ErrorMarker;
            else if (e.RunLines is { } r && line >= r.From && line <= r.To) markers[row] = RunningMarker;
        }
        DebugView.AddMarkers(m, markers, e.ScrollRow, last);
        return markers;
    }

    private static IWidget ExplorerPane(KilnModel m, int rows)
    {
        var e = m.Explorer;
        var focused = m.Focus == Pane.Explorer && m.Overlay is null;
        IWidget body = e.HasTree
            ? new Tree(e.Shown, e.Nav)
            {
                FocusKey = ExplorerKey,
                // The filter line has the keyboard while it is open; the cursor row stays marked either way.
                HasFocus = focused,
                PaddingLeft = 0,
                PaddingRight = 0,
            }
            : new TextBlock(m.Catalog is null ? "Not connected." : "Loading…", Theming.Muted);
        var title = e.FilterText.Length > 0 ? $" Explorer /{e.FilterText} " : " Explorer ";
        return new BorderBox(title, body, Theming.Border(focused)) { Width = SizeConstraint.Fixed(m.ExplorerWidth), Height = SizeConstraint.Fixed(rows) };
    }

    private static IWidget FilterLine(ExplorerState e) => new Container(Axis.Horizontal,
    [
        new TextBlock("/", Style.Default) { Wrap = false, Width = SizeConstraint.Fixed(1) },
        new TextInput(e.Filter) { HasFocus = true },
    ])
    { Height = SizeConstraint.Fixed(1) };

    // The grid's filter line takes the help bar's row while it is open, as the explorer's does.
    internal static IWidget GridFilterLine(TextInputState input) => new Container(Axis.Horizontal,
    [
        new TextBlock("filter /", Theming.Accent) { Wrap = false, Width = SizeConstraint.Fixed(8) },
        new TextInput(input, "text, column:text, column=value (enter keeps it, esc clears it)") { HasFocus = true },
    ])
    { Height = SizeConstraint.Fixed(1) };

    private static IWidget ResultsPane(KilnModel m, int rows)
    {
        var r = m.Results;
        var focused = m.Focus == Pane.Results && m.Overlay is null;
        var hasPlan = r.Plan.HasPlan;
        var onPlan = r.Tab == ResultsTab.Plan && hasPlan;
        var onStats = r.Tab == ResultsTab.Stats && r.Stats.HasData;
        var onReferences = r.Tab == ResultsTab.References && r.References.HasTarget;
        var paneWidth = m.Width - (m.ExplorerShown ? m.ExplorerWidth : 0) - (m.Layout.Boxed ? 2 : 0);
        // Tabs lays out its body below the bar (ISingleBodyWidget), so the grid's Table is given a region
        // and reports it as a RegionChangedMsg, the grid's viewport.
        var boxed = m.Layout.Boxed;
        var tabs = new Tabs
        {
            Labels = ResultTabs.Labels(r),
            ActiveIndex = ResultTabs.ActiveIndex(r),
            Body = onPlan ? PlanView.Body(m, r.Plan, focused, paneWidth, m.Layout.ResultsRows - m.Layout.Chrome - PaneLayout.TabBarRows)
                : onStats ? StatsView.Body(m, r.Stats)
                : onReferences ? ReferencesView.Body(m, r.References, focused, paneWidth, m.Layout.ResultsRows - m.Layout.Chrome - PaneLayout.TabBarRows)
                : r.Tab == ResultsTab.Messages ? MessagesBody(r, focused)
                : r.Tab == ResultsTab.Locals ? DebugView.Locals(m, focused)
                : r.Tab == ResultsTab.Watch ? DebugView.Watch(m, focused)
                : r.Tab == ResultsTab.CallStack ? DebugView.CallStack(m, focused)
                : GridBody(m, r, focused, boxed),
            Height = boxed ? SizeConstraint.Flex(1) : SizeConstraint.Fixed(rows),
        };
        // The set strip moves into the box's top edge, which gives the grid back a row.
        return boxed
            ? new BorderBox(onPlan ? PlanView.Title(r.Plan) : onStats ? StatsView.Title(r.Stats) : onReferences ? ReferencesView.Title(r.References) : r.Tab == ResultsTab.Results && r.CurrentSet is { } set ? Strip(r, set, boxed: true) : r.Tab is ResultsTab.Locals or ResultsTab.Watch or ResultsTab.CallStack && m.Debugger.Session is not null ? " " + DebugView.ShownFrame(m)?.Program.Name + " " : "", tabs, Theming.Border(focused)) { Height = SizeConstraint.Fixed(rows) }
            : tabs;
    }

    private static string Strip(ResultsState r, ResultSetState set, bool boxed)
    {
        // With a filter: "12 of 121,317 rows"; the sort and the filter text say what the grid is looking through.
        var filtered = set.View.Filter is not null;
        var rowsText = (filtered ? set.ViewCount.ToString("N0", CultureInfo.InvariantCulture) + " of " : "")
            + set.Rows.Count.ToString("N0", CultureInfo.InvariantCulture) + (set.Rows.Count == 1 ? " row" : " rows");
        var strip = $" Set {r.Current + 1} of {r.Sets.Count} · {rowsText}{(set.Completed ? "" : " …")} · {set.Columns.Count} columns"
            + (set.View.SortColumn >= 0 ? $" · by {set.Columns[set.View.SortColumn].DisplayName} {(set.View.Descending ? "▼" : "▲")}" : "")
            + (filtered ? $" · /{set.View.FilterText}" : "")
            + (set.ViewCount > 0 ? $" · row {set.Grid.SelectedIndex + 1}, column {Math.Max(1, set.Grid.SelectedColumn)}" : "");
        return boxed ? strip + " " : strip;
    }

    private static IWidget GridBody(KilnModel m, ResultsState r, bool focused, bool boxed)
    {
        if (r.CurrentSet is not { } set)
            return new TextBlock($"No result sets. Run a query with {m.Press(KeyCommands.Run)}, or {m.Press(KeyCommands.RunStatement)} for the statement under the cursor.", Theming.Muted);

        if (boxed) return ResultGrid.Build(set, focused);
        return new Container(Axis.Vertical,
        [
            new TextBlock(Strip(r, set, boxed: false), Theming.Muted) { Wrap = false },
            ResultGrid.Build(set, focused),
        ]);
    }

    private static IWidget MessagesBody(ResultsState r, bool focused)
    {
        if (r.Log.Count == 0) return new TextBlock("No messages.", Theming.Muted);
        var first = Math.Min(r.LogScroll.ScrollOffset, Math.Max(0, r.Log.Count - 1));
        var count = Math.Min(Math.Max(1, r.LogScroll.ViewportHeight), r.Log.Count - first);
        var lines = new List<StyledText>(count);
        for (var i = 0; i < count; i++)
        {
            var line = r.Log[first + i];
            var style = line.Kind switch
            {
                LogKind.Error => Theming.Error,
                LogKind.Rows or LogKind.Meta or LogKind.Stats => Theming.Muted,
                _ => Style.Default,
            };
            lines.Add(new StyledText([new StyledSpan(line.Text, style)]));
        }
        // The line Enter would go to from, dimmer while the pane does not have the keys, as the grid's cursor is.
        var selected = r.LogScroll.SelectedIndex - first;
        return new RowBlock(lines, selected >= 0 && selected < count ? selected : -1, focused);
    }
}
