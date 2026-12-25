using System.Globalization;

using ConsoleForge.Core;
using ConsoleForge.Layout;
using ConsoleForge.Styling;
using ConsoleForge.Widgets;

using Kiln.Keys;
using Kiln.Plans;

namespace Kiln.Views;

/// <summary>
/// How the Plan tab divides its room between the tree and the details: beside each other in a wide pane, one
/// above the other in a narrow one. Pure arithmetic over the pane's size, so the model can work out how much of
/// the details fit (for scrolling) without drawing anything.
/// </summary>
/// <param name="SideBySide">Whether the details sit to the right of the tree.</param>
/// <param name="DetailsWidth">Columns of the details box, border included.</param>
/// <param name="DetailsHeight">Rows of the details box, border included; 0 when the pane is too short to spare any.</param>
internal readonly record struct PlanGeometry(bool SideBySide, int DetailsWidth, int DetailsHeight)
{
    /// <summary>Columns of text inside the details box.</summary>
    public int InnerWidth => Math.Max(1, DetailsWidth - 2);

    /// <summary>Rows of text inside the details box.</summary>
    public int InnerRows => Math.Max(0, DetailsHeight - 2);
}

/// <summary>The Plan tab: the plan as a tree, with the details of the node under the cursor beside it or below it.</summary>
internal static class PlanView
{
    /// <summary>The tree's <c>FocusKey</c>: layout reports its region, the rows a page key moves.</summary>
    public const string TreeKey = "plan-tree";

    /// <summary>Pane width from which the details sit beside the tree; narrower, they go below it.</summary>
    public const int SideBySideWidth = 84;

    /// <summary>Fewest rows the tree keeps when the details go below it.</summary>
    public const int MinTreeRows = 4;

    /// <summary>The split for a pane <paramref name="paneWidth"/> columns wide whose tab body is <paramref name="bodyRows"/> rows tall.</summary>
    public static PlanGeometry Geometry(int paneWidth, int bodyRows)
    {
        if (paneWidth >= SideBySideWidth) return new PlanGeometry(true, Math.Clamp(paneWidth * 2 / 5, 34, 64), bodyRows);
        // Below the tree: two fifths of the rows, but never so many that the tree is left with fewer than it needs.
        var rows = Math.Min(bodyRows - MinTreeRows, Math.Max(5, bodyRows * 2 / 5));
        return new PlanGeometry(false, paneWidth, rows >= 4 ? rows : 0);
    }

    /// <summary>The lines of the details for <paramref name="node"/>, wrapped at spaces to <paramref name="width"/> columns.</summary>
    public static IReadOnlyList<StyledText> DetailLines(PlanRef? node, int width, string missingIndexHint)
    {
        var lines = new List<StyledText>();
        foreach (var line in PlanDetails.Lines(node, missingIndexHint)) lines.AddRange(Wrap(line, width));
        return lines;
    }

