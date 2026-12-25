namespace Kiln.Settings;

/// <summary>What a mistyped name was probably meant to be.</summary>
internal static class ClosestName
{
    /// <summary>The one of <paramref name="names"/> nearest to <paramref name="typed"/>, or null when none is near enough to suggest.</summary>
    public static string? To(string typed, IEnumerable<string> names)
    {
        // One slip in a short name, more in a long one: any three letters are a few slips from any other three.
        var allowed = Math.Max(1, typed.Length / 3);
        return names.Select(n => (Name: n, Distance: Distance(typed.ToLowerInvariant(), n.ToLowerInvariant())))
            .Where(n => n.Distance <= allowed)
            .OrderBy(n => n.Distance)
            .Select(n => n.Name)
            .FirstOrDefault();
    }

    // Letters added, dropped, changed or swapped with their neighbour.
    private static int Distance(string a, string b)
    {
        var d = new int[a.Length + 1, b.Length + 1];
        for (var i = 0; i <= a.Length; i++) d[i, 0] = i;
        for (var j = 0; j <= b.Length; j++) d[0, j] = j;
        for (var i = 1; i <= a.Length; i++)
        {
            for (var j = 1; j <= b.Length; j++)
            {
                var same = a[i - 1] == b[j - 1] ? 0 : 1;
                d[i, j] = Math.Min(Math.Min(d[i - 1, j] + 1, d[i, j - 1] + 1), d[i - 1, j - 1] + same);
                if (i > 1 && j > 1 && a[i - 1] == b[j - 2] && a[i - 2] == b[j - 1]) d[i, j] = Math.Min(d[i, j], d[i - 2, j - 2] + 1);
            }
        }
        return d[a.Length, b.Length];
    }
}
