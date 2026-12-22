using System.Text.RegularExpressions;

using Kiln.Data.Completion;
using Kiln.Data.Scripting;

namespace Kiln.Data.Snippets;

/// <summary>
/// Writes the keywords and built-in function names of a piece of T-SQL in the user's case (<c>format.keywordCase</c>), so
/// a snippet written in capitals comes out the way the rest of the script is. String literals, variables
/// (<c>@@FETCH_STATUS</c>), temp tables and every other name are left alone.
/// </summary>
internal static partial class SnippetCasing
{
    // Words the built-in snippets use that are not in the completion lists as keywords.
    private static readonly HashSet<string> Extra = new(StringComparer.OrdinalIgnoreCase)
    {
        "BEGIN", "END", "TRY", "CATCH", "TRAN", "TRANSACTION", "ROLLBACK", "COMMIT", "THROW", "CURSOR", "LOCAL", "FAST_FORWARD",
        "OPEN", "CLOSE", "DEALLOCATE", "FETCH", "NEXT", "INTO", "FOR", "WHILE", "RETURNS", "RETURN", "OR", "ALTER", "PROCEDURE",
        "FUNCTION", "NOCOUNT", "OFF", "ON", "NOT", "NULL", "IS", "IF", "ELSE", "EXISTS", "DROP", "TABLE", "VALUES", "SET", "AS",
    };

    private static readonly Dictionary<string, string> Functions = SqlKeywords.FunctionWords(KeywordCase.Pascal)
        .ToDictionary(f => f.Label.ToUpperInvariant(), f => f.Label, StringComparer.OrdinalIgnoreCase);

    private static readonly HashSet<string> Keywords = BuildKeywords();

    private static HashSet<string> BuildKeywords()
    {
        var set = new HashSet<string>(Extra, StringComparer.OrdinalIgnoreCase);
        foreach (var item in SqlKeywords.AnyWords(KeywordCase.Upper))
        {
            foreach (var word in item.Label.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                if (word.All(ch => char.IsAsciiLetter(ch) || ch == '_')) set.Add(word);
            }
        }
        return set;
    }

    [GeneratedRegex(@"'[^']*'|(?<![@#$\w])[A-Za-z_][A-Za-z_0-9]*", RegexOptions.CultureInvariant)]
    private static partial Regex Token();

    /// <summary><paramref name="text"/> with its keywords and built-in functions written in <paramref name="keywordCase"/>.</summary>
    public static string Apply(string text, KeywordCase keywordCase) => Token().Replace(text, m =>
    {
        var word = m.Value;
        if (word[0] == '\'') return word;
        if (Functions.TryGetValue(word, out var function)) return SqlKeywords.Cased(function, keywordCase, pascal: true);
        return Keywords.Contains(word) ? SqlKeywords.Cased(word, keywordCase) : word;
    });
}
