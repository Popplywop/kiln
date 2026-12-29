using System.Globalization;

using ConsoleForge.Core;
using ConsoleForge.Layout;
using ConsoleForge.Styling;
using ConsoleForge.Widgets;

using Kiln.Data.References;
using Kiln.Keys;
using Kiln.References;

namespace Kiln.Views;

/// <summary>How the References tab divides its room between the tree and the code: a line between them in a wide pane, one above the other in a narrow one.</summary>
/// <param name="SideBySide">Whether the code is to the right of the tree.</param>
/// <param name="CodeWidth">Columns of code.</param>
/// <param name="CodeRows">Rows of code under its heading; 0 when the pane is too short to spare any.</param>
internal readonly record struct ReferencesGeometry(bool SideBySide, int CodeWidth, int CodeRows);

/// <summary>The References tab: the tree, with the code around the reference under the cursor beside it or below it.</summary>
internal static class ReferencesView
{
    /// <summary>The tree's <c>FocusKey</c>: layout reports its region, the rows a page key moves.</summary>
    public const string TreeKey = "references-tree";

    private static readonly Style Rule = Style.Default.Foreground(Theming.IdleBorder);
    private static readonly Style Here = Theming.Theme.CursorLineStyle;
    private static readonly Style Match = Theming.Theme.SearchMatchStyle;

    /// <summary>The tab's body for a pane <paramref name="paneWidth"/> columns wide and <paramref name="bodyRows"/> rows tall.</summary>
    public static IWidget Body(KilnModel m, ReferencesState state, bool focused, int paneWidth, int bodyRows)
    {
        var tree = new Tree(state.Roots, state.Nav) { FocusKey = TreeKey, HasFocus = focused, PaddingLeft = 0, PaddingRight = 0 };
        var geometry = Geometry(paneWidth, bodyRows);
        if (geometry.CodeRows == 0) return tree;

        var (lines, first) = Shown(m, state, geometry);
        var code = Block([Heading(state, geometry, first > 0, first + geometry.CodeRows < lines.Count), .. lines.Skip(first).Take(geometry.CodeRows)]);
        if (!geometry.SideBySide)
            return new Container(Axis.Vertical, [tree with { Height = SizeConstraint.Flex(1) }, code with { Height = SizeConstraint.Fixed(geometry.CodeRows + 1) }]);
        var rule = Block([.. Enumerable.Repeat(new StyledText([new StyledSpan("│", Rule)]), bodyRows)]);
        return new Container(Axis.Horizontal, [tree with { Width = SizeConstraint.Flex(1), PaddingRight = 1 }, rule with { Width = SizeConstraint.Fixed(1) }, code with { Width = SizeConstraint.Fixed(geometry.CodeWidth) }]);
    }

    private static TextBlock Block(IReadOnlyList<StyledText> lines)
    {
        var spans = new List<StyledSpan>();
        for (var i = 0; i < lines.Count; i++)
        {
            if (i > 0) spans.Add(new StyledSpan("\n"));
            spans.AddRange(lines[i].Spans);
        }
        return new TextBlock(new StyledText(spans)) { Wrap = false };
    }

    /// <summary>The split. The code gets the larger part: a tree wider than its names only puts what is said of them further away.</summary>
    public static ReferencesGeometry Geometry(int paneWidth, int bodyRows)
    {
        var plan = PlanView.Geometry(paneWidth, bodyRows);
        return plan.SideBySide
            ? new ReferencesGeometry(true, paneWidth - Math.Clamp(paneWidth * 2 / 5, 38, 72) - 1, Math.Max(0, bodyRows - 1))
            : new ReferencesGeometry(false, paneWidth, Math.Max(0, plan.DetailsHeight - 1));
    }

    /// <summary>The summary the results box carries on its top edge while the tab is in front.</summary>
    public static string Title(ReferencesState state)
    {
        var hidden = new[] { ReferencesState.ReferencedBy, ReferencesState.Elsewhere }.Sum(root => state.Searches.GetValueOrDefault(root)?.End?.Hidden ?? 0);
        return $" {state.Target!.Title} in {state.Target.Database}"
            + (state.Searching ? " · searching…" : "")
            + (hidden > 0 ? $" · {Modules(hidden)} skipped" : "")
            + (state.Searches.Values.Any(s => s.End is { DependenciesReadable: false }) ? " · text only" : "") + " ";
    }

