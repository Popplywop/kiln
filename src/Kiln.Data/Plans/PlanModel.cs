namespace Kiln.Data.Plans;

/// <summary>What a plan warning is about, which decides how it is described and marked.</summary>
public enum PlanWarningKind
{
    /// <summary>A conversion that changes the plan or the estimate (<c>PlanAffectingConvert</c>).</summary>
    ImplicitConversion,

    /// <summary>A join with no predicate: every row meets every row.</summary>
    MissingJoinPredicate,

    /// <summary>A sort or hash wrote to tempdb because its memory grant was too small.</summary>
    Spill,

    /// <summary>The optimizer had no statistics on a column it filtered or joined by.</summary>
    NoStatistics,

    /// <summary>The statistics it used are stale.</summary>
    StaleStatistics,

    /// <summary>The memory grant was far too big, or too small.</summary>
    MemoryGrant,

    /// <summary>The query waited, for example for a memory grant.</summary>
    Wait,

    /// <summary>Any other warning the plan carries.</summary>
    Other,
}

/// <summary>One warning of a plan, statement or operator.</summary>
/// <param name="Kind">What it is about.</param>
/// <param name="Text">A sentence for the details panel.</param>
public sealed record PlanWarning(PlanWarningKind Kind, string Text);

/// <summary>A table or index an operator reads or writes.</summary>
/// <param name="Database">Bracketed database, or null.</param>
/// <param name="Schema">Bracketed schema, or null.</param>
/// <param name="Table">Bracketed table, or null (a function, a temporary object).</param>
/// <param name="Index">Bracketed index, or null for a heap or a non-index operator.</param>
/// <param name="Alias">Bracketed alias used in the query, or null.</param>
public sealed record PlanObject(string? Database, string? Schema, string? Table, string? Index, string? Alias)
{
    /// <summary><c>[Schema].[Table].[Index]</c>, the parts that exist.</summary>
    public string Name => string.Join('.', new[] { Schema, Table, Index }.Where(p => !string.IsNullOrEmpty(p)));
}

/// <summary>An index the optimizer would have liked to have.</summary>
/// <param name="Impact">Percent the optimizer expects the statement to improve by.</param>
/// <param name="Database">Bracketed database.</param>
/// <param name="Schema">Bracketed schema.</param>
/// <param name="Table">Bracketed table.</param>
/// <param name="Equality">Key columns compared with equality, bracketed.</param>
/// <param name="Inequality">Key columns compared with a range, bracketed.</param>
/// <param name="Include">Columns to include, bracketed.</param>
public sealed record MissingIndex(
    double Impact, string Database, string Schema, string Table,
    IReadOnlyList<string> Equality, IReadOnlyList<string> Inequality, IReadOnlyList<string> Include)
{
    /// <summary>The <c>CREATE INDEX</c> that would add it, for the database in use.</summary>
    public string CreateStatement
    {
        get
        {
            var keys = Equality.Concat(Inequality).ToList();
            var name = "IX_" + Strip(Table) + "_" + string.Join('_', keys.Concat(Include.Count > 0 ? ["Inc"] : []).Select(Strip));
            if (name.Length > 128) name = name[..128];
            var sql = $"CREATE NONCLUSTERED INDEX [{name}]\nON {(Schema.Length > 0 ? Schema + "." : "")}{Table} ({string.Join(", ", keys)})";
            if (Include.Count > 0) sql += $"\nINCLUDE ({string.Join(", ", Include)})";
            return sql;
        }
    }

    private static string Strip(string bracketed) => bracketed.Trim('[', ']').Replace(' ', '_');
}

/// <summary>The memory the server granted a statement, in kilobytes.</summary>
/// <param name="RequestedKb">What it asked for, if known.</param>
/// <param name="GrantedKb">What it got.</param>
/// <param name="MaxUsedKb">The most it used; actual plans only.</param>
/// <param name="DesiredKb">What the optimizer wanted.</param>
/// <param name="WaitMs">How long it waited for the grant.</param>
public sealed record MemoryGrant(long? RequestedKb, long? GrantedKb, long? MaxUsedKb, long? DesiredKb, long? WaitMs);

