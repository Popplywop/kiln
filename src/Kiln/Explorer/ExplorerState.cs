using System.Collections.Immutable;
using System.Globalization;

using ConsoleForge.Core;

using Kiln.Views;

namespace Kiln.Explorer;

/// <summary>What an explorer operation produced: the next state, and the nodes whose children the app must now fetch.</summary>
/// <param name="State">The next state.</param>
/// <param name="Loads">Nodes just opened whose children are not loaded.</param>
internal readonly record struct ExplorerStep(ExplorerState State, IReadOnlyList<ExplorerNodeInfo> Loads)
{
    /// <summary>A step that asks for nothing.</summary>
    public static ExplorerStep Of(ExplorerState state) => new(state, []);
}

/// <summary>
/// The object explorer as a pure value: the tree, its expansion and selection (a framework
/// <see cref="TreeState"/>), what each node is, and the name filter. The model holds it, <c>Update</c> is the
/// only place it changes, and the server is only ever reached by the commands <c>Update</c> returns for the
/// loads this reports.
/// <para>
/// The filter narrows what is drawn, not what is held: <see cref="Roots"/> is the whole loaded tree and
/// <see cref="Shown"/> what the filter leaves of it. The tree widget and every key work on
/// <see cref="Shown"/>.
/// </para>
/// </summary>
internal sealed record ExplorerState
{
    /// <summary>Whether the tree has been built (it is built when the explorer is first shown with a server to ask).</summary>
    public bool Started { get; init; }

    /// <summary>Every loaded node.</summary>
    public IReadOnlyList<TreeNode> Roots { get; init; } = [];

    /// <summary>What the filter leaves of <see cref="Roots"/>: the same list while there is no filter.</summary>
    public IReadOnlyList<TreeNode> Shown { get; init; } = [];

    /// <summary>Expansion, selection and scroll, over <see cref="Shown"/>.</summary>
    public TreeState Nav { get; init; } = new();

    /// <summary>What each node id is.</summary>
    public ImmutableDictionary<string, ExplorerNodeInfo> Infos { get; init; } = ImmutableDictionary<string, ExplorerNodeInfo>.Empty;

    /// <summary>The database the editor is using, drawn in the accent colour (on <see cref="CurrentServer"/>).</summary>
    public string? Current { get; init; }

    /// <summary>The server the editor's buffer is on, marked when more than one server is shown.</summary>
    public string? CurrentServer { get; init; }

    /// <summary>Whether the tree has been built and has nodes to draw.</summary>
    public bool HasTree => Roots.Count > 0;

    /// <summary>The filter text as typed.</summary>
    public TextInputState Filter { get; init; } = new();

    /// <summary>Whether keys go to the filter line.</summary>
    public bool Filtering { get; init; }

    /// <summary>The filter, trimmed; empty for none.</summary>
    public string FilterText => Filter.Value.Trim();

    /// <summary>What the cursor is on.</summary>
    public ExplorerNodeInfo? Selected => Nav.SelectedId is { } id ? Infos.GetValueOrDefault(id) : null;

    /// <summary>The info for <paramref name="id"/>, if it is in the tree.</summary>
    public ExplorerNodeInfo? Info(string id) => Infos.GetValueOrDefault(id);

    // ── Building ─────────────────────────────────────────────────────────────

    /// <summary>
    /// The tree for <paramref name="server"/>, with the server and its Databases folder open and the
    /// databases requested.
    /// </summary>
    public static ExplorerStep Start(string server, string? current) => Start([(server, server)], server, current);

    /// <summary>The tree for <paramref name="servers"/> (key and label each), the editor's buffer being on <paramref name="currentServer"/>.</summary>
    public static ExplorerStep Start(IReadOnlyList<(string Key, string Label)> servers, string? currentServer, string? current) =>
        new ExplorerState { Started = true, Current = current, CurrentServer = currentServer }.Reconciled(servers);

    // ── Servers ──────────────────────────────────────────────────────────────

    /// <summary>The servers that have a root, in the order they were added: key and label.</summary>
    public IReadOnlyList<(string Key, string Label)> Servers =>
        [.. Roots.Select(r => Infos.GetValueOrDefault(r.Id)).Where(i => i is { Kind: ExplorerKind.Server }).Select(i => (i!.ServerKey!, i.Label))];

