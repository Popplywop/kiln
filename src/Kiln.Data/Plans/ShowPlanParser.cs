using System.Globalization;
using System.Xml;
using System.Xml.Linq;

namespace Kiln.Data.Plans;

/// <summary>
/// Reads showplan XML (the <c>http://schemas.microsoft.com/sqlserver/2004/07/showplan</c> schema) into a
/// <see cref="PlanDocument"/>. Pure: no server, no UI. It copes with what plans really look like (an
/// attribute missing, an element it does not know) by leaving the matching property empty rather than failing.
/// </summary>
public static class ShowPlanParser
{
    private static readonly XNamespace Ns = "http://schemas.microsoft.com/sqlserver/2004/07/showplan";

    // Children of a RelOp that are not the operator itself.
    private static readonly HashSet<string> Meta = ["OutputList", "Warnings", "MemoryFractions", "RunTimeInformation", "RunTimeCountersPerStatement", "InternalInfo"];

    /// <summary>The name of the single column a plan result set has.</summary>
    public const string ResultColumn = "Microsoft SQL Server 2005 XML Showplan";

    /// <summary>Parses <paramref name="xml"/>.</summary>
    /// <exception cref="FormatException">The text is not showplan XML.</exception>
    public static PlanDocument Parse(string xml)
    {
        ArgumentNullException.ThrowIfNull(xml);
        XDocument doc;
        try
        {
            // A plan has no DTD; refusing one keeps a file that is not from a server from expanding entities.
            using var reader = XmlReader.Create(new StringReader(xml), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit });
            doc = XDocument.Load(reader);
        }
        catch (XmlException e)
        {
            throw new FormatException("Not showplan XML: " + e.Message, e);
        }
        if (doc.Root is not { } root || root.Name != Ns + "ShowPlanXML") throw new FormatException("Not showplan XML: no ShowPlanXML element.");