/// <summary>One operator of a plan and everything under it.</summary>
public sealed record PlanOperator
{
    /// <summary>Id of the operator within its statement.</summary>
    public required int NodeId { get; init; }

    /// <summary>The operator that runs, such as <c>Clustered Index Scan</c> or <c>Hash Match</c>.</summary>
    public required string PhysicalOp { get; init; }

    /// <summary>What it does logically, such as <c>Inner Join</c>; equal to <see cref="PhysicalOp"/> for scans and seeks.</summary>
    public required string LogicalOp { get; init; }

    /// <summary>Rows the optimizer expects out per execution.</summary>
    public double EstimatedRows { get; init; }

    /// <summary>Rows it expects to read, when that differs from the rows out (a scan with a residual predicate).</summary>
    public double? EstimatedRowsRead { get; init; }

    /// <summary>Executions it expects: rebinds and rewinds plus the first.</summary>
    public double EstimatedExecutions { get; init; } = 1;

    /// <summary>Optimizer cost of this operator and everything under it.</summary>
    public double SubtreeCost { get; init; }

    /// <summary>Optimizer cost of this operator alone: the subtree less its children's subtrees, never below zero.</summary>
    public double OwnCost { get; init; }

    /// <summary>Own cost as a percentage of the statement's total, 0 to 100.</summary>
    public double CostPercent { get; init; }

    /// <summary>I/O part of the operator's own estimated cost.</summary>
    public double EstimatedIo { get; init; }

    /// <summary>CPU part of the operator's own estimated cost.</summary>
    public double EstimatedCpu { get; init; }

    /// <summary>Estimated average row size in bytes.</summary>
    public int? AvgRowSize { get; init; }

    /// <summary>Whether it runs in parallel.</summary>
    public bool Parallel { get; init; }

    /// <summary><c>Row</c> or <c>Batch</c>.</summary>
    public string? ExecutionMode { get; init; }

    /// <summary>The table or index it works on, or null.</summary>
    public PlanObject? Object { get; init; }

    /// <summary>Rows it returned, summed over threads; null in an estimated plan.</summary>
    public long? ActualRows { get; init; }

    /// <summary>Rows it read, summed over threads, when the plan says.</summary>
    public long? ActualRowsRead { get; init; }

    /// <summary>Times it ran, summed over threads; null in an estimated plan.</summary>
    public long? ActualExecutions { get; init; }

    /// <summary>Elapsed milliseconds: the longest of its threads.</summary>
    public long? ActualElapsedMs { get; init; }

    /// <summary>CPU milliseconds, summed over threads.</summary>
    public long? ActualCpuMs { get; init; }

    /// <summary>Logical reads, summed over threads.</summary>
    public long? ActualLogicalReads { get; init; }

    /// <summary>Physical reads, summed over threads.</summary>
    public long? ActualPhysicalReads { get; init; }

    /// <summary>Threads that reported counters.</summary>
    public int? ActualThreads { get; init; }

    /// <summary>Seek predicates, then residual and join predicates, each as one line.</summary>
    public IReadOnlyList<string> Predicates { get; init; } = [];

    /// <summary>Output columns.</summary>
    public IReadOnlyList<string> Output { get; init; } = [];

    /// <summary>Warnings on this operator.</summary>
    public IReadOnlyList<PlanWarning> Warnings { get; init; } = [];

    /// <summary>The operators feeding this one.</summary>
    public IReadOnlyList<PlanOperator> Children { get; init; } = [];

    /// <summary>Whether the plan carries runtime counters for it.</summary>
    public bool HasActual => ActualRows is not null;

    /// <summary>Rows the optimizer expected over all executions, to set against <see cref="ActualRows"/>.</summary>
    public double EstimatedRowsAllExecutions => EstimatedRows * EstimatedExecutions;

    /// <summary>
    /// Actual over estimated rows (both over all executions), or null without runtime counters. An estimate
    /// below one row counts as one, so a correctly guessed empty result is a ratio of 1 and not a division by zero.
    /// </summary>
    public double? EstimateRatio => ActualRows is { } a ? a / Math.Max(1, EstimatedRowsAllExecutions) : null;

