using System.Globalization;

using ConsoleForge.Core;
using ConsoleForge.Layout;
using ConsoleForge.Styling;

using Kiln.Data.Plans;
using Kiln.Views;

namespace Kiln.Plans;

/// <summary>What a node of the plan tree stands for.</summary>
/// <param name="Document">Index of the plan document in the pane.</param>
/// <param name="Statement">The statement it belongs to.</param>
/// <param name="Operator">The operator, or null for the statement itself.</param>
internal sealed record PlanRef(int Document, PlanStatement Statement, PlanOperator? Operator);

/// <summary>
/// Turns parsed plans into the <see cref="TreeNode"/>s the Plan tab draws: one root per statement, one
/// node per operator under it, coloured by what matters. Pure; the colours come from <see cref="Theming"/>.
/// </summary>
internal static class PlanTree
{
    /// <summary>Own cost share from which an operator's label turns the warning colour.</summary>
    public const double ExpensivePercent = PlanOperator.ExpensivePercent;

    /// <summary>Own cost share from which it turns the error colour.</summary>
    public const double VeryExpensivePercent = 50;

    /// <summary>Longest statement text shown on a root, in cells.</summary>
    public const int StatementTextWidth = 60;

    /// <summary>
    /// The warning marker: ⚠ when the framework measures it one cell wide, as a terminal draws a text-style
    /// symbol, else a plain <c>!</c> that cannot throw the columns off.
    /// </summary>
    public static readonly string WarningMark = TextUtils.VisualWidth("⚠") == 1 ? "⚠" : "!";

    /// <summary>Id of a statement's node.</summary>
    public static string StatementId(int document, int statement) => $"p{document}.{statement}";

    /// <summary>Id of an operator's node.</summary>
    public static string OperatorId(int document, int statement, int nodeId) => $"{StatementId(document, statement)}:{nodeId}";

    /// <summary>The roots for <paramref name="documents"/> and what each node id refers to.</summary>
    public static (IReadOnlyList<TreeNode> Roots, Dictionary<string, PlanRef> Refs) Build(IReadOnlyList<PlanDocument> documents)
    {
        var refs = new Dictionary<string, PlanRef>(StringComparer.Ordinal);
        var roots = new List<TreeNode>();
        for (var d = 0; d < documents.Count; d++)
        {
            foreach (var statement in documents[d].Statements)
                roots.Add(StatementNode(d, statement, refs));
        }
        return (roots, refs);
    }

    private static TreeNode StatementNode(int document, PlanStatement statement, Dictionary<string, PlanRef> refs)
    {
        var id = StatementId(document, statement.Index);
        refs[id] = new PlanRef(document, statement, null);
        var spans = new List<StyledSpan>();
        if (statement.AllWarnings.Any()) spans.Add(new StyledSpan(WarningMark + " ", Theming.Warning));
        spans.Add(new StyledSpan(OneLine(statement.Text, StatementTextWidth), Style.Default.Bold()));
        if (statement.MissingIndexes.Count > 0)
            spans.Add(new StyledSpan($"  missing index {statement.MissingIndexes.Max(m => m.Impact).ToString("0", CultureInfo.InvariantCulture)}%", Theming.Accent));

        var detail = "cost " + Cost(statement.Cost);
        if (statement.IsActual && statement.Root?.ActualRows is { } rows) detail += $"  {rows.ToString("N0", CultureInfo.InvariantCulture)} rows";
        var children = statement.Root is { } root ? new[] { OperatorNode(document, statement, root, refs) } : [];
        return new TreeNode(id, OneLine(statement.Text, StatementTextWidth))
        {
            StyledLabel = new StyledText(spans),
            Detail = detail,
            Children = children,
        };
    }

    private static TreeNode OperatorNode(int document, PlanStatement statement, PlanOperator op, Dictionary<string, PlanRef> refs)
    {
        var id = OperatorId(document, statement.Index, op.NodeId);
        refs[id] = new PlanRef(document, statement, op);
        var children = op.Children.Select(c => OperatorNode(document, statement, c, refs)).ToList();
        return new TreeNode(id, Label(op))
        {
            StyledLabel = StyledLabel(op),
            Detail = Detail(op),
            Children = children,
        };
    }

    /// <summary>The operator as a line: <c>Clustered Index Scan [Sales].[SalesOrderDetail].[PK_…]</c>, with the logical operation in brackets when it says more.</summary>
    public static string Label(PlanOperator op)
    {
        var text = op.PhysicalOp;
        if (!string.Equals(op.LogicalOp, op.PhysicalOp, StringComparison.Ordinal) && op.LogicalOp.Length > 0) text += $" ({op.LogicalOp})";
        if (op.Object is { Name.Length: > 0 } o) text += " " + o.Name;
        return text;
    }

    /// <summary>The cost share, and with runtime counters the rows against the estimate.</summary>
    public static string Detail(PlanOperator op)
    {
        var text = op.CostPercent.ToString("0.0", CultureInfo.InvariantCulture) + "%";
        if (op.ActualRows is { } actual)
            text += $"  {actual.ToString("N0", CultureInfo.InvariantCulture)} / {Round(op.EstimatedRowsAllExecutions).ToString("N0", CultureInfo.InvariantCulture)}";
        return text;
    }

    private static StyledText StyledLabel(PlanOperator op)
    {
        var spans = new List<StyledSpan>();
        if (op.Warnings.Count > 0) spans.Add(new StyledSpan(WarningMark + " ", Theming.Warning));
        var text = Label(op);
        var style = op.CostPercent >= VeryExpensivePercent ? Theming.Error.Bold()
            : op.CostPercent >= ExpensivePercent ? Theming.Warning.Bold()
            : Style.Default;
        spans.Add(new StyledSpan(text, style));
        if (op.BadEstimate && op.EstimateRatio is { } ratio)
        {
            // How far off, in the direction it was off: × means more rows than expected, ÷ fewer.
            var factor = ratio >= 1 ? $"×{ratio.ToString("0.#", CultureInfo.InvariantCulture)}" : $"÷{(1 / ratio).ToString("0.#", CultureInfo.InvariantCulture)}";
            spans.Add(new StyledSpan($"  rows {factor}", Theming.Warning));
        }
        return new StyledText(spans);
    }

    /// <summary>Optimizer cost with as many digits as make it readable at any size.</summary>
    public static string Cost(double cost) => cost >= 100 ? cost.ToString("0", CultureInfo.InvariantCulture)
        : cost >= 1 ? cost.ToString("0.00", CultureInfo.InvariantCulture)
        : cost.ToString("0.0000", CultureInfo.InvariantCulture);

    private static long Round(double v) => (long)Math.Round(v, MidpointRounding.AwayFromZero);

    private static string OneLine(string text, int width)
    {
        var flat = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return TextUtils.VisualWidth(flat) <= width ? flat : TextUtils.TruncateToWidth(flat, width - 1) + "…";
    }
}