    /// <summary>
    /// Makes the roots exactly <paramref name="servers"/>: a server nobody uses any more loses its root (and
    /// whatever of it was loaded), a new one gets a root with its Databases folder open and requested, and a
    /// root keeps its place, expansion and what was loaded under it otherwise. The one in use is marked once
    /// there is more than one to tell apart.
    /// </summary>
    public ExplorerStep Reconciled(IReadOnlyList<(string Key, string Label)> servers)
    {
        var state = this;
        foreach (var root in Roots.ToList())
            if (Infos.GetValueOrDefault(root.Id) is { Kind: ExplorerKind.Server } info && servers.All(s => s.Key != info.ServerKey))
                state = state.Without(root.Id);

        var loads = new List<ExplorerNodeInfo>();
        foreach (var (key, label) in servers)
        {
            var existing = state.Roots.Select(r => state.Infos.GetValueOrDefault(r.Id)).FirstOrDefault(i => i is { Kind: ExplorerKind.Server } && i.ServerKey == key);
            if (existing is null)
            {
                var step = state.WithServer(key, label);
                state = step.State;
                loads.AddRange(step.Loads);
            }
            else if (existing.Label != label)
            {
                var renamed = existing with { Label = label };
                state = Reshown(state with { Infos = state.Infos.SetItem(existing.Id, renamed) }, TreeNode.Replace(state.Roots, existing.Id, n => n with { Label = label }));
            }
        }
        return new ExplorerStep(state.Marked(), loads);
    }

    private ExplorerStep WithServer(string key, string label)
    {
        var builder = Infos.ToBuilder();
        var root = ExplorerNodeInfo.ForServer(label, key).ToNode(builder, Current, CurrentServer);
        var first = Roots.Count == 0;
        var next = Reshown(this with { Infos = builder.ToImmutable() }, [.. Roots, root]);
        // The first root is where the cursor starts; a later one opens without taking it.
        next = next with { Nav = first ? new TreeState([root.Id], root.Id).WithViewport(Nav.ViewportHeight, next.Shown) : next.Nav.WithExpanded([root.Id]) };
        return next.Open(root.Children![0].Id);
    }

    private ExplorerState Without(string rootId)
    {
        var infos = Infos.RemoveRange(Infos.Keys.Where(id => id == rootId || id.StartsWith(rootId + '\u001f', StringComparison.Ordinal)));
        var nav = Nav with
        {
            Expanded = Nav.Expanded.Intersect(infos.Keys),
            Loading = Nav.Loading.Intersect(infos.Keys),
        };
        return Reshown(this with { Infos = infos, Nav = nav }, [.. Roots.Where(r => r.Id != rootId)]);
    }

    // With several servers the one the editor is on is in the accent colour and says so; with one there is nothing to tell apart.
    private ExplorerState Marked()
    {
        if (!Started) return this;
        var roots = Roots;
        var many = Servers.Count > 1;
        foreach (var root in Roots)
        {
            if (Infos.GetValueOrDefault(root.Id) is not { Kind: ExplorerKind.Server } info) continue;
            var active = many && info.ServerKey == CurrentServer;
            var detail = active ? "active" : null;
            ConsoleForge.Styling.Style? style = active ? Theming.Accent : null;
            if (root.Detail != detail || !Equals(root.Style, style))
                roots = TreeNode.Replace(roots, root.Id, n => n with { Detail = detail, Style = style });
        }
        return ReferenceEquals(roots, Roots) ? this : Reshown(this, roots);
    }

    // ── Keys and the tree ────────────────────────────────────────────────────

    /// <summary>Applies a tree key (arrows, Enter, Space, Page keys); a lazy node that opens is asked for.</summary>
    public ExplorerStep HandleKey(KeyMsg key)
    {
        var (nav, load) = Nav.HandleKey(key, Shown);
        return ReferenceEquals(nav, Nav) ? ExplorerStep.Of(this) : Requested(this with { Nav = nav }, load);
    }

    /// <summary>The viewport changed (layout reported the tree's region).</summary>
    public ExplorerState WithViewport(int rows) => this with { Nav = Nav.WithViewport(rows, Shown) };

    /// <summary>Opens a node, asking for its children if they are not there.</summary>
    public ExplorerStep Open(string id)
    {
        var (nav, load) = Nav.Expand(id, Shown);
        return Requested(this with { Nav = nav }, load);
    }

