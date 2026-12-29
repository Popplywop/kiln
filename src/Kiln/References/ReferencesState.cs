using System.Collections.Immutable;

using ConsoleForge.Core;
using ConsoleForge.Styling;

using Kiln.Data.Catalog;
using Kiln.Data.References;

namespace Kiln.References;

/// <summary>The lines around a reference, coloured.</summary>
/// <param name="Lines">The lines.</param>
/// <param name="FirstLine">1-based number of the first of them in the module's text.</param>
internal sealed record ReferenceCode(IReadOnlyList<StyledText> Lines, int FirstLine);

/// <summary>Where the name is in the line of a reference, as shown; nowhere when its length is 0.</summary>
internal readonly record struct ReferenceMatch(int Start, int Length);

/// <summary>A reference with the code it is in, when that has been read, and where the name is in its line.</summary>
internal sealed record FoundReference(ObjectReference Reference, ReferenceCode? Code = null, ReferenceMatch Match = default);

/// <summary>How far the search for one object's references is.</summary>
internal enum SearchStatus
{
    /// <summary>More may come.</summary>
    Running,

    /// <summary>These are all.</summary>
    Done,

    /// <summary>The user stopped it.</summary>
    Stopped,

    /// <summary>It ended with an error.</summary>
    Failed,

    /// <summary>It has not been asked for.</summary>
    Waiting,
}

/// <summary>The references of one object in one direction: what is under a node of the tree that has been opened.</summary>
/// <param name="Id">Tells the search's messages from those of others.</param>
/// <param name="Target">The object.</param>
/// <param name="Direction">Which way.</param>
internal sealed record ReferenceSearch(int Id, ReferenceObject Target, ReferenceDirection Direction)
{
    /// <summary>How far it is.</summary>
    public SearchStatus Status { get; init; }

    /// <summary>It looks through the other databases of the server, not the object's own.</summary>
    public bool Elsewhere { get; init; }

    /// <summary>For one of the other databases, which it is in now: <c>Sales (2 of 7)</c>.</summary>
    public string? Progress { get; init; }

    /// <summary>What it has found, in the order it came.</summary>
    public ImmutableList<FoundReference> Found { get; init; } = [];

    /// <summary>What it says of itself at the end.</summary>
    public ReferencesSearched? End { get; init; }

    /// <summary>Why it failed.</summary>
    public string? Error { get; init; }

    /// <summary>
    /// What to list. The catalog says that a module refers to the object and its text says where, so the catalog's word for it goes
    /// once the text has been read; what the text cannot show (an encrypted module, a foreign key) stays.
    /// </summary>
    public IReadOnlyList<FoundReference> Listed
    {
        get
        {
            var located = Found.Where(f => f.Reference.Source is ReferenceSource.Code or ReferenceSource.Dynamic).Select(f => f.Reference.Object.Identity).ToHashSet();
            return [.. Found.Where(f => f.Reference is not { Source: ReferenceSource.Catalog, Code: null } || !located.Contains(f.Reference.Object.Identity))];
        }
    }
}

/// <summary>What a node of the tree stands for.</summary>
/// <param name="Search">The search it is part of: for a root, its own.</param>
/// <param name="Found">The reference, or null for a root or a group.</param>
/// <param name="Repeats">The object is one of those above it, so it is not followed again.</param>
internal sealed record ReferenceNode(ReferenceSearch Search, FoundReference? Found = null, bool Repeats = false);

/// <summary>
/// The References tab of one buffer: what refers to an object and what it uses, as a tree whose objects open onto their own
/// references. A pure value like the plan's: <c>Update</c> folds what the searches find and keys into it, and the searches that
/// are <see cref="SearchStatus.Running"/> are the subscriptions there are.
/// </summary>
internal sealed record ReferencesState
{
    /// <summary>Node ids of the roots. The last one's search only starts when it is opened: it reads through every database.</summary>
    internal const string ReferencedBy = "in", Uses = "out", Elsewhere = "far";

    /// <summary>The object that was asked about, or null before anything was.</summary>
    public ReferenceObject? Target { get; init; }

    /// <summary>The server it is on.</summary>
    public string? ServerKey { get; init; }

    /// <summary>What reads that server.</summary>
    public CatalogClient? Catalog { get; init; }

    /// <summary>The searches there have been, by the node whose children they are.</summary>
    public ImmutableDictionary<string, ReferenceSearch> Searches { get; init; } = ImmutableDictionary<string, ReferenceSearch>.Empty;

    /// <summary>The next search's id. It goes on when another object is asked about, so a late message is never taken for a new search's.</summary>
    public int NextSearch { get; init; } = 1;

    /// <summary>The question the user is waiting for: the answer to an older one is dropped.</summary>
    public int Asked { get; init; }

    /// <summary>The roots.</summary>
    public IReadOnlyList<TreeNode> Roots { get; init; } = [];

    /// <summary>Expansion, selection and scroll.</summary>
    public TreeState Nav { get; init; } = new();

    /// <summary>What each node id stands for.</summary>
    public ImmutableDictionary<string, ReferenceNode> Nodes { get; init; } = ImmutableDictionary<string, ReferenceNode>.Empty;

