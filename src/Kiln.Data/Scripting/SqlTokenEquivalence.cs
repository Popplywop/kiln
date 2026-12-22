using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Kiln.Data.Scripting;

/// <summary>
/// Decides whether two texts are the same code apart from layout, comments, keyword case and the few
/// tokens ScriptDom's generator adds, drops or respells without changing the meaning. It is the
/// formatter's safety net (output that fails it is thrown away) and the property the tests check.
/// </summary>
internal static class SqlTokenEquivalence
{
    // Tokens the generator may write or leave out on its own: AS before an alias, INNER and OUTER on
    // joins, INTO after INSERT, FROM after DELETE, TRANSACTION after BEGIN, `;` after a statement.
    // They are skipped on whichever side has them, so a missing or added one is not a difference.
    private static readonly HashSet<string> Optional = new(StringComparer.Ordinal)
    {
        "AS", "INNER", "OUTER", "INTO", "FROM", "TRANSACTION", ";",
    };

    // Respellings: the generator writes the long form.
    private static string Canonical(string upper) => upper switch
    {
        "EXEC" => "EXECUTE",
        "PROC" => "PROCEDURE",
        "TRAN" => "TRANSACTION",
        _ => upper,
    };

    /// <summary>The tokens of <paramref name="text"/> that are neither whitespace nor comments.</summary>
    public static List<string> Code(string text)
    {
        var tokens = ScriptParsers.Create().GetTokenStream(new StringReader(text), out _);
        return Code(tokens);
    }

    /// <summary>The code tokens of a token stream, normalised for comparison.</summary>
    public static List<string> Code(IEnumerable<TSqlParserToken> tokens)
    {
        var code = new List<string>();
        foreach (var t in tokens)
        {
            if (IsTrivia(t.TokenType) || t.TokenType == TSqlTokenType.EndOfFile || t.Text is null) continue;
            code.Add(Normalize(t.Text));
        }
        return code;
    }

    /// <summary>The comments of a token stream, one string each; line comments lose trailing blanks.</summary>
    public static List<string> Comments(IEnumerable<TSqlParserToken> tokens)
    {
        var comments = new List<string>();
        foreach (var t in tokens)
        {
            if (t.TokenType == TSqlTokenType.SingleLineComment) comments.Add(t.Text.TrimEnd());
            else if (t.TokenType == TSqlTokenType.MultilineComment) comments.Add(t.Text.ReplaceLineEndings("\n"));
        }
        comments.Sort(StringComparer.Ordinal);
        return comments;
    }

    /// <summary>Whether <paramref name="type"/> is whitespace or a comment.</summary>
    public static bool IsTrivia(TSqlTokenType type) =>
        type is TSqlTokenType.WhiteSpace or TSqlTokenType.SingleLineComment or TSqlTokenType.MultilineComment;

    // Strings and quoted identifiers keep their case: 'a' and 'A' are different values. Everything
    // else (keywords, names, which SQL Server compares by collation anyway) is compared upper-cased.
    private static string Normalize(string text)
    {
        if (text.Length > 0 && (text[0] is '\'' or '[' or '"' || (text.Length > 1 && text[0] is 'N' or 'n' && text[1] == '\'')))
            return "!" + text.ReplaceLineEndings("\n");
        return Canonical(text.ToUpperInvariant());
    }

    /// <summary>Whether a normalised token is one the generator may add or leave out.</summary>
    public static bool IsOptional(string normalized) => Optional.Contains(normalized);

    // How far from the last match a token may be found. The generator moves column constraints
    // (NOT NULL after CONSTRAINT ... DEFAULT) and little else, and only by a handful of tokens.
    private const int Reach = 48;

    /// <summary>
    /// Pairs each token of <paramref name="a"/> with its twin in <paramref name="b"/>: the nearest unused
    /// equal token after the previous pair, else before it within a few dozen tokens, so the generator's
    /// reordering of column constraints still pairs up. An optional token with no twin is paired with -1.
    /// Null, with <paramref name="failedAt"/> the index in <paramref name="a"/> (or -1 when the extra
    /// token is in <paramref name="b"/>), when a token has no twin or <paramref name="b"/> has a
    /// non-optional token left over.
    /// </summary>
    public static int[]? Align(IReadOnlyList<string> a, IReadOnlyList<string> b, out int failedAt)
    {
        failedAt = -1;
        var map = new int[a.Count];
        var used = new bool[b.Count];
        var last = -1;
        for (var i = 0; i < a.Count; i++)
        {
            var found = -1;
            for (var j = last + 1; j < b.Count && j <= last + Reach; j++)
            {
                if (!used[j] && b[j] == a[i]) { found = j; break; }
            }
            if (found < 0)
            {
                for (var j = Math.Min(last, b.Count - 1); j >= 0 && j >= last - Reach; j--)
                {
                    if (!used[j] && b[j] == a[i]) { found = j; break; }
                }
            }
            if (found < 0)
            {
                if (!IsOptional(a[i])) { failedAt = i; return null; }
                map[i] = -1;
                continue;
            }
            used[found] = true;
            map[i] = found;
            last = found;
        }
        for (var j = 0; j < b.Count; j++)
        {
            if (!used[j] && !IsOptional(b[j])) return null;
        }
        return map;
    }

    /// <summary>Whether the two code token lists are the same apart from optional tokens and nearby reordering.</summary>
    public static bool Equivalent(IReadOnlyList<string> a, IReadOnlyList<string> b) => Align(a, b, out _) is not null;

    /// <summary>The index in <paramref name="a"/> where the lists first fail to pair, or -1 when they are equivalent or the extra token is in <paramref name="b"/>; for test failure messages.</summary>
    public static int FirstDifference(IReadOnlyList<string> a, IReadOnlyList<string> b)
    {
        Align(a, b, out var at);
        return at;
    }

    /// <summary>Whether two scripts are the same code and have the same comments (see the class summary).</summary>
    public static bool SameScript(string before, string after)
    {
        var p = ScriptParsers.Create();
        var x = p.GetTokenStream(new StringReader(before), out _);
        var y = p.GetTokenStream(new StringReader(after), out _);
        return Equivalent(Code(x), Code(y)) && Comments(x).SequenceEqual(Comments(y));
    }
}
