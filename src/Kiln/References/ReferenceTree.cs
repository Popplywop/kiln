using System.Collections.Immutable;
using System.Globalization;

using ConsoleForge.Core;

using Kiln.Data.References;

namespace Kiln.References;

/// <summary>Turns the references found into the tree the tab shows: its roots, their groups, and the objects in them, each with its own.</summary>
internal static class ReferenceTree
{
    // In ids, which are never shown.
    private const char Separator = '\u001f';

    /// <summary>The tree, what each of its nodes is, and which of them are groups.</summary>
    public static (IReadOnlyList<TreeNode> Roots, ImmutableDictionary<string, ReferenceNode> Nodes, IReadOnlyList<string> Groups) Build(
        ReferenceObject target, ImmutableDictionary<string, ReferenceSearch> searches)
    {
        var nodes = ImmutableDictionary.CreateBuilder<string, ReferenceNode>();
        var groups = new List<string>();
        // What refers to a column's table is another question than what refers to the column.
        ImmutableHashSet<(string, int)> above = target is { Column: null, Identity: { } asked } ? [asked] : [];

        TreeNode Root(string node, string label)
        {
            var search = searches[node];
            nodes[node] = new ReferenceNode(search);
            return new TreeNode(node, label) { Detail = Counted(search), Children = Children(node, search, above) };
        }

        // Null while nothing has come yet, which the tree shows as loading.
        IReadOnlyList<TreeNode>? Children(string parent, ReferenceSearch search, ImmutableHashSet<(string, int)> over)
        {
            if (search is { Status: SearchStatus.Running, Found.Count: 0 }) return null;
            if (!search.Elsewhere) return Grouped(parent, search, search.Listed, over);
            return [.. search.Listed.GroupBy(f => f.Reference.Object.Database, StringComparer.OrdinalIgnoreCase).OrderBy(d => d.Key, StringComparer.OrdinalIgnoreCase).Select(d =>
            {
                var database = parent + Separator + d.Key;
                groups.Add(database);
                nodes[database] = new ReferenceNode(search);
                return new TreeNode(database, d.Key) { Detail = Objects(d), Children = Grouped(database, search, d, over) };
            })];
        }

        List<TreeNode> Grouped(string parent, ReferenceSearch search, IEnumerable<FoundReference> listed, ImmutableHashSet<(string, int)> over) =>
            [.. listed.GroupBy(f => f.Reference.Group).OrderBy(g => g.Key).Select(g =>
            {
                var group = parent + Separator + g.Key;
                groups.Add(group);
                nodes[group] = new ReferenceNode(search);
                var items = g.OrderBy(f => f.Reference.Object.DisplayName, StringComparer.OrdinalIgnoreCase).ThenBy(f => f.Reference.Line).ThenBy(f => f.Reference.Through, StringComparer.OrdinalIgnoreCase)
                    .DistinctBy(f => Key(f.Reference)).Select(f => Item(group, search, f, over)).ToList();
                return new TreeNode(group, Label(g.Key)) { Detail = items.Count.ToString("N0", CultureInfo.CurrentCulture), Children = items };
            })];

        TreeNode Item(string group, ReferenceSearch search, FoundReference found, ImmutableHashSet<(string, int)> over)
        {
            var o = found.Reference.Object;
            var node = group + Separator + Key(found.Reference);
            var repeats = o.Identity is { } same && over.Contains(same);
            nodes[node] = new ReferenceNode(search, found, repeats);
            var name = found.Reference.Group == ReferenceGroup.Elsewhere ? o.Database + "." + o.DisplayName : o.DisplayName;
            var detail = Detail(found.Reference, search.Status);
            // What a column's own table does with it: the table goes without saying, its index or constraint does not.
            if (search.Target.Column is not null && o.Identity == search.Target.Identity && found.Reference.Through is { } through) (name, detail) = (through, Usage(found.Reference));
            var item = new TreeNode(node, name) { Detail = (repeats ? "↻ " : "") + detail };
            // Nothing can refer to a trigger, and what cannot be found has nothing to look into.
            if (repeats || o.Identity is not { } inside || (search.Direction == ReferenceDirection.ReferencedBy && o.Group == ReferenceGroup.Triggers)) return item;
            if (!searches.TryGetValue(node, out var own)) return item with { HasChildren = true };
            var children = Children(node, own, over.Add(inside));
            return item with { Children = children, HasChildren = children is not { Count: 0 }, Detail = children is { Count: 0 } ? item.Detail + " · " + Counted(own) : item.Detail };
        }

        var elsewhere = searches.ContainsKey(ReferencesState.Elsewhere)
            ? Root(ReferencesState.Elsewhere, "Other databases")
            : new TreeNode(ReferencesState.Elsewhere, "Other databases") { Detail = "not searched" };
        nodes.TryAdd(ReferencesState.Elsewhere, new ReferenceNode(new ReferenceSearch(0, target, ReferenceDirection.ReferencedBy) { Elsewhere = true, Status = SearchStatus.Waiting }));
        TreeNode[] roots = [Root(ReferencesState.ReferencedBy, "Referenced by"), Root(ReferencesState.Uses, "Uses"), elsewhere];
        return ([.. roots.Select(r => r.Children is null ? r with { HasChildren = true } : r)], nodes.ToImmutable(), groups);
    }

