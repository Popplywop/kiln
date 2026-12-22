namespace Kiln.Data.Completion;

/// <summary>
/// How typed text is matched against a candidate: ignoring case, and in four tiers so that the likeliest
/// come first. Pure and allocation-free.
/// </summary>
internal static class NameMatcher
{
    /// <summary>Everything matches an empty prefix, equally.</summary>
    public const int Exact = 0, Prefix = 1, WordStart = 2, Contains = 3, NoMatch = -1;

    /// <summary>
    /// The tier of <paramref name="candidate"/> for <paramref name="typed"/>: <see cref="Exact"/> (same text),
    /// <see cref="Prefix"/>, <see cref="WordStart"/> (starts a later word of the name, <c>Header</c> in
    /// <c>SalesOrderHeader</c> or <c>id</c> in <c>order_id</c>; or the initials of several words, <c>soh</c>),
    /// <see cref="Contains"/>, or <see cref="NoMatch"/>.
    /// </summary>
    public static int Score(string candidate, string typed)
    {
        if (typed.Length == 0) return Exact;
        if (typed.Length > candidate.Length) return NoMatch;
        if (candidate.StartsWith(typed, StringComparison.OrdinalIgnoreCase))
            return candidate.Length == typed.Length ? Exact : Prefix;

        for (var i = 1; i + typed.Length <= candidate.Length; i++)
        {
            if (IsWordStart(candidate, i) && string.Compare(candidate, i, typed, 0, typed.Length, StringComparison.OrdinalIgnoreCase) == 0) return WordStart;
        }
        if (InitialsMatch(candidate, typed)) return WordStart;
        return candidate.Contains(typed, StringComparison.OrdinalIgnoreCase) ? Contains : NoMatch;
    }

    // A word starts after a separator, or where lower case turns to upper (SalesOrder), or letters turn to digits.
    private static bool IsWordStart(string s, int i)
    {
        var (prev, c) = (s[i - 1], s[i]);
        if (!char.IsLetterOrDigit(c)) return false;
        if (!char.IsLetterOrDigit(prev)) return true;
        return (char.IsUpper(c) && !char.IsUpper(prev)) || (char.IsDigit(c) && !char.IsDigit(prev));
    }

    // "soh" against SalesOrderHeader: the typed letters are the first letters of some of its words, in order.
    private static bool InitialsMatch(string candidate, string typed)
    {
        var t = 0;
        for (var i = 0; i < candidate.Length && t < typed.Length; i++)
        {
            if ((i == 0 || IsWordStart(candidate, i)) && char.ToUpperInvariant(candidate[i]) == char.ToUpperInvariant(typed[t])) t++;
        }
        return t == typed.Length && typed.Length > 1;
    }
}
