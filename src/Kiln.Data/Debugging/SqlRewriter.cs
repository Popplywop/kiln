using System.Text;

using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Kiln.Data.Debugging;

/// <summary>
/// Rewrites a piece of the script, token by token, so it can run as a batch of its own: each statement is sent alone,
/// so what T-SQL keeps per batch or per statement has to come from Kiln instead. Strings and comments are tokens of
/// their own and are never touched.
/// <list type="bullet">
/// <item><c>@@ROWCOUNT</c>, <c>ROWCOUNT_BIG()</c>, <c>@@ERROR</c> and <c>SCOPE_IDENTITY()</c> become variables holding what the
/// previous statement left, which Kiln read in that statement's own batch.</item>
/// <item><c>ERROR_MESSAGE()</c> and the other error functions become variables holding the error the CATCH block is handling.</item>
/// <item><c>@@TRANCOUNT</c> and <c>XACT_STATE()</c> leave out the debugger's own transaction, and keep showing one an error doomed.</item>
/// <item>A table variable becomes the temp table that stands in for it.</item>
/// </list>
/// </summary>
internal static class SqlRewriter
{
    // The names the batch builder declares; a script variable cannot start with @__kiln_ by accident.
    public const string RowCount = "@__kiln_rowcount";
    public const string Error = "@__kiln_error";
    public const string ScopeIdentity = "@__kiln_scope_identity";
    public const string ErrorNumber = "@__kiln_error_number";
    public const string ErrorMessage = "@__kiln_error_message";
    public const string ErrorSeverity = "@__kiln_error_severity";
    public const string ErrorState = "@__kiln_error_state";
    public const string ErrorLine = "@__kiln_error_line";
    public const string ErrorProcedure = "@__kiln_error_procedure";
    public const string Condition = "@__kiln_cond";
    public const string TranOffset = "@__kiln_tran_offset";
    public const string XactState = "@__kiln_xact_state";

    private static readonly Dictionary<string, string> Functions = new(StringComparer.OrdinalIgnoreCase)
    {
        ["SCOPE_IDENTITY"] = ScopeIdentity,
        ["ROWCOUNT_BIG"] = RowCount,
        ["ERROR_NUMBER"] = ErrorNumber,
        ["ERROR_MESSAGE"] = ErrorMessage,
        ["ERROR_SEVERITY"] = ErrorSeverity,
        ["ERROR_STATE"] = ErrorState,
        ["ERROR_LINE"] = ErrorLine,
        ["ERROR_PROCEDURE"] = ErrorProcedure,
        ["XACT_STATE"] = $"ISNULL({XactState}, XACT_STATE())",
    };

    /// <summary>What a module's body is rewritten for: how deep its frame is, and its object id.</summary>
    public readonly record struct ModuleScope(int NestLevel, int ProcId);

    /// <summary>The rewritten text and the script variables it mentions (lower case).</summary>
    public readonly record struct Result(string Sql, IReadOnlyList<string> Variables);

    /// <summary>
    /// Rewrites tokens <paramref name="first"/> to <paramref name="last"/> of <paramref name="tokens"/>.
    /// </summary>
    /// <param name="tokens">The token stream.</param>
    /// <param name="first">Index of the first token.</param>
    /// <param name="last">Index of the last token, inclusive.</param>
    /// <param name="tables">Table variables (lower case) and the temp tables that stand in for them.</param>
    /// <param name="replace">Text to put in place of a token (the DECLARE … TABLE of a table variable), or null to rewrite it as usual.</param>
    /// <param name="scope">For a module's body: its nesting level and object id, for <c>@@NESTLEVEL</c> and <c>@@PROCID</c>.</param>
    public static Result Rewrite(IList<TSqlParserToken> tokens, int first, int last, IReadOnlyDictionary<string, string> tables, Func<int, string?>? replace = null, ModuleScope? scope = null)
    {
        var sql = new StringBuilder();
        var variables = new List<string>();
        for (var i = first; i <= last && i < tokens.Count; i++)
        {
            if (replace?.Invoke(i) is { } replaced)
            {
                sql.Append(replaced);
                continue;
            }
            var t = tokens[i];
            if (t.TokenType == TSqlTokenType.Variable)
            {
                var name = t.Text;
                if (name.StartsWith("@@", StringComparison.Ordinal))
                {
                    sql.Append(name.ToUpperInvariant() switch
                    {
                        "@@ROWCOUNT" => RowCount,
                        "@@ERROR" => Error,
                        // The script sees only its own transactions, not the debugger's (DebugBatch sets the difference).
                        "@@TRANCOUNT" => $"(@@TRANCOUNT + {TranOffset})",
                        // Each statement runs as a batch of the session's own, at level 0: the frame's depth is added back.
                        "@@NESTLEVEL" when scope is { NestLevel: > 0 } m => $"(@@NESTLEVEL + {m.NestLevel})",
                        "@@PROCID" when scope is { } m => m.ProcId.ToString(System.Globalization.CultureInfo.InvariantCulture),
                        _ => name,
                    });
                    continue;
                }
                var key = name.ToLowerInvariant();
                if (tables.TryGetValue(key, out var temp))
                {
                    sql.Append(temp);
                    continue;
                }
                if (!variables.Contains(key)) variables.Add(key);
                sql.Append(name);
                continue;
            }
            if (t.TokenType == TSqlTokenType.Identifier && Functions.TryGetValue(t.Text, out var variable) && EmptyCall(tokens, i, last) is { } close)
            {
                sql.Append(variable);
                i = close;
                continue;
            }
            sql.Append(t.Text);
        }
        return new Result(sql.ToString(), variables);
    }

    /// <summary>Rewrites a whole piece of text on its own (a watch expression), or returns the parse errors.</summary>
    public static Result? RewriteText(string text, IReadOnlyDictionary<string, string> tables, out string? error)
    {
        var tokens = Scripting.ScriptParsers.Create().GetTokenStream(new StringReader(text), out var errors);
        if (errors.Count > 0)
        {
            error = errors[0].Message;
            return null;
        }
        error = null;
        return Rewrite(tokens, 0, tokens.Count - 1, tables);
    }

    // `NAME ( )` with only whitespace and comments between: the index of the `)`, or null when this is no call without arguments.
    private static int? EmptyCall(IList<TSqlParserToken> tokens, int at, int last)
    {
        var i = Next(tokens, at + 1, last);
        if (i is not { } open || tokens[open].TokenType != TSqlTokenType.LeftParenthesis) return null;
        var j = Next(tokens, open + 1, last);
        return j is { } close && tokens[close].TokenType == TSqlTokenType.RightParenthesis ? close : null;
    }

    private static int? Next(IList<TSqlParserToken> tokens, int from, int last)
    {
        for (var i = from; i <= last && i < tokens.Count; i++)
        {
            if (tokens[i].TokenType is TSqlTokenType.WhiteSpace or TSqlTokenType.SingleLineComment or TSqlTokenType.MultilineComment) continue;
            return i;
        }
        return null;
    }
}