    // What the code is of, and at the far end what is done there and whether there is more of it. Below the tree it is also the rule between the two.
    private static StyledText Heading(ReferencesState state, ReferencesGeometry geometry, bool above, bool below)
    {
        var (name, use) = state.Selected is { Found.Reference: { } r }
            ? (r.Line > 0 ? Place(r, state) : r.Object.DisplayName, string.Join(" · ", new[] { ReferenceTree.Usage(r), r.Line > 0 ? "line " + r.Line.ToString(CultureInfo.InvariantCulture) : "" }.Where(p => p.Length > 0)))
            : (state.Target!.Title, "");
        var end = use + (above || below ? (use.Length > 0 ? "  " : "") + (above ? "▲" : " ") + (below ? "▼" : " ") : "");
        var (lead, fill) = geometry.SideBySide ? (" ", ' ') : ("── ", '─');
        name = TextUtils.TruncateToWidth(name, Math.Max(0, geometry.CodeWidth - lead.Length - 1));
        var gap = geometry.CodeWidth - lead.Length - TextUtils.VisualWidth(name) - TextUtils.VisualWidth(end) - 3;
        if (gap < 0) (gap, end) = (Math.Max(0, gap + TextUtils.VisualWidth(end)), "");
        return new StyledText([new StyledSpan(lead, Rule), new StyledSpan(name, Style.Default.Bold()), new StyledSpan(" " + new string(fill, gap) + " ", Rule), new StyledSpan(end, Theming.Muted)]);
    }

    // The line is in the module that has the reference, which for "Uses" is the object above.
    private static string Place(ObjectReference r, ReferencesState state) =>
        state.Selected!.Search.Direction == ReferenceDirection.ReferencedBy ? r.Object.DisplayName : state.Selected.Search.Target.DisplayName;

    /// <summary>How far the code can be scrolled up and down from where it shows the reference, and the lines and the first of them to draw.</summary>
    internal static (IReadOnlyList<StyledText> Lines, int First) Shown(KilnModel m, ReferencesState state, ReferencesGeometry geometry)
    {
        var (lines, mark) = Lines(m, state, geometry.CodeWidth);
        // The reference a third of the way down, so that what leads to it shows and what follows more so.
        var start = Math.Max(0, mark - geometry.CodeRows / 3);
        return (lines, Math.Clamp(start + state.CodeScroll, 0, Math.Max(0, lines.Count - geometry.CodeRows)));
    }

    // The lines of code, or of what there is to say instead, and which of them is the reference.
    private static (IReadOnlyList<StyledText> Lines, int Mark) Lines(KilnModel m, ReferencesState state, int width)
    {
        if (state.Selected is not { } node) return ([], 0);
        if (node.Found is not { Reference: { } r } found) return (Said(Notes(m, state, node.Search), width), 0);
        if (found.Code is { } code)
        {
            if (r.Line == 0) return ([.. code.Lines.Select(l => new StyledText([new StyledSpan(" "), .. l.Spans]))], 0);
            var digits = (code.FirstLine + code.Lines.Count - 1).ToString(CultureInfo.InvariantCulture).Length;
            // A name further along than there is room for is brought into view; the lines around it stay, for their indentation to be read.
            var room = width - digits - 3;
            var cut = found.Match.Start + found.Match.Length > room ? Math.Max(0, found.Match.Start - room / 2) : 0;
            var match = found.Match with { Start = found.Match.Start - cut + (cut > 0 ? 1 : 0) };
            return ([.. code.Lines.Select((line, i) =>
            {
                var number = code.FirstLine + i;
                var label = number.ToString(CultureInfo.InvariantCulture).PadLeft(digits) + "  ";
                return number == r.Line
                    ? Band([new StyledSpan("▌", Theming.Accent), new StyledSpan(label, Theming.Accent), .. Marked(Without(line, cut), match)], width)
                    : new StyledText([new StyledSpan(" " + label, Theming.Muted), .. line.Spans]);
            })], r.Line - code.FirstLine);
        }
        var text = r switch
        {
            { Hidden: true } => "Its definition is encrypted, or hidden from this sign-in, so there is no line to show.",
            { Group: ReferenceGroup.Elsewhere, Through: not null } => "It is on a linked server, which is not looked into.",
            { Group: ReferenceGroup.Elsewhere, Object.Id: null } => $"It was not found in {r.Object.Database}: there is no such object, or this sign-in may not see it.",
            { Group: ReferenceGroup.Missing } => "There is nothing by this name in the database.",
            _ when node.Search.Status == SearchStatus.Running => "Reading…",
            _ => "The server has a record of this reference, but its text does not show where.",
        };
        return (Said([new StyledText([new StyledSpan(text, Theming.Muted)])], width), 0);
    }