    /// <summary>Lines the code is scrolled from where it shows the reference.</summary>
    public int CodeScroll { get; init; }

    /// <summary>Rows the tree shows at once, from layout.</summary>
    public int Viewport { get; init; }

    /// <summary>Whether there is anything to show a tab for.</summary>
    public bool HasTarget => Target is not null;

    /// <summary>The searches still going.</summary>
    public IEnumerable<ReferenceSearch> Running => Searches.Values.Where(s => s.Status == SearchStatus.Running);

    /// <summary>Whether any search is still going.</summary>
    public bool Searching => Running.Any();

    /// <summary>What the cursor is on.</summary>
    public ReferenceNode? Selected => Nav.SelectedId is { } id ? Nodes.GetValueOrDefault(id) : null;

    /// <summary>A tab for <paramref name="target"/>, with both of its searches started.</summary>
    public ReferencesState For(ReferenceObject target, string? serverKey, CatalogClient catalog)
    {
        var searches = ImmutableDictionary<string, ReferenceSearch>.Empty
            .Add(ReferencedBy, new ReferenceSearch(NextSearch, target, ReferenceDirection.ReferencedBy))
            .Add(Uses, new ReferenceSearch(NextSearch + 1, target, ReferenceDirection.Uses));
        return new ReferencesState
        {
            Target = target,
            ServerKey = serverKey,
            Catalog = catalog,
            Asked = Asked,
            NextSearch = NextSearch + 2,
            Searches = searches,
            Viewport = Viewport,
            Nav = new TreeState([ReferencedBy, Uses], ReferencedBy) with { Loading = [ReferencedBy, Uses], ViewportHeight = Viewport },
        }.Rebuilt();
    }

    /// <summary>What search <paramref name="id"/> found, added; the same state when that search is over or gone.</summary>
    public ReferencesState Added(int id, IReadOnlyList<FoundReference> found) => Changed(id, s => s with { Found = s.Found.AddRange(found) });

    /// <summary>Search <paramref name="id"/> has come to another database.</summary>
    public ReferencesState Reached(int id, string progress) => Changed(id, s => s with { Progress = progress });

    /// <summary>Search <paramref name="id"/> came to its end.</summary>
    public ReferencesState Ended(int id, ReferencesSearched? end, string? error) =>
        Changed(id, s => s with { Status = error is null ? SearchStatus.Done : SearchStatus.Failed, End = end, Error = error });

    /// <summary>Every search stopped where it is.</summary>
    public ReferencesState Stopped() =>
        Searching ? (this with { Searches = Searches.ToImmutableDictionary(s => s.Key, s => s.Value.Status == SearchStatus.Running ? s.Value with { Status = SearchStatus.Stopped } : s.Value) }).Rebuilt() : this;

    private ReferencesState Changed(int id, Func<ReferenceSearch, ReferenceSearch> change)
    {
        foreach (var (node, search) in Searches)
            if (search.Id == id && search.Status == SearchStatus.Running) return (this with { Searches = Searches.SetItem(node, change(search)) }).Rebuilt();
        return this;
    }

    /// <summary>Applies a tree key; opening an object whose references are not known yet starts the search for them.</summary>
    public ReferencesState HandleKey(KeyMsg key)
    {
        var (nav, load) = Nav.HandleKey(key, Roots);
        if (ReferenceEquals(nav, Nav)) return this;
        // Another reference has its own code: show that from where it is.
        var next = this with { Nav = nav, CodeScroll = nav.SelectedId == Nav.SelectedId ? CodeScroll : 0 };
        if (load is null || Searches.ContainsKey(load) || Nodes.GetValueOrDefault(load) is not { } node) return next;
        ReferenceSearch search;
        if (load == Elsewhere) search = new ReferenceSearch(NextSearch, Target!, ReferenceDirection.ReferencedBy) { Elsewhere = true };
        else if (node.Found is { } found) search = new ReferenceSearch(NextSearch, found.Reference.Object, node.Search.Direction);
        else return next;
        return (next with { Searches = Searches.Add(load, search), NextSearch = NextSearch + 1 }).Rebuilt();
    }

    /// <summary>Layout reported the tree's room.</summary>
    public ReferencesState WithViewport(int rows) => rows == Viewport ? this : this with { Viewport = rows, Nav = Nav.WithViewport(rows, Roots) };

    // ── The tree ─────────────────────────────────────────────────────────────

    private ReferencesState Rebuilt()
    {
        var (roots, nodes, groups) = ReferenceTree.Build(Target!, Searches);
        // A group is open when it first appears; one the user closed stays closed.
        var nav = Nav.WithExpanded(groups.Where(g => !Nodes.ContainsKey(g)));
        foreach (var (id, search) in Searches)
            if (nav.IsLoading(id) && (search.Status != SearchStatus.Running || search.Found.Count > 0)) nav = nav.Loaded(id, roots);
        return this with { Roots = roots, Nodes = nodes, Nav = nav.WithRoots(roots) };
    }
}