        var statements = new List<PlanStatement>();
        // Document order; a conditional statement's branches come out after it.
        foreach (var el in root.Descendants().Where(e => e.Attribute("StatementText") is not null && e.Element(Ns + "QueryPlan") is not null))
            statements.Add(ParseStatement(el, statements.Count));
        return new PlanDocument(xml, statements, (string?)root.Attribute("Build"));
    }

    /// <summary>Parses <paramref name="xml"/>, or returns false when it is not showplan XML.</summary>
    public static bool TryParse(string? xml, out PlanDocument document)
    {
        document = null!;
        if (string.IsNullOrWhiteSpace(xml)) return false;
        try { document = Parse(xml); return true; }
        catch (FormatException) { return false; }
    }

    private static PlanStatement ParseStatement(XElement el, int index)
    {
        var plan = el.Element(Ns + "QueryPlan")!; // the caller selected on it
        var rootEl = plan.Element(Ns + "RelOp");
        var rootCost = rootEl is null ? 0 : Num(rootEl, "EstimatedTotalSubtreeCost") ?? 0;
        var root = rootEl is null ? null : ParseOperator(rootEl, rootCost);
        var grant = ParseGrant(plan.Element(Ns + "MemoryGrantInfo"));

        return new PlanStatement
        {
            Index = index,
            Text = (string?)el.Attribute("StatementText") ?? "",
            Type = (string?)el.Attribute("StatementType"),
            Cost = Num(el, "StatementSubTreeCost") ?? rootCost,
            EstimatedRows = Num(el, "StatementEstRows"),
            Root = root,
            Warnings = ParseWarnings(plan.Element(Ns + "Warnings")),
            MissingIndexes = ParseMissingIndexes(plan.Element(Ns + "MissingIndexes")),
            MemoryGrant = grant,
            DegreeOfParallelism = (int?)Num(plan, "DegreeOfParallelism"),
            NonParallelReason = (string?)plan.Attribute("NonParallelPlanReason"),
            CompileTimeMs = (long?)Num(plan, "CompileTime"),
            OptimizationLevel = (string?)el.Attribute("StatementOptmLevel"),
        };
    }

    private static PlanOperator ParseOperator(XElement rel, double statementCost)
    {
        var op = rel.Elements().FirstOrDefault(e => !Meta.Contains(e.Name.LocalName));
        var children = op is null ? [] : op.Elements(Ns + "RelOp").Select(c => ParseOperator(c, statementCost)).ToList();
        var subtree = Num(rel, "EstimatedTotalSubtreeCost") ?? 0;
        // The subtree includes the children's; what is left is this operator's own work. Rounding in the
        // plan can leave it a hair below zero, and a parallel plan can price a child above its parent.
        var own = Math.Max(0, subtree - children.Sum(c => c.SubtreeCost));
        var percent = statementCost > 0 ? Math.Min(100, own / statementCost * 100) : 0;
        var counters = rel.Element(Ns + "RunTimeInformation")?.Elements(Ns + "RunTimeCountersPerThread").ToList();

        var result = new PlanOperator
        {
            NodeId = (int)(Num(rel, "NodeId") ?? 0),
            PhysicalOp = (string?)rel.Attribute("PhysicalOp") ?? "",
            LogicalOp = (string?)rel.Attribute("LogicalOp") ?? (string?)rel.Attribute("PhysicalOp") ?? "",
            EstimatedRows = Num(rel, "EstimateRows") ?? 0,
            EstimatedRowsRead = Num(rel, "EstimatedRowsRead"),
            EstimatedExecutions = 1 + (Num(rel, "EstimateRebinds") ?? 0) + (Num(rel, "EstimateRewinds") ?? 0),
            SubtreeCost = subtree,
            OwnCost = own,
            CostPercent = percent,
            EstimatedIo = Num(rel, "EstimateIO") ?? 0,
            EstimatedCpu = Num(rel, "EstimateCPU") ?? 0,
            AvgRowSize = (int?)Num(rel, "AvgRowSize"),
            Parallel = (string?)rel.Attribute("Parallel") is "1" or "true",
            ExecutionMode = (string?)rel.Attribute("EstimatedExecutionMode"),
            Object = ParseObject(op?.Element(Ns + "Object")),
            Predicates = op is null ? [] : ParsePredicates(op),
            Output = rel.Element(Ns + "OutputList")?.Elements(Ns + "ColumnReference").Select(Column).ToList() ?? [],
            Warnings = ParseWarnings(rel.Element(Ns + "Warnings")),
            Children = children,
        };
        return counters is { Count: > 0 } ? WithCounters(result, counters) : result;
    }

    // Parallel operators report once per thread: rows, executions, CPU and reads add up, and the time
    // is that of the slowest thread.
    private static PlanOperator WithCounters(PlanOperator op, List<XElement> threads)
    {
        long Sum(string name) => threads.Sum(t => (long)(Num(t, name) ?? 0));
        long? SumIfAny(string name) => threads.Any(t => t.Attribute(name) is not null) ? Sum(name) : null;
        return op with
        {
            ActualRows = Sum("ActualRows"),
            ActualRowsRead = SumIfAny("ActualRowsRead"),
            ActualExecutions = Sum("ActualExecutions"),
            ActualElapsedMs = threads.Max(t => (long)(Num(t, "ActualElapsedms") ?? 0)),
            ActualCpuMs = Sum("ActualCPUms"),
            ActualLogicalReads = Sum("ActualLogicalReads"),
            ActualPhysicalReads = Sum("ActualPhysicalReads"),
            ActualThreads = threads.Count,
        };
    }

    private static PlanObject? ParseObject(XElement? o) => o is null ? null : new PlanObject(
        (string?)o.Attribute("Database"), (string?)o.Attribute("Schema"), (string?)o.Attribute("Table"),
        (string?)o.Attribute("Index"), (string?)o.Attribute("Alias"));

    private static MemoryGrant? ParseGrant(XElement? g)
    {
        if (g is null) return null;
        long? requested = (long?)Num(g, "RequestedMemory"), granted = (long?)Num(g, "GrantedMemory"),
            used = (long?)Num(g, "MaxUsedMemory"), desired = (long?)Num(g, "SerialDesiredMemory"), wait = (long?)Num(g, "GrantWaitTime");
        if ((requested ?? 0) == 0 && (granted ?? 0) == 0 && (desired ?? 0) == 0) return null;
        return new MemoryGrant(requested, granted, used, desired, wait);
    }

    private static List<PlanWarning> ParseWarnings(XElement? w)
    {
        var list = new List<PlanWarning>();
        if (w is null) return list;
        foreach (var a in w.Attributes())
        {
            if (a.Value is not ("1" or "true")) continue;
            list.Add(a.Name.LocalName switch
            {
                "NoJoinPredicate" => new PlanWarning(PlanWarningKind.MissingJoinPredicate, "No join predicate: every row of one side is paired with every row of the other."),
                "SpatialGuess" => new PlanWarning(PlanWarningKind.Other, "The estimate for a spatial predicate is a guess."),
                "UnmatchedIndexes" => new PlanWarning(PlanWarningKind.Other, "A filtered index could not be used because the query is parameterized."),
                var other => new PlanWarning(PlanWarningKind.Other, other),
            });
        }
        foreach (var e in w.Elements())
        {
            switch (e.Name.LocalName)
            {
                case "PlanAffectingConvert":
                    list.Add(new PlanWarning(PlanWarningKind.ImplicitConversion,
                        $"{(string?)e.Attribute("ConvertIssue") ?? "Conversion"} affected: {(string?)e.Attribute("Expression")}"));
                    break;
                case "ColumnsWithNoStatistics":
                    list.Add(new PlanWarning(PlanWarningKind.NoStatistics, "No statistics on " + ColumnList(e)));
                    break;
                case "ColumnsWithStaleStatistics":
                    list.Add(new PlanWarning(PlanWarningKind.StaleStatistics, "Stale statistics on " + ColumnList(e)));
                    break;
                case "SpillToTempDb":
                    list.Add(new PlanWarning(PlanWarningKind.Spill, $"Spilled to tempdb (level {(string?)e.Attribute("SpillLevel") ?? "?"}, {(string?)e.Attribute("SpilledThreadCount") ?? "?"} thread(s))."));
                    break;
                case "SortSpillDetails" or "HashSpillDetails" or "ExchangeSpillDetails":
                    list.Add(new PlanWarning(PlanWarningKind.Spill,
                        $"{e.Name.LocalName.Replace("Details", "")}: granted {(string?)e.Attribute("GrantedMemoryKb") ?? "?"} KB, used {(string?)e.Attribute("UsedMemoryKb") ?? "?"} KB, "
                        + $"{(string?)e.Attribute("WritesToTempDb") ?? "?"} pages written to tempdb."));
                    break;
                case "Wait":
                    list.Add(new PlanWarning(PlanWarningKind.Wait, $"Waited {(string?)e.Attribute("WaitTime") ?? "?"} ms for {(string?)e.Attribute("WaitType") ?? "a resource"}."));
                    break;
                case "MemoryGrantWarning":
                    list.Add(new PlanWarning(PlanWarningKind.MemoryGrant,
                        $"{(string?)e.Attribute("GrantWarningKind") ?? "Memory grant"}: requested {(string?)e.Attribute("RequestedMemory") ?? "?"} KB, "
                        + $"granted {(string?)e.Attribute("GrantedMemory") ?? "?"} KB, used {(string?)e.Attribute("MaxUsedMemory") ?? "?"} KB."));
                    break;
                default:
                    list.Add(new PlanWarning(PlanWarningKind.Other, e.Name.LocalName));
                    break;
            }
        }
        return list;
    }

    private static string ColumnList(XElement e) => string.Join(", ", e.Elements(Ns + "ColumnReference").Select(Column));

    private static List<MissingIndex> ParseMissingIndexes(XElement? m)
    {
        var list = new List<MissingIndex>();
        if (m is null) return list;
        foreach (var group in m.Elements(Ns + "MissingIndexGroup"))
        {
            var impact = Num(group, "Impact") ?? 0;
            foreach (var index in group.Elements(Ns + "MissingIndex"))
            {
                List<string> Columns(string usage) =>
                    [.. index.Elements(Ns + "ColumnGroup").Where(g => (string?)g.Attribute("Usage") == usage)
                        .SelectMany(g => g.Elements(Ns + "Column")).Select(c => (string?)c.Attribute("Name") ?? "")];
                list.Add(new MissingIndex(impact, (string?)index.Attribute("Database") ?? "", (string?)index.Attribute("Schema") ?? "",
                    (string?)index.Attribute("Table") ?? "", Columns("EQUALITY"), Columns("INEQUALITY"), Columns("INCLUDE")));
            }
        }
        return list;
    }

    private static List<string> ParsePredicates(XElement op)
    {
        var lines = new List<string>();
        foreach (var seek in op.Element(Ns + "SeekPredicates")?.Elements() ?? [])
        {
            foreach (var keys in seek.Elements(Ns + "SeekKeys"))
            {
                foreach (var range in keys.Elements())
                {
                    var scan = (string?)range.Attribute("ScanType") ?? "EQ";
                    var columns = range.Element(Ns + "RangeColumns")?.Elements(Ns + "ColumnReference").Select(Column).ToList() ?? [];
                    var values = range.Element(Ns + "RangeExpressions")?.Elements(Ns + "ScalarOperator").Select(s => (string?)s.Attribute("ScalarString") ?? "").ToList() ?? [];
                    // StartRange and EndRange say which side of the range they bound; the operator is the same word.
                    for (var i = 0; i < columns.Count; i++)
                        lines.Add($"Seek: {columns[i]} {CompareSymbol(scan)} {(i < values.Count ? values[i] : "?")}");
                }
            }
            // Older plans spell a seek as <SeekPredicate><Prefix>… without the SeekKeys wrapper.
            if (seek.Name.LocalName == "SeekPredicate")
                foreach (var s in seek.Descendants(Ns + "ScalarOperator").Take(1)) lines.Add("Seek: " + (string?)s.Attribute("ScalarString"));
        }
        AddScalar(lines, op, "Predicate", "Predicate");
        AddScalar(lines, op, "ProbeResidual", "Probe residual");
        AddScalar(lines, op, "Residual", "Residual");
        AddScalar(lines, op, "PassThru", "Pass through");
        AddColumns(lines, op, "HashKeysBuild", "Hash keys (build)");
        AddColumns(lines, op, "HashKeysProbe", "Hash keys (probe)");
        AddColumns(lines, op, "OuterReferences", "Outer references");
        AddColumns(lines, op, "InnerSideJoinColumns", "Inner side join columns");
        AddColumns(lines, op, "OuterSideJoinColumns", "Outer side join columns");
        return lines;
    }

    private static void AddScalar(List<string> lines, XElement op, string element, string label)
    {
        if (op.Element(Ns + element)?.Element(Ns + "ScalarOperator") is { } s && (string?)s.Attribute("ScalarString") is { Length: > 0 } text)
            lines.Add($"{label}: {text}");
    }

    private static void AddColumns(List<string> lines, XElement op, string element, string label)
    {
        if (op.Element(Ns + element) is { } e && ColumnList(e) is { Length: > 0 } list) lines.Add($"{label}: {list}");
    }

    private static string CompareSymbol(string scanType) => scanType switch
    {
        "EQ" => "=", "GE" => ">=", "GT" => ">", "LE" => "<=", "LT" => "<", "NE" => "<>", var other => other,
    };

    private static string Column(XElement c)
    {
        var name = (string?)c.Attribute("Column") ?? "";
        var owner = (string?)c.Attribute("Alias") ?? (string?)c.Attribute("Table");
        var bracketed = name.StartsWith('@') ? name : $"[{name}]";
        return string.IsNullOrEmpty(owner) ? bracketed : $"{owner}.{bracketed}";
    }

    private static double? Num(XElement el, string attribute) =>
        double.TryParse((string?)el.Attribute(attribute), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : null;
}