    private static List<StyledText> Said(IEnumerable<StyledText> lines, int width) =>
        [.. lines.SelectMany(l => PlanView.Wrap(l, Math.Max(1, width - 2))).Select(l => new StyledText([new StyledSpan(" "), .. l.Spans]))];

    // A line from its character `cut` on, with a mark for what is left out.
    private static StyledText Without(StyledText line, int cut)
    {
        if (cut == 0) return line;
        var spans = new List<StyledSpan> { new("…", Theming.Muted) };
        foreach (var span in line.Spans)
        {
            var gone = Math.Min(cut, span.Text.Length);
            cut -= gone;
            if (gone < span.Text.Length) spans.Add(span with { Text = span.Text[gone..] });
        }
        return new StyledText(spans);
    }

    // The line of the reference, across the whole width.
    private static StyledText Band(IReadOnlyList<StyledSpan> spans, int width)
    {
        var used = spans.Sum(s => TextUtils.VisualWidth(s.Text));
        return new StyledText([.. spans.Select(s => s with { Style = s.Style.Inherit(Here) }), new StyledSpan(new string(' ', Math.Max(0, width - used)), Here)]);
    }

    // The line with the name in it standing out as a search match does.
    private static IEnumerable<StyledSpan> Marked(StyledText line, ReferenceMatch match)
    {
        var at = 0;
        foreach (var span in line.Spans)
        {
            var from = Math.Clamp(match.Start - at, 0, span.Text.Length);
            var to = Math.Clamp(match.Start + match.Length - at, from, span.Text.Length);
            if (from > 0) yield return span with { Text = span.Text[..from] };
            if (to > from) yield return new StyledSpan(span.Text[from..to], Match);
            if (to < span.Text.Length) yield return span with { Text = span.Text[to..] };
            at += span.Text.Length;
        }
    }

    // What there is to say about a search as a whole, most of all what it could not see.
    private static IEnumerable<StyledText> Notes(KilnModel m, ReferencesState state, ReferenceSearch search)
    {
        static StyledText Line(string text, Style? style = null) => new([new StyledSpan(text, style ?? Style.Default)]);
        var inward = search.Direction == ReferenceDirection.ReferencedBy;
        var what = search.Target.Column is null ? $"the {search.Target.Description} {search.Target.DisplayName}" : $"the column {search.Target.Title}";
        yield return Line(search.Elsewhere ? $"What refers to {what} from the other databases on this server." : $"{(inward ? "What refers to" : "What is used by")} {what}, in {search.Target.Database}.");
        switch (search.Status)
        {
            case SearchStatus.Waiting:
                yield return Line("Not searched yet. Opening this row reads through every database you can open, one after another, which can take a while on a large server.", Theming.Muted);
                yield break;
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
            yield return Line(inward || search.Elsewhere ? $"{Modules(end.Hidden)} skipped: encrypted, or hidden from this sign-in." : "Its definition is encrypted, or hidden from this sign-in, so its text was not searched.", Theming.Warning);
        if (!end.DependenciesReadable)
            yield return Line("This sign-in cannot read the server's record of dependencies, so only the text was searched: no constraints or computed columns. It takes SELECT and VIEW DEFINITION on the database.", Theming.Warning);
        if (end.Unsearched.Count > 0)
            yield return Line($"Not searched, being offline or closed to this sign-in: {string.Join(", ", end.Unsearched)}.", Theming.Warning);
        if (!end.SeesAllObjects) yield return Line("Objects this sign-in may not see are missing from the list.", Theming.Warning);
        if (inward && search.Target.Column is not null) yield return Line("Where it could be another table's column, it is under Possible matches.", Theming.Muted);
        yield return Line("Names put together at run time cannot be found.", Theming.Muted);
        if (ReferenceEquals(state.Selected?.Search, search)) yield return Line($"{m.Press(KeyCommands.OpenReference)} on an object opens it.", Theming.Muted);
    }

    private static string Modules(int count) => count == 1 ? "1 module" : count.ToString("N0", CultureInfo.CurrentCulture) + " modules";
}