    /// <summary>The tab's body for a pane <paramref name="paneWidth"/> columns wide and <paramref name="bodyRows"/> rows tall.</summary>
    public static IWidget Body(KilnModel m, PlanState plan, bool focused, int paneWidth, int bodyRows)
    {
        if (!plan.HasPlan) return new TextBlock($"No plan. {m.Press(KeyCommands.EstimatedPlan)} shows the estimated plan; {m.Press(KeyCommands.ToggleActualPlan)} includes the actual plan with every run.", Theming.Muted);

        var tree = new Tree(plan.Roots, plan.Nav)
        {
            FocusKey = TreeKey,
            HasFocus = focused,
            PaddingLeft = 0,
            PaddingRight = 0,
        };
        var geometry = Geometry(paneWidth, bodyRows);
        if (geometry.DetailsHeight == 0) return tree;

        var selected = plan.Selected;
        var all = DetailLines(selected, geometry.InnerWidth, m.MissingIndexHint);
        var first = Math.Clamp(plan.DetailScroll, 0, Math.Max(0, all.Count - geometry.InnerRows));
        var shown = all.Skip(first).Take(geometry.InnerRows).ToList();
        var spans = new List<StyledSpan>();
        for (var i = 0; i < shown.Count; i++)
        {
            spans.AddRange(shown[i].Spans);
            if (i < shown.Count - 1) spans.Add(new StyledSpan("\n"));
        }
        // More above or below than shows: say so on the edge, where the box has room for it.
        var more = (first > 0 ? "▲ " : "") + (first + geometry.InnerRows < all.Count ? "▼ " : "");
        var details = new BorderBox($" {PlanDetails.Title(selected)} ", new TextBlock(new StyledText(spans)) { Wrap = false },
            Style.Default.Border(Borders.Rounded).BorderForeground(Theming.IdleBorder))
        {
            TitleRight = more.Length > 0 ? $" {more}" : "",
        };

        return geometry.SideBySide
            ? new Container(Axis.Horizontal, [tree with { Width = SizeConstraint.Flex(1) }, details with { Width = SizeConstraint.Fixed(geometry.DetailsWidth) }])
            : new Container(Axis.Vertical, [tree with { Height = SizeConstraint.Flex(1) }, details with { Height = SizeConstraint.Fixed(geometry.DetailsHeight) }]);
    }

    /// <summary>The summary the results box carries on its top edge while the Plan tab is in front.</summary>
    public static string Title(PlanState plan)
    {
        var kind = plan.IsActual ? "Actual plan" : "Estimated plan";
        var count = plan.StatementCount;
        var cost = plan.Documents.SelectMany(d => d.Statements).Sum(s => s.Cost);
        return $" {kind} · {count} statement{(count == 1 ? "" : "s")} · cost {PlanTree.Cost(cost)} ";
    }

    /// <summary>
    /// <paramref name="line"/> broken at spaces into lines of at most <paramref name="width"/> cells, keeping its
    /// colours. A word longer than a line is cut where the line ends. Continuation lines are indented two cells.
    /// </summary>
    internal static IEnumerable<StyledText> Wrap(StyledText line, int width)
    {
        if (TextUtils.VisualWidth(line.PlainText) <= width) { yield return line; yield break; }

        var hang = Math.Min(line.PlainText.TakeWhile(c => c == ' ').Count() + 2, width / 2);
        var current = new List<StyledSpan>();
        var used = 0;
        foreach (var (word, style) in Words(line))
        {
            var text = word;
            if (used > 0 && used + TextUtils.VisualWidth(text.TrimEnd()) > width)
            {
                yield return Trimmed(current);
                current = [new StyledSpan(new string(' ', hang), Style.Default)];
                used = hang;
            }
            // A word wider than the room there is: cut where the line ends.
            while (TextUtils.VisualWidth(text.TrimEnd()) > width - used && width - used > 0)
            {
                var head = TextUtils.TruncateToWidth(text, width - used);
                if (head.Length == 0) break;
                current.Add(new StyledSpan(head, style));
                yield return Trimmed(current);
                current = [new StyledSpan(new string(' ', hang), Style.Default)];
                used = hang;
                text = text[head.Length..];
            }
            current.Add(new StyledSpan(text, style));
            used += TextUtils.VisualWidth(text);
        }
        if (used > 0) yield return Trimmed(current);
    }

    // The space a word brought with it is not part of the line it ended.
    private static StyledText Trimmed(List<StyledSpan> spans)
    {
        if (spans.Count > 0) spans[^1] = spans[^1] with { Text = spans[^1].Text.TrimEnd(' ') };
        return new StyledText(spans);
    }

    private static IEnumerable<(string Word, Style Style)> Words(StyledText line)
    {
        foreach (var span in line.Spans)
        {
            var text = span.Text;
            var start = 0;
            for (var i = 0; i < text.Length; i++)
            {
                if (text[i] != ' ' || i + 1 < text.Length && text[i + 1] == ' ') continue;
                yield return (text[start..(i + 1)], span.Style);
                start = i + 1;
            }
            if (start < text.Length) yield return (text[start..], span.Style);
        }
    }
}