    private static ExplorerStep Requested(ExplorerState state, string? load) =>
        load is not null && state.Info(load) is { } info ? new ExplorerStep(state, [info]) : ExplorerStep.Of(state);

    // ── Answers from the server ──────────────────────────────────────────────

    /// <summary>
    /// The children of <paramref name="id"/> arrived. The node shows how many there are, and any of them
    /// that were open before a refresh are asked for again.
    /// </summary>
    public ExplorerStep Loaded(string id, IReadOnlyList<ExplorerNodeInfo> children)
    {
        // A late answer for a node that was closed, refreshed or is gone: Loading says whether anyone waits for it.
        if (!Nav.IsLoading(id) || Info(id) is not { } info) return ExplorerStep.Of(this);

        var infos = Infos.ToBuilder();
        var nodes = children.Select(c => c.ToNode(infos, Current, CurrentServer)).ToList();
        var roots = TreeNode.Replace(Roots, id, n => n with
        {
            Children = nodes,
            HasChildren = nodes.Count > 0,
            // Only a folder has no more to say than a count: a linked server keeps what it connects to.
            Detail = nodes.Count == 0 ? "empty" : info.IsFolder ? nodes.Count.ToString("N0", CultureInfo.InvariantCulture) : info.Detail,
        });
        var next = Reshown(this with { Infos = infos.ToImmutable() }, roots);
        return (next with { Nav = next.Nav.Loaded(id, next.Shown) }).Reopened(nodes);
    }

    /// <summary>The load of <paramref name="id"/> failed: the node closes, so opening it again tries again.</summary>
    public ExplorerState Failed(string id) => this with { Nav = Nav.Collapse(id, Shown) };

    /// <summary>
    /// Forgets what was loaded at or below the node under the cursor (a leaf's folder) and asks again for
    /// whatever of it is open. Static children are rebuilt, so the tree matches the server.
    /// </summary>
    public ExplorerStep Refresh(string id)
    {
        if (Info(id) is not { } info) return ExplorerStep.Of(this);
        // A column, index, parameter or trigger has nothing of its own to reload: its folder is what refreshes.
        var target = info.Kind is ExplorerKind.Column or ExplorerKind.Index or ExplorerKind.Parameter or ExplorerKind.Trigger && ParentOf(Roots, id) is { } parent ? parent : id;
        if (Info(target) is not { } targetInfo) return ExplorerStep.Of(this);

        var infos = Infos.ToBuilder();
        var fresh = targetInfo.ToNode(infos, Current, CurrentServer);
        var roots = TreeNode.Replace(Roots, target, _ => fresh);
        // Answers still on their way for the old subtree are not waited for any more.
        var loading = Nav.Loading;
        foreach (var gone in Ids(fresh)) loading = loading.Remove(gone);
        var next = Reshown(this with { Infos = infos.ToImmutable(), Nav = Nav with { Loading = loading } }, roots);
        return next.Reopened([fresh]);
    }

    // What was open stays open across a reload; the lazy folders among it have to be read again.
    private ExplorerStep Reopened(IReadOnlyList<TreeNode> nodes)
    {
        var state = this;
        var loads = new List<ExplorerNodeInfo>();
        var pending = new List<string>();
        foreach (var n in nodes) Wanted(n, pending);

        foreach (var wanted in pending)
        {
            var (nav, load) = state.Nav.Expand(wanted, state.Shown);
            state = state with { Nav = nav };
            if (load is not null && state.Info(load) is { } info) loads.Add(info);
        }
        return new ExplorerStep(state, loads);
    }

    // Open nodes whose children are not there: lazy ones, reached through the ones that are.
    private void Wanted(TreeNode node, List<string> into)
    {
        if (node.Children is { } children)
        {
            foreach (var child in children) Wanted(child, into);
        }
        else if (node.HasChildren && Nav.IsExpanded(node.Id))
        {
            into.Add(node.Id);
        }
    }

    private static IEnumerable<string> Ids(TreeNode node)
    {
        yield return node.Id;
        if (node.Children is null) yield break;
        foreach (var child in node.Children)
            foreach (var id in Ids(child)) yield return id;
    }

    /// <summary>The table or view a column of it is under.</summary>
    public ExplorerNodeInfo? OwnerOf(string id)
    {
        for (var at = ParentOf(Roots, id); at is not null; at = ParentOf(Roots, at))
            if (Infos.GetValueOrDefault(at) is { IsObject: true } owner) return owner;
        return null;
    }