    /// <summary>
    /// Whether the estimate was far enough off to matter: ten times too high or too low, and at least
    /// <see cref="MinRowsForBadEstimate"/> rows on the larger side so that 1 against 12 does not count.
    /// </summary>
    public bool BadEstimate
    {
        get
        {
            if (ActualRows is not { } a) return false;
            var e = EstimatedRowsAllExecutions;
            var big = Math.Max(a, e);
            if (big < MinRowsForBadEstimate) return false;
            var small = Math.Max(1, Math.Min(a, e));
            return big / small >= BadEstimateFactor;
        }
    }

    /// <summary>Factor between estimate and actual from which an estimate is called bad.</summary>
    public const double BadEstimateFactor = 10;

    /// <summary>Rows the larger of the two must reach for <see cref="BadEstimate"/>.</summary>
    public const long MinRowsForBadEstimate = 100;

    /// <summary>Own cost share from which an operator is called expensive.</summary>
    public const double ExpensivePercent = 25;

    /// <summary>Whether the operator takes at least <see cref="ExpensivePercent"/> of the statement.</summary>
    public bool Expensive => CostPercent >= ExpensivePercent;

    /// <summary>This operator and every one under it, parents first.</summary>
    public IEnumerable<PlanOperator> Descendants()
    {
        yield return this;
        foreach (var child in Children)
            foreach (var d in child.Descendants()) yield return d;
    }
}

/// <summary>One statement of a plan.</summary>
public sealed record PlanStatement
{
    /// <summary>Position among the statements of its plan document, 0-based.</summary>
    public required int Index { get; init; }

    /// <summary>The statement's text as the plan holds it.</summary>
    public required string Text { get; init; }

    /// <summary>Kind, for example <c>SELECT</c> or <c>UPDATE</c>.</summary>
    public string? Type { get; init; }

    /// <summary>Optimizer cost of the whole statement.</summary>
    public double Cost { get; init; }

    /// <summary>Rows the optimizer expects it to return.</summary>
    public double? EstimatedRows { get; init; }

    /// <summary>The top operator, or null for a statement that has none.</summary>
    public PlanOperator? Root { get; init; }

    /// <summary>Warnings of the plan as a whole, such as a conversion in the predicate.</summary>
    public IReadOnlyList<PlanWarning> Warnings { get; init; } = [];

    /// <summary>Indexes the optimizer would have liked.</summary>
    public IReadOnlyList<MissingIndex> MissingIndexes { get; init; } = [];

    /// <summary>The memory grant, when the plan has one.</summary>
    public MemoryGrant? MemoryGrant { get; init; }

    /// <summary>Degree of parallelism of an actual plan; null when the plan does not say.</summary>
    public int? DegreeOfParallelism { get; init; }

    /// <summary>Why the plan is serial, when it says.</summary>
    public string? NonParallelReason { get; init; }

    /// <summary>Optimizer compile time in milliseconds.</summary>
    public long? CompileTimeMs { get; init; }

    /// <summary>The optimizer's level of effort: <c>TRIVIAL</c> or <c>FULL</c>.</summary>
    public string? OptimizationLevel { get; init; }

    /// <summary>Whether the plan carries runtime counters.</summary>
    public bool IsActual => Root?.Descendants().Any(o => o.HasActual) == true;

    /// <summary>Whether any operator runs in parallel.</summary>
    public bool IsParallel => Root?.Descendants().Any(o => o.Parallel) == true;

    /// <summary>Every warning of the statement and its operators.</summary>
    public IEnumerable<PlanWarning> AllWarnings => Warnings.Concat(Root?.Descendants().SelectMany(o => o.Warnings) ?? []);
}

/// <summary>One showplan XML document: a batch's plan, or one statement's plan from an actual run.</summary>
/// <param name="Xml">The XML as the server sent it.</param>
/// <param name="Statements">Statements that have a plan.</param>
/// <param name="ServerBuild">Build of the server that made it, or null.</param>
public sealed record PlanDocument(string Xml, IReadOnlyList<PlanStatement> Statements, string? ServerBuild);
