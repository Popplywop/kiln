using System.Collections.Frozen;

using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Kiln.Data.Scripting;

/// <summary>
/// Turns T-SQL text into highlight tokens. Built on the ScriptDom lexer, which never fails on
/// incomplete input: an unterminated string or block comment is not in its token stream, so the
/// uncovered span is classified here and reported as a String or Comment running to its end.
/// </summary>
public static class SqlHighlighter
{
    /// <summary>
    /// Tokenizes <paramref name="script"/>. Tokens are in order, never overlap, and exclude
    /// whitespace. Cost is linear; a few thousand lines take a few milliseconds.
    /// </summary>
    public static IReadOnlyList<SqlToken> Tokenize(string script)
    {
        ArgumentNullException.ThrowIfNull(script);
        var parser = ScriptParsers.Create();
        IList<TSqlParserToken> raw;
        try
        {
            raw = parser.GetTokenStream(new StringReader(script), out _);
        }
        catch (Exception)
        {
            // The lexer is not documented to throw; if it ever does, highlight nothing rather than crash a keystroke handler.
            return [];
        }

        var result = new List<SqlToken>(raw.Count);
        var pos = 0;
        for (var i = 0; i < raw.Count; i++)
        {
            var t = raw[i];
            if (t.TokenType == TSqlTokenType.EndOfFile) break;
            if (t.Offset > pos) AddGap(script, pos, t.Offset, result);
            var text = t.Text ?? "";
            pos = t.Offset + text.Length;
            if (t.TokenType == TSqlTokenType.WhiteSpace) continue;
            result.Add(new SqlToken(t.Offset, text.Length, Classify(t, raw, i)));
        }
        if (pos < script.Length) AddGap(script, pos, script.Length, result);
        return result;
    }

    private static void AddGap(string script, int from, int to, List<SqlToken> result)
    {
        while (from < to && char.IsWhiteSpace(script[from])) from++;
        if (from >= to) return;
        var kind = script[from] switch
        {
            '\'' => SqlTokenKind.String,
            'N' or 'n' when from + 1 < to && script[from + 1] == '\'' => SqlTokenKind.String,
            '/' => SqlTokenKind.Comment,
            '[' or '"' => SqlTokenKind.QuotedIdentifier,
            _ => SqlTokenKind.Other,
        };
        result.Add(new SqlToken(from, to - from, kind));
    }

    private static SqlTokenKind Classify(TSqlParserToken t, IList<TSqlParserToken> all, int index)
    {
        switch (t.TokenType)
        {
            case TSqlTokenType.SingleLineComment:
            case TSqlTokenType.MultilineComment:
                return SqlTokenKind.Comment;
            case TSqlTokenType.AsciiStringLiteral:
            case TSqlTokenType.UnicodeStringLiteral:
                return SqlTokenKind.String;
            case TSqlTokenType.AsciiStringOrQuotedIdentifier:
                return t.Text.StartsWith('"') ? SqlTokenKind.QuotedIdentifier : SqlTokenKind.String;
            case TSqlTokenType.QuotedIdentifier:
                return SqlTokenKind.QuotedIdentifier;
            case TSqlTokenType.Variable:
                return SqlTokenKind.Variable;
            case TSqlTokenType.Identifier:
                if (Functions.Contains(t.Text) && NextIsParenthesis(all, index)) return SqlTokenKind.Function;
                return ContextualKeywords.Contains(t.Text) ? SqlTokenKind.Keyword : SqlTokenKind.Identifier;
            case TSqlTokenType.None:
            case TSqlTokenType.Label:
            case TSqlTokenType.OdbcInitiator:
            case TSqlTokenType.ProcNameSemicolon:
            case TSqlTokenType.SqlCommandIdentifier:
                return SqlTokenKind.Other;
        }
        if (Numbers.Contains(t.TokenType)) return SqlTokenKind.Number;
        if (Operators.Contains(t.TokenType)) return SqlTokenKind.Operator;
        // Everything left in the enum is a reserved word, GO or a pseudo-column such as $action.
        // A built-in used as a function (LEFT, RIGHT, COALESCE, CONVERT...) is a keyword token too.
        if (Functions.Contains(t.Text ?? "") && NextIsParenthesis(all, index)) return SqlTokenKind.Function;
        return SqlTokenKind.Keyword;
    }

    private static bool NextIsParenthesis(IList<TSqlParserToken> all, int index)
    {
        for (var i = index + 1; i < all.Count; i++)
        {
            switch (all[i].TokenType)
            {
                case TSqlTokenType.WhiteSpace:
                case TSqlTokenType.SingleLineComment:
                case TSqlTokenType.MultilineComment:
                    continue;
                default:
                    return all[i].TokenType == TSqlTokenType.LeftParenthesis;
            }
        }
        return false;
    }

    private static readonly FrozenSet<TSqlTokenType> Numbers = new[]
    {
        TSqlTokenType.Integer, TSqlTokenType.Numeric, TSqlTokenType.Real, TSqlTokenType.HexLiteral, TSqlTokenType.Money,
    }.ToFrozenSet();