    private static string? ParentOf(IReadOnlyList<TreeNode> nodes, string id)
    {
        foreach (var n in nodes)
        {
            if (n.Children is not { } children) continue;
            if (children.Any(c => c.Id == id)) return n.Id;
            if (ParentOf(children, id) is { } found) return found;
        }
        return null;
    }

    // ── The database in use ──────────────────────────────────────────────────

    /// <summary>The editor's database changed: the database nodes are redrawn, the one in use in the accent colour.</summary>
    public ExplorerState WithCurrent(string? database) => WithCurrent(CurrentServer, database);

    /// <summary>The editor is on <paramref name="database"/> of <paramref name="serverKey"/>: that database, and the server when there are several, are marked.</summary>
    public ExplorerState WithCurrent(string? serverKey, string? database)
    {
        if (!Started) return this with { Current = database, CurrentServer = serverKey };
        if (string.Equals(database, Current, StringComparison.OrdinalIgnoreCase) && serverKey == CurrentServer) return this with { Current = database };
        var roots = Roots;
        foreach (var info in Infos.Values.Where(i => i.Kind == ExplorerKind.Database && (IsCurrent(i, Current, CurrentServer) || IsCurrent(i, database, serverKey))))
            roots = TreeNode.Replace(roots, info.Id, n => n with { Style = info.StyleFor(database, serverKey) });
        return Reshown(this with { Current = database, CurrentServer = serverKey }, roots).Marked();
    }

    private static bool IsCurrent(ExplorerNodeInfo info, string? database, string? serverKey) =>
        database is not null && info.ServerKey == serverKey && string.Equals(info.Name, database, StringComparison.OrdinalIgnoreCase);

    // ── Filter ───────────────────────────────────────────────────────────────

    /// <summary>Starts typing the filter, keeping what was typed before.</summary>
    public ExplorerState BeginFilter() => this with { Filtering = true };

    /// <summary>Drops the filter and shows the whole tree.</summary>
    public ExplorerState ClearFilter() => Reshown(this with { Filter = new TextInputState(), Filtering = false }, Roots);

    /// <summary>
    /// A key while the filter line has the keyboard. Enter keeps the filter and returns to the tree, Esc drops
    /// it, Up and Down still move the cursor so a match can be chosen without leaving the line, and anything
    /// else edits the text. Null for a key it does not take (Ctrl and Alt chords, function keys).
    /// </summary>
    /// <param name="key">The key.</param>
    /// <param name="words">Ctrl+W deletes a word here, since no command has it.</param>
    public ExplorerStep? FilterKey(KeyMsg key, bool words = false)
    {
        if (words && key is { Ctrl: true, Alt: false, Key: ConsoleKey.W }) return ExplorerStep.Of(Reshown(this with { Filter = Filter.HandleKey(key) }, Roots));
        if (key.Ctrl || key.Alt || key.Key is >= ConsoleKey.F1 and <= ConsoleKey.F24) return null;
        switch (key.Key)
        {
            case ConsoleKey.Enter:
                return ExplorerStep.Of(this with { Filtering = false });
            case ConsoleKey.Escape:
                return ExplorerStep.Of(ClearFilter());
            case ConsoleKey.UpArrow or ConsoleKey.DownArrow or ConsoleKey.PageUp or ConsoleKey.PageDown:
                return HandleKey(key);
            case ConsoleKey.Tab:
                return null;
        }
        return ExplorerStep.Of(Reshown(this with { Filter = Filter.HandleKey(key) }, Roots));
    }

    /// <summary>Pastes into the filter line.</summary>
    public ExplorerState FilterPaste(string text) => Reshown(this with { Filter = Filter.Insert(text.ReplaceLineEndings("")) }, Roots);

    // The shown tree for new roots or a new filter. Matches are opened so they are visible; that stays open
    // when the filter goes, as the user can see where they were looking.
    private static ExplorerState Reshown(ExplorerState state, IReadOnlyList<TreeNode> roots)
    {
        var open = new HashSet<string>();
        var shown = ExplorerFilter.Apply(roots, state.FilterText, open);
        var nav = state.Nav.WithExpanded(open).WithRoots(shown);
        return state with { Roots = roots, Shown = shown, Nav = nav };
    }
}
