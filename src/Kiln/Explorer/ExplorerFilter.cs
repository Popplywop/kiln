using ConsoleForge.Core;

namespace Kiln.Explorer;

/// <summary>
/// Narrows a loaded tree to the nodes whose name contains some text, ignoring case. Only what has been
/// loaded can match: a folder nobody opened is not searched, since looking would mean asking the server
/// for everything.
/// </summary>
internal static class ExplorerFilter
{
    /// <summary>
    /// The tree with only the matching nodes and the ancestors that lead to them. A node that matches keeps
    /// its whole loaded subtree. <paramref name="open"/> gets the ids of the ancestors, which the caller
    /// opens so the matches are visible.
    /// </summary>
    public static IReadOnlyList<TreeNode> Apply(IReadOnlyList<TreeNode> roots, string text, ICollection<string> open)
    {
        if (text.Length == 0) return roots;
        var kept = new List<TreeNode>();
        foreach (var root in roots)
            if (Prune(root, text, open) is { } node) kept.Add(node);
        return kept;
    }

    private static TreeNode? Prune(TreeNode node, string text, ICollection<string> open)
    {
        if (node.Text.Contains(text, StringComparison.OrdinalIgnoreCase)) return node;
        if (node.Children is not { Count: > 0 } children) return null;

        List<TreeNode>? kept = null;
        foreach (var child in children)
            if (Prune(child, text, open) is { } k) (kept ??= []).Add(k);
        if (kept is null) return null;

        open.Add(node.Id);
        return node with { Children = kept, HasChildren = true };
    }
}
