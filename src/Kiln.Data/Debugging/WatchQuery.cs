using System.Globalization;

using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Kiln.Data.Debugging;

/// <summary>
/// Reads a watch that is a query rather than an expression: a <c>SELECT</c> (or <c>WITH … SELECT</c>), or a bare
/// <c>#temp</c> or table variable, which is short for all of its rows. In parentheses it is a scalar subquery, and so an
/// expression. A watch runs after every step, so it must not change anything and must not read a big table to its end:
/// anything but one plain SELECT is refused, and the query gets a <c>TOP</c> where T-SQL allows one to be added.
/// </summary>
internal static class WatchQuery
{
    /// <summary>
    /// The query <paramref name="text"/> is, rewritten to run on its own; null when it is an expression, or when it is a query
    /// that cannot be watched, with the reason in <paramref name="error"/>.
    /// </summary>
    /// <param name="text">The watch as typed.</param>
    /// <param name="tables">Table variables (lower case) and the temp tables that stand in for them.</param>
    /// <param name="maxRows">Rows wanted; one more is asked for, so a cut shows.</param>
    /// <param name="error">Why it cannot be watched, or null.</param>
    public static SqlRewriter.Result? Read(string text, IReadOnlyDictionary<string, string> tables, long maxRows, out string? error)
    {
        error = null;
        // A token that does not lex is reported by the expression path, which reads the same text.
        var words = Scripting.ScriptParsers.Create().GetTokenStream(new StringReader(text), out _)
            .Where(t => !IsSpace(t) && t.TokenType is not (TSqlTokenType.EndOfFile or TSqlTokenType.Semicolon)).ToList();
        if (words.Count == 0) return null;
        if (words.Count == 1 && IsTable(words[0], tables)) text = "SELECT * FROM " + words[0].Text;
        else if (words[0].TokenType is not (TSqlTokenType.Select or TSqlTokenType.With)) return null;

        var parsed = Scripting.ScriptParsers.Create().Parse(new StringReader(text), out var errors);
        if (errors.Count > 0)
        {
            error = errors[0].Message;
            return null;
        }
        if (parsed is not TSqlScript { Batches: [{ Statements: [SelectStatement { Into: null } select] }] } || Assigns(select.QueryExpression))
        {
            error = "A watch can be one SELECT that changes nothing (no INTO, no @variable = …), or an expression.";
            return null;
        }

        var tokens = select.ScriptTokenStream;
        var top = TopAfter(select.QueryExpression, tokens);
        var limit = string.Create(CultureInfo.InvariantCulture, $" TOP ({maxRows + 1})");
        return SqlRewriter.Rewrite(tokens, 0, tokens.Count - 1, tables, i => i == top ? tokens[i].Text + limit : null);
    }

    private static bool IsSpace(TSqlParserToken t) =>
        t.TokenType is TSqlTokenType.WhiteSpace or TSqlTokenType.SingleLineComment or TSqlTokenType.MultilineComment;

    private static bool IsTable(TSqlParserToken t, IReadOnlyDictionary<string, string> tables) =>
        t.TokenType == TSqlTokenType.Variable ? tables.ContainsKey(t.Text.ToLowerInvariant())
        : t.TokenType is TSqlTokenType.Identifier or TSqlTokenType.QuotedIdentifier && t.Text.TrimStart('[').StartsWith('#');

    private static bool Assigns(QueryExpression? query) => query switch
    {
        QuerySpecification q => q.SelectElements.Any(e => e is SelectSetVariable),
        QueryParenthesisExpression p => Assigns(p.QueryExpression),
        BinaryQueryExpression b => Assigns(b.FirstQueryExpression) || Assigns(b.SecondQueryExpression),
        _ => false,
    };

    // The token a TOP goes after (SELECT, or its DISTINCT or ALL), or -1 where it cannot: a UNION, OFFSET … FETCH, a
    // SELECT with a TOP of its own; and FOR XML or JSON, where it would cut the document. Those are read to their end.
    private static int TopAfter(QueryExpression query, IList<TSqlParserToken> tokens)
    {
        if (query is not QuerySpecification { TopRowFilter: null, OffsetClause: null, ForClause: null } q) return -1;
        var select = q.FirstTokenIndex;
        for (var i = select + 1; i < tokens.Count; i++)
        {
            if (IsSpace(tokens[i])) continue;
            return tokens[i].TokenType is TSqlTokenType.Distinct or TSqlTokenType.All ? i : select;
        }
        return select;
    }
}
