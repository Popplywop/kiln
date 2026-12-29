using System.Globalization;

using ConsoleForge.Core;
using ConsoleForge.Layout;
using ConsoleForge.Styling;
using ConsoleForge.Widgets;

using Kiln.Data.References;
using Kiln.Keys;
using Kiln.References;

namespace Kiln.Views;

/// <summary>The References tab: the tree, with the code around the reference under the cursor beside it or below it, as the Plan tab has its details.</summary>
internal static class ReferencesView
{
    /// <summary>The tree's <c>FocusKey</c>: layout reports its region, the rows a page key moves.</summary>
    public const string TreeKey = "references-tree";

    /// <summary>The tab's body for a pane <paramref name="paneWidth"/> columns wide and <paramref name="bodyRows"/> rows tall.</summary>
    public static IWidget Body(KilnModel m, ReferencesState state, bool focused, int paneWidth, int bodyRows)
    {
        var tree = new Tree(state.Roots, state.Nav) { FocusKey = TreeKey, HasFocus = focused, PaddingLeft = 0, PaddingRight = 0 };
        var geometry = Geometry(paneWidth, bodyRows);
        if (geometry.DetailsHeight == 0) return tree;

        var (lines, first) = Shown(m, state, geometry);
        var shown = lines.Skip(first).Take(geometry.InnerRows).ToList();
        var spans = new List<StyledSpan>();
        for (var i = 0; i < shown.Count; i++)
        {
            spans.AddRange(shown[i].Spans);
            if (i < shown.Count - 1) spans.Add(new StyledSpan("\n"));
        }
        var more = (first > 0 ? "▲ " : "") + (first + geometry.InnerRows < lines.Count ? "▼ " : "");
        var code = new BorderBox($" {Heading(state)} ", new TextBlock(new StyledText(spans)) { Wrap = false }, Style.Default.Border(Borders.Rounded).BorderForeground(Theming.IdleBorder))
        {
            TitleRight = more.Length > 0 ? $" {more}" : "",
        };
        return geometry.SideBySide
            ? new Container(Axis.Horizontal, [tree with { Width = SizeConstraint.Flex(1) }, code with { Width = SizeConstraint.Fixed(geometry.DetailsWidth) }])
            : new Container(Axis.Vertical, [tree with { Height = SizeConstraint.Flex(1) }, code with { Height = SizeConstraint.Fixed(geometry.DetailsHeight) }]);
    }

    /// <summary>The split: the Plan tab's, but with as much room for code as for the tree when they are side by side.</summary>
    public static PlanGeometry Geometry(int paneWidth, int bodyRows)
    {
        var geometry = PlanView.Geometry(paneWidth, bodyRows);
        return geometry.SideBySide ? geometry with { DetailsWidth = paneWidth / 2 } : geometry;
    }

    /// <summary>The summary the results box carries on its top edge while the tab is in front.</summary>
    public static string Title(ReferencesState state)
    {
        var hidden = state.Searches.GetValueOrDefault(ReferencesState.ReferencedBy)?.End?.Hidden ?? 0;
        return $" {state.Target!.DisplayName} in {state.Target.Database}"
            + (state.Searching ? " · searching…" : "")
            + (hidden > 0 ? $" · {Modules(hidden)} skipped" : "")
            + (state.Searches.Values.Any(s => s.End is { DependenciesReadable: false }) ? " · text only" : "") + " ";
    }

    private static string Heading(ReferencesState state) => state.Selected switch
    {
        { Found.Reference: { } r } => r.Line > 0 ? $"{Place(r, state)} · line {r.Line.ToString(CultureInfo.InvariantCulture)}" : r.Object.DisplayName,
        _ => state.Target!.DisplayName,
    };

    // The line is in the module that has the reference, which for "Uses" is the object above.
    private static string Place(ObjectReference r, ReferencesState state) =>
        state.Selected!.Search.Direction == ReferenceDirection.ReferencedBy ? r.Object.DisplayName : state.Selected.Search.Target.DisplayName;