    private static string Key(ObjectReference r) =>
        string.Join(Separator, r.Object.Identity?.ToString() ?? $"{r.Object.Database}.{r.Object.DisplayName}", r.Line, r.Usage, r.Source, r.Through);

    /// <summary>How many objects a search has found, and what state it is in when that is not the whole answer.</summary>
    internal static string Counted(ReferenceSearch search)
    {
        var objects = Objects(search.Listed);
        var searching = search.Progress is { } database ? $"searching {database}…" : "searching…";
        return search.Status switch
        {
            SearchStatus.Running => objects.Length > 0 ? objects + ", " + searching : searching,
            SearchStatus.Stopped => objects.Length > 0 ? objects + ", stopped" : "stopped",
            SearchStatus.Failed => objects.Length > 0 ? objects + ", failed" : "failed",
            _ => objects.Length > 0 ? objects : "none",
        };
    }

    private static string Objects(IEnumerable<FoundReference> found)
    {
        var count = found.Where(f => f.Reference.Group != ReferenceGroup.Possible).Select(f => (f.Reference.Object.Identity, f.Reference.Object.Database, f.Reference.Object.DisplayName)).Distinct().Count();
        return count == 0 ? "" : count == 1 ? "1 object" : count.ToString("N0", CultureInfo.CurrentCulture) + " objects";
    }

    private static string Detail(ObjectReference r, SearchStatus status)
    {
        var usage = Usage(r);
        if (r.Hidden) return "encrypted or hidden";
        if (r.Line > 0) return usage.Length > 0 ? $"{usage} · {r.Line}" : r.Line.ToString(CultureInfo.InvariantCulture);
        if (r.Through is not null) return usage.Length > 0 ? $"{r.Through} · {usage}" : r.Through;
        return usage.Length == 0 && status == SearchStatus.Running ? "…" : usage;
    }

    /// <summary>How the object is used, in a word.</summary>
    internal static string Usage(ObjectReference r) => r.Source switch
    {
        ReferenceSource.Dynamic => "dynamic",
        ReferenceSource.Possible when r.Usage == ReferenceUsage.Unknown => "text",
        ReferenceSource.Possible => Word(r.Usage) + "?",
        _ => Word(r.Usage) + (r.Group == ReferenceGroup.AllColumns ? " *" : ""),
    };

    private static string Word(ReferenceUsage usage) => usage switch
    {
        ReferenceUsage.Unknown => "",
        ReferenceUsage.Call => "call",
        ReferenceUsage.Ddl => "DDL",
        ReferenceUsage.TriggerOn => "trigger on",
        ReferenceUsage.ForeignKey => "foreign key",
        ReferenceUsage.Constraint => "constraint",
        ReferenceUsage.ComputedColumn => "computed column",
        ReferenceUsage.Synonym => "synonym",
        ReferenceUsage.Index => "index",
        ReferenceUsage.Included => "included in index",
        _ => usage.ToString().ToUpperInvariant(),
    };

    private static string Label(ReferenceGroup group) => group switch
    {
        ReferenceGroup.ForeignKeys => "Foreign keys",
        ReferenceGroup.AllColumns => "All columns (*)",
        ReferenceGroup.Elsewhere => "Other databases",
        ReferenceGroup.Missing => "Not found",
        ReferenceGroup.Possible => "Possible matches",
        _ => group.ToString(),
    };
}