    private static readonly FrozenSet<TSqlTokenType> Operators = new[]
    {
        TSqlTokenType.Bang, TSqlTokenType.PercentSign, TSqlTokenType.Ampersand, TSqlTokenType.LeftParenthesis,
        TSqlTokenType.RightParenthesis, TSqlTokenType.LeftCurly, TSqlTokenType.RightCurly, TSqlTokenType.Star,
        TSqlTokenType.MultiplyEquals, TSqlTokenType.Plus, TSqlTokenType.Comma, TSqlTokenType.Minus, TSqlTokenType.Dot,
        TSqlTokenType.Divide, TSqlTokenType.Colon, TSqlTokenType.DoubleColon, TSqlTokenType.Semicolon,
        TSqlTokenType.LessThan, TSqlTokenType.EqualsSign, TSqlTokenType.RightOuterJoin, TSqlTokenType.GreaterThan,
        TSqlTokenType.Circumflex, TSqlTokenType.VerticalLine, TSqlTokenType.Tilde, TSqlTokenType.AddEquals,
        TSqlTokenType.SubtractEquals, TSqlTokenType.DivideEquals, TSqlTokenType.ModEquals, TSqlTokenType.BitwiseAndEquals,
        TSqlTokenType.BitwiseOrEquals, TSqlTokenType.BitwiseXorEquals, TSqlTokenType.LeftShift, TSqlTokenType.RightShift,
        TSqlTokenType.Concat, TSqlTokenType.ConcatEquals,
    }.ToFrozenSet();

    // Words the lexer reports as plain identifiers but a reader sees as keywords: type names and clause words.
    private static readonly FrozenSet<string> ContextualKeywords = FrozenSet.ToFrozenSet(
    [
        "int", "bigint", "smallint", "tinyint", "bit", "decimal", "numeric", "float", "real", "money", "smallmoney",
        "char", "varchar", "nchar", "nvarchar", "text", "ntext", "binary", "varbinary", "image", "date", "datetime",
        "datetime2", "smalldatetime", "datetimeoffset", "time", "timestamp", "rowversion", "uniqueidentifier", "xml",
        "json", "sql_variant", "geography", "geometry", "hierarchyid", "cast", "output", "offset", "rows", "row", "only",
        "next", "first", "last", "apply", "partition", "range", "unbounded", "preceding", "following", "nocount",
        "identity_insert", "try", "catch", "throw", "nolock", "readuncommitted", "rowlock", "updlock", "xlock",
        "isolation", "level", "committed", "serializable", "snapshot", "go", "temporary", "materialized", "recompile",
        "maxdop", "optimize", "unknown", "include", "clustered", "nonclustered", "columnstore", "synonym", "sequence",
        "type", "target", "matched", "source", "returns", "language", "execute", "exec",
    ], StringComparer.OrdinalIgnoreCase);

    private static readonly FrozenSet<string> Functions = FrozenSet.ToFrozenSet(
    [
        "count", "count_big", "sum", "avg", "min", "max", "isnull", "coalesce", "nullif", "getdate", "getutcdate",
        "sysdatetime", "sysutcdatetime", "sysdatetimeoffset", "dateadd", "datediff", "datediff_big", "datepart", "datename",
        "datefromparts", "datetimefromparts", "year", "month", "day", "eomonth", "len", "datalength", "left", "right",
        "substring", "charindex", "patindex", "replace", "stuff", "ltrim", "rtrim", "trim", "upper", "lower", "concat",
        "concat_ws", "string_agg", "string_split", "format", "cast", "convert", "try_cast", "try_convert", "parse",
        "try_parse", "abs", "ceiling", "floor", "round", "power", "sqrt", "square", "sign", "rand", "log", "log10", "exp",
        "newid", "newsequentialid", "row_number", "rank", "dense_rank", "ntile", "lag", "lead", "first_value",
        "last_value", "object_id", "object_name", "db_name", "db_id", "schema_name", "schema_id", "scope_identity",
        "ident_current", "objectproperty", "error_message", "error_number", "error_severity", "error_state",
        "error_line", "error_procedure", "isnumeric", "isdate", "json_value", "json_query", "json_modify", "isjson",
        "openjson", "openxml", "checksum", "binary_checksum", "hashbytes", "suser_sname", "user_name", "sessionproperty",
        "serverproperty", "iif", "choose", "stdev", "stdevp", "var", "varp", "grouping", "string_escape", "replicate",
        "reverse", "space", "str", "char", "nchar", "ascii", "unicode", "quotename", "translate",
        "object_schema_name", "col_name", "columnproperty", "has_perms_by_name", "is_member", "original_login",
        "cursor_status", "xact_state", "trigger_nestlevel", "context_info", "app_name", "host_name", "current_timestamp",
        "switchoffset", "todatetimeoffset", "timefromparts", "datetime2fromparts", "month", "dateTrunc", "greatest",
        "least", "generate_series", "approx_count_distinct", "percentile_cont", "percentile_disc", "cume_dist",
        "percent_rank",
    ], StringComparer.OrdinalIgnoreCase);
}
