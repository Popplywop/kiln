namespace Kiln.Data.Snippets;

/// <summary>The snippets in effect: the built-in ones with the user's laid over them.</summary>
public static class SnippetLibrary
{
    /// <summary>
    /// <paramref name="builtIn"/> with <paramref name="user"/> over it. A user snippet replaces a built-in one of the same
    /// name (names are compared without regard to case) and takes its place in the list; one with an empty body removes
    /// it, so a built-in that gets in the way can be switched off.
    /// </summary>
    public static IReadOnlyList<Snippet> Merge(IReadOnlyList<Snippet> builtIn, IEnumerable<Snippet>? user)
    {
        var all = new List<Snippet>(builtIn);
        foreach (var mine in user ?? [])
        {
            if (string.IsNullOrWhiteSpace(mine.Name)) continue;
            var at = all.FindIndex(s => string.Equals(s.Name, mine.Name, StringComparison.OrdinalIgnoreCase));
            if (string.IsNullOrEmpty(mine.Body))
            {
                if (at >= 0) all.RemoveAt(at);
            }
            else if (at >= 0) all[at] = mine;
            else all.Add(mine);
        }
        return all;
    }

    /// <summary>The snippet called <paramref name="name"/> (without regard to case), or null.</summary>
    public static Snippet? Find(IReadOnlyList<Snippet> snippets, string name) =>
        snippets.FirstOrDefault(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase));
}
