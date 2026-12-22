using System.Collections.Immutable;

using ConsoleForge.Core;

using Kiln.Data.Plans;

namespace Kiln.Plans;

/// <summary>
/// The Plan tab of one buffer: the plans of its last run, as a tree with a cursor. A pure value like the
/// explorer's: <c>Update</c> folds plan XML and keys into it.
/// </summary>
internal sealed record PlanState
{
    /// <summary>The plans of the run, in the order the server sent them.</summary>
    public ImmutableList<PlanDocument> Documents { get; init; } = [];

    /// <summary>One root per statement.</summary>
    public IReadOnlyList<TreeNode> Roots { get; init; } = [];

    /// <summary>Expansion, selection and scroll.</summary>
    public TreeState Nav { get; init; } = new();

    /// <summary>What each node id stands for.</summary>
    public ImmutableDictionary<string, PlanRef> Refs { get; init; } = ImmutableDictionary<string, PlanRef>.Empty.WithComparers(StringComparer.Ordinal);

    /// <summary>First line of the details panel in view; the panel scrolls when the node has more to say than fits.</summary>
    public int DetailScroll { get; init; }

    /// <summary>Rows the tree shows at once, from layout.</summary>
    public int Viewport { get; init; }

    /// <summary>Whether there is a plan to show.</summary>
    public bool HasPlan => Roots.Count > 0;

    /// <summary>Statements across all documents.</summary>
    public int StatementCount => Documents.Sum(d => d.Statements.Count);

    /// <summary>Whether the plans carry runtime counters.</summary>
    public bool IsActual => Documents.Any(d => d.Statements.Any(s => s.IsActual));

    /// <summary>What the cursor is on.</summary>
    public PlanRef? Selected => Nav.SelectedId is { } id ? Refs.GetValueOrDefault(id) : null;

    /// <summary>The XML of the plan the cursor is in, or of the first when there is no cursor.</summary>
    public string? SelectedXml => Selected is { } s ? Documents[s.Document].Xml : Documents.FirstOrDefault()?.Xml;

    /// <summary>The plan with <paramref name="document"/> added. Everything is open, and the cursor stays where it was or starts on the first statement.</summary>
    public PlanState Added(PlanDocument document)
    {
        var documents = Documents.Add(document);
        var (roots, refs) = PlanTree.Build(documents);
        var selected = Nav.SelectedId is { } id && refs.ContainsKey(id) ? id : roots.FirstOrDefault()?.Id;
        var nav = new TreeState(refs.Keys, selected).WithViewport(Viewport, roots);
        return this with { Documents = documents, Roots = roots, Refs = refs.ToImmutableDictionary(StringComparer.Ordinal), Nav = nav };
    }

    /// <summary>Applies a tree key; the same state when it does nothing.</summary>
    public PlanState HandleKey(KeyMsg key)
    {
        var (nav, _) = Nav.HandleKey(key, Roots);
        if (ReferenceEquals(nav, Nav)) return this;
        // A new node has its own text: start it from the top.
        return this with { Nav = nav, DetailScroll = nav.SelectedId == Nav.SelectedId ? DetailScroll : 0 };
    }

    /// <summary>The details scrolled by <paramref name="delta"/> lines, kept within the <paramref name="lines"/> there are when <paramref name="rows"/> show at once.</summary>
    public PlanState ScrolledDetails(int delta, int lines, int rows) =>
        this with { DetailScroll = Math.Clamp(DetailScroll + delta, 0, Math.Max(0, lines - rows)) };

    /// <summary>Layout reported the tree's room.</summary>
    public PlanState WithViewport(int rows) =>
        rows == Viewport ? this : this with { Viewport = rows, Nav = Nav.WithViewport(rows, Roots) };

    /// <summary>The first missing index of the statement the cursor is in, or null.</summary>
    public (PlanStatement Statement, MissingIndex Index)? MissingIndex =>
        Selected?.Statement is { MissingIndexes.Count: > 0 } s ? (s, s.MissingIndexes[0]) : null;
}