    /// <summary>How far the code can be scrolled up and down from where it shows the reference, and the lines and the first of them to draw.</summary>
    internal static (IReadOnlyList<StyledText> Lines, int First) Shown(KilnModel m, ReferencesState state, PlanGeometry geometry)
    {
        var (lines, mark) = Lines(m, state, geometry.InnerWidth);
        // The reference a third of the way down, so that what leads to it shows and what follows more so.
        var start = Math.Max(0, mark - geometry.InnerRows / 3);
        return (lines, Math.Clamp(start + state.CodeScroll, 0, Math.Max(0, lines.Count - geometry.InnerRows)));
    }

    // The lines of the box, and which of them is the reference.
    private static (IReadOnlyList<StyledText> Lines, int Mark) Lines(KilnModel m, ReferencesState state, int width)
    {
        if (state.Selected is not { } node) return ([], 0);
        if (node.Found is not { Reference: { } r } found) return ([.. Notes(m, state, node.Search).SelectMany(l => PlanView.Wrap(l, width))], 0);
        if (found.Code is { } code)
        {
            if (r.Line == 0) return (code.Lines, 0);
            var digits = (code.FirstLine + code.Lines.Count - 1).ToString(CultureInfo.InvariantCulture).Length;
            return ([.. code.Lines.Select((line, i) =>
            {
                var number = code.FirstLine + i;
                var here = number == r.Line;
                return new StyledText([new StyledSpan((here ? "▶ " : "  ") + number.ToString(CultureInfo.InvariantCulture).PadLeft(digits) + " ", here ? Theming.Accent : Theming.Muted), .. line.Spans]);
            })], r.Line - code.FirstLine);
        }
        var text = r switch
        {
            { Hidden: true } => "Its definition is encrypted, or hidden from this sign-in, so there is no line to show.",
            { Group: ReferenceGroup.Elsewhere } => "It is in another database. Only this one is looked through.",
            { Group: ReferenceGroup.Missing } => "There is nothing by this name in the database.",
            _ when node.Search.Status == SearchStatus.Running => "Reading…",
            _ => "The server has a record of this reference, but its text does not show where.",
        };
        return ([.. PlanView.Wrap(new StyledText([new StyledSpan(text, Theming.Muted)]), width)], 0);
    }

    // What there is to say about a search as a whole, most of all what it could not see.
    private static IEnumerable<StyledText> Notes(KilnModel m, ReferencesState state, ReferenceSearch search)
    {
        static StyledText Line(string text, Style? style = null) => new([new StyledSpan(text, style ?? Style.Default)]);
        var inward = search.Direction == ReferenceDirection.ReferencedBy;
        yield return Line($"{(inward ? "What refers to" : "What is used by")} the {search.Target.Description} {search.Target.DisplayName}, in {search.Target.Database}.");
        switch (search.Status)
        {
            case SearchStatus.Running:
                yield return Line($"Searching the text of procedures, views, functions and triggers… {m.Press(KeyCommands.Cancel)} stops.", Theming.Muted);
                yield break;
            case SearchStatus.Stopped:
                yield return Line("Stopped: there may be more.", Theming.Warning);
                break;
            case SearchStatus.Failed:
                yield return Line("The search failed: " + search.Error, Theming.Error);
                break;
        }
        if (search.End is not { } end) yield break;
        if (end.Hidden > 0)
            yield return Line(inward ? $"{Modules(end.Hidden)} skipped: encrypted, or hidden from this sign-in." : "Its definition is encrypted, or hidden from this sign-in, so its text was not searched.", Theming.Warning);
        if (!end.DependenciesReadable)
            yield return Line("This sign-in cannot read the server's record of dependencies, so only the text was searched: no constraints or computed columns. It takes SELECT and VIEW DEFINITION on the database.", Theming.Warning);
        if (!end.SeesAllObjects) yield return Line("Objects this sign-in may not see are missing from the list.", Theming.Warning);
        yield return Line("Names put together at run time cannot be found.", Theming.Muted);
        if (ReferenceEquals(state.Selected?.Search, search)) yield return Line($"{m.Press(KeyCommands.OpenReference)} on an object opens it.", Theming.Muted);
    }

    private static string Modules(int count) => count == 1 ? "1 module" : count.ToString("N0", CultureInfo.CurrentCulture) + " modules";
}
