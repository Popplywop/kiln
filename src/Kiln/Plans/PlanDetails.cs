using System.Globalization;

using ConsoleForge.Styling;

using Kiln.Data.Plans;
using Kiln.Views;

namespace Kiln.Plans;

/// <summary>The text of the details panel for the node the Plan tab's cursor is on. Pure.</summary>
internal static class PlanDetails
{
    /// <summary>The panel's title: what the cursor is on.</summary>
    public static string Title(PlanRef? node) => node switch
    {
        null => "Details",
        { Operator: { } op } => PlanTree.Label(op),
        _ => "Statement",
    };

    /// <summary>The lines of the panel, with the colours of the tree.</summary>
    public static IReadOnlyList<StyledText> Lines(PlanRef? node, string missingIndexHint)
    {
        var lines = new List<StyledText>();
        if (node is null) return lines;
        if (node.Operator is { } op) Operator(lines, node.Statement, op);
        else Statement(lines, node.Statement, missingIndexHint);
        return lines;
    }

    private static void Operator(List<StyledText> lines, PlanStatement statement, PlanOperator op)
    {
        Warnings(lines, op.Warnings);
        Row(lines, "Operator", op.PhysicalOp + (op.LogicalOp != op.PhysicalOp && op.LogicalOp.Length > 0 ? $" ({op.LogicalOp})" : ""));
        if (op.Object is { } o)
        {
            Row(lines, "Object", o.Name);
            if (o.Alias is { Length: > 0 } alias) Row(lines, "Alias", alias);
        }
        lines.Add(Pair("Cost", $"{PlanTree.Cost(op.OwnCost)} own, {op.CostPercent.ToString("0.0", CultureInfo.InvariantCulture)}% of the statement; {PlanTree.Cost(op.SubtreeCost)} with what is under it", op.CostPercent >= PlanOperator.ExpensivePercent ? Theming.Warning : null));
        Row(lines, "  I/O, CPU", $"{op.EstimatedIo.ToString("0.#####", CultureInfo.InvariantCulture)}, {op.EstimatedCpu.ToString("0.#####", CultureInfo.InvariantCulture)}");

        Row(lines, "Estimated rows", $"{Num(op.EstimatedRows)} per execution" + (op.EstimatedExecutions > 1 ? $" × {Num(op.EstimatedExecutions)} executions" : "")
            + (op.EstimatedRowsRead is { } read && Math.Abs(read - op.EstimatedRows) > 0.5 ? $", reads {Num(read)}" : ""));
        if (op.AvgRowSize is { } size) Row(lines, "Row size", size + " bytes");
        if (op.HasActual)
        {
            var bad = op.BadEstimate;
            lines.Add(Pair("Actual rows", $"{op.ActualRows!.Value.ToString("N0", CultureInfo.InvariantCulture)} of {Num(op.EstimatedRowsAllExecutions)} estimated"
                + (op.EstimateRatio is { } r ? $" (×{r.ToString("0.##", CultureInfo.InvariantCulture)})" : ""), bad ? Theming.Warning : null));
            if (op.ActualRowsRead is { } actualRead) Row(lines, "Rows read", actualRead.ToString("N0", CultureInfo.InvariantCulture));
            Row(lines, "Executions", op.ActualExecutions?.ToString("N0", CultureInfo.InvariantCulture) ?? "?");
            Row(lines, "Time", $"{op.ActualElapsedMs} ms elapsed, {op.ActualCpuMs} ms CPU" + (op.ActualThreads > 1 ? $", {op.ActualThreads} threads" : ""));
            Row(lines, "Reads", $"{op.ActualLogicalReads:N0} logical, {op.ActualPhysicalReads:N0} physical");
        }
        Row(lines, "Execution", (op.Parallel ? "parallel" : "serial") + (op.ExecutionMode is { Length: > 0 } mode ? ", " + mode.ToLowerInvariant() + " mode" : ""));

        foreach (var p in op.Predicates) lines.Add(StyledText.Of(new StyledSpan(p, Style.Default)));
        if (op.Output.Count > 0) Row(lines, "Output", string.Join(", ", op.Output));
    }

    private static void Statement(List<StyledText> lines, PlanStatement s, string missingIndexHint)
    {
        // What needs a look comes first, since the panel is short: warnings, then the missing index.
        Warnings(lines, s.Warnings);
        foreach (var m in s.MissingIndexes)
        {
            lines.Add(StyledText.Of(new StyledSpan($"Missing index (improves by about {m.Impact.ToString("0.##", CultureInfo.InvariantCulture)}%):", Theming.Accent)));
            foreach (var line in m.CreateStatement.Split('\n')) lines.Add(StyledText.Of(new StyledSpan("  " + line, Style.Default)));
        }
        if (s.MissingIndexes.Count > 0) lines.Add(StyledText.Of(new StyledSpan(missingIndexHint, Theming.Muted)));

        Row(lines, "Cost", PlanTree.Cost(s.Cost) + (s.EstimatedRows is { } rows ? $", {Num(rows)} estimated rows" : ""));
        Row(lines, "Parallelism", s.DegreeOfParallelism is { } dop ? $"degree {dop}" : s.IsParallel ? "parallel plan" : "serial" + (s.NonParallelReason is { Length: > 0 } why ? $" ({why})" : ""));
        if (s.MemoryGrant is { } g)
        {
            var parts = new List<string>();
            if (g.DesiredKb is { } desired) parts.Add($"{desired:N0} KB desired");
            if (g.RequestedKb is { } req) parts.Add($"{req:N0} KB requested");
            if (g.GrantedKb is { } granted) parts.Add($"{granted:N0} KB granted");
            if (g.MaxUsedKb is { } used) parts.Add($"{used:N0} KB used");
            if (g.WaitMs is > 0 and var wait) parts.Add($"waited {wait:N0} ms");
            Row(lines, "Memory grant", string.Join(", ", parts));
        }
        if (s.Type is { Length: > 0 } type) Row(lines, "Type", type + (s.OptimizationLevel is { Length: > 0 } level ? ", optimization " + level.ToLowerInvariant() : ""));
        if (s.CompileTimeMs is { } compile) Row(lines, "Compile time", compile + " ms");
        lines.Add(StyledText.Of(new StyledSpan(string.Join(' ', s.Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)), Theming.Muted)));
    }

    private static void Warnings(List<StyledText> lines, IReadOnlyList<PlanWarning> warnings)
    {
        foreach (var w in warnings)
            lines.Add(StyledText.Of(new StyledSpan(PlanTree.WarningMark + " " + w.Text, Theming.Warning)));
    }

    private static void Row(List<StyledText> lines, string name, string value) => lines.Add(Pair(name, value, null));

    private static StyledText Pair(string name, string value, Style? valueStyle) =>
        StyledText.Of(new StyledSpan(name + ": ", Theming.Muted), new StyledSpan(value, valueStyle ?? Style.Default));

    private static string Num(double v) => v.ToString(v < 100 && v != Math.Floor(v) ? "0.##" : "N0", CultureInfo.InvariantCulture);
}
