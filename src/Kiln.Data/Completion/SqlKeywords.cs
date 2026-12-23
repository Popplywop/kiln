using System.Collections.Frozen;
using System.Globalization;

using Kiln.Data.Scripting;

namespace Kiln.Data.Completion;

/// <summary>The words completion offers by themselves, and the one list that says which names must be bracketed.</summary>
internal static class SqlKeywords
{
    /// <summary>
    /// The reserved keywords of T-SQL (the list in Microsoft's documentation): a name spelled like one needs
    /// brackets, and none of them can be a bare table alias.
    /// </summary>
    public static readonly FrozenSet<string> Reserved = FrozenSet.ToFrozenSet(
    [
        "ADD", "ALL", "ALTER", "AND", "ANY", "AS", "ASC", "AUTHORIZATION", "BACKUP", "BEGIN", "BETWEEN", "BREAK", "BROWSE", "BULK",
        "BY", "CASCADE", "CASE", "CHECK", "CHECKPOINT", "CLOSE", "CLUSTERED", "COALESCE", "COLLATE", "COLUMN", "COMMIT", "COMPUTE",
        "CONSTRAINT", "CONTAINS", "CONTAINSTABLE", "CONTINUE", "CONVERT", "CREATE", "CROSS", "CURRENT", "CURRENT_DATE", "CURRENT_TIME",
        "CURRENT_TIMESTAMP", "CURRENT_USER", "CURSOR", "DATABASE", "DBCC", "DEALLOCATE", "DECLARE", "DEFAULT", "DELETE", "DENY", "DESC",
        "DISK", "DISTINCT", "DISTRIBUTED", "DOUBLE", "DROP", "DUMP", "ELSE", "END", "ERRLVL", "ESCAPE", "EXCEPT", "EXEC", "EXECUTE",
        "EXISTS", "EXIT", "EXTERNAL", "FETCH", "FILE", "FILLFACTOR", "FOR", "FOREIGN", "FREETEXT", "FREETEXTTABLE", "FROM", "FULL",
        "FUNCTION", "GOTO", "GRANT", "GROUP", "HAVING", "HOLDLOCK", "IDENTITY", "IDENTITY_INSERT", "IDENTITYCOL", "IF", "IN", "INDEX",
        "INNER", "INSERT", "INTERSECT", "INTO", "IS", "JOIN", "KEY", "KILL", "LEFT", "LIKE", "LINENO", "LOAD", "MERGE", "NATIONAL",
        "NOCHECK", "NONCLUSTERED", "NOT", "NULL", "NULLIF", "OF", "OFF", "OFFSETS", "ON", "OPEN", "OPENDATASOURCE", "OPENQUERY",
        "OPENROWSET", "OPENXML", "OPTION", "OR", "ORDER", "OUTER", "OVER", "PERCENT", "PIVOT", "PLAN", "PRECISION", "PRIMARY", "PRINT",
        "PROC", "PROCEDURE", "PUBLIC", "RAISERROR", "READ", "READTEXT", "RECONFIGURE", "REFERENCES", "REPLICATION", "RESTORE",
        "RESTRICT", "RETURN", "REVERT", "REVOKE", "RIGHT", "ROLLBACK", "ROWCOUNT", "ROWGUIDCOL", "RULE", "SAVE", "SCHEMA",
        "SECURITYAUDIT", "SELECT", "SEMANTICKEYPHRASETABLE", "SEMANTICSIMILARITYDETAILSTABLE", "SEMANTICSIMILARITYTABLE",
        "SESSION_USER", "SET", "SETUSER", "SHUTDOWN", "SOME", "STATISTICS", "SYSTEM_USER", "TABLE", "TABLESAMPLE", "TEXTSIZE", "THEN",
        "TO", "TOP", "TRAN", "TRANSACTION", "TRIGGER", "TRUNCATE", "TRY_CONVERT", "TSEQUAL", "UNION", "UNIQUE", "UNPIVOT", "UPDATE",
        "UPDATETEXT", "USE", "USER", "VALUES", "VARYING", "VIEW", "WAITFOR", "WHEN", "WHERE", "WHILE", "WITH", "WITHIN", "WRITETEXT",
    ], StringComparer.OrdinalIgnoreCase);

    // Words that are not reserved but still cannot be taken for a bare alias after a table: they start the next clause.
    private static readonly FrozenSet<string> NotAliases = FrozenSet.ToFrozenSet(["APPLY", "OUTPUT", "OFFSET", "WINDOW", "GO", "MATCHED", "READONLY"], StringComparer.OrdinalIgnoreCase);

    /// <summary>Whether <paramref name="word"/> may be written bare as the alias of a table.</summary>
    public static bool CanBeAlias(string word) => !Reserved.Contains(word) && !NotAliases.Contains(word);

    private static readonly string[] Starters =
    [
        "SELECT", "INSERT INTO", "UPDATE", "DELETE FROM", "MERGE", "WITH", "DECLARE", "SET", "EXEC", "CREATE TABLE", "CREATE VIEW",
        "CREATE PROCEDURE", "CREATE INDEX", "ALTER TABLE", "DROP TABLE", "TRUNCATE TABLE", "BEGIN TRANSACTION", "COMMIT", "ROLLBACK",
        "IF", "ELSE", "WHILE", "BEGIN", "END", "RETURN", "PRINT", "USE", "THROW", "BEGIN TRY", "END TRY", "BEGIN CATCH", "END CATCH", "GO",
    ];

    private static readonly string[] Expression =
    [
        "AND", "OR", "NOT", "IN", "EXISTS", "BETWEEN", "LIKE", "IS NULL", "IS NOT NULL", "NULL", "CASE", "WHEN", "THEN", "ELSE", "END",
        "DISTINCT", "TOP", "AS", "FROM", "INTO", "WHERE", "GROUP BY", "ORDER BY", "HAVING", "ASC", "DESC", "UNION", "UNION ALL", "ALL",
        "ANY", "SOME", "OVER", "PARTITION BY", "ON", "JOIN", "COLLATE", "SELECT", "VALUES", "SET", "OFFSET", "FETCH NEXT",
    ];

    private static readonly string[] AfterTable =
    [
        "WHERE", "INNER JOIN", "LEFT JOIN", "LEFT OUTER JOIN", "RIGHT JOIN", "RIGHT OUTER JOIN", "FULL JOIN", "FULL OUTER JOIN",
        "CROSS JOIN", "CROSS APPLY", "OUTER APPLY", "JOIN", "ON", "AS", "GROUP BY", "ORDER BY", "HAVING", "UNION", "UNION ALL",
        "EXCEPT", "INTERSECT", "WITH (NOLOCK)", "FOR XML", "FOR JSON", "OPTION", "SET", "VALUES", "SELECT",
    ];

    private static readonly string[] Types =
    [
        "INT", "BIGINT", "SMALLINT", "TINYINT", "BIT", "DECIMAL", "NUMERIC", "FLOAT", "REAL", "MONEY", "SMALLMONEY", "CHAR", "VARCHAR",
        "NCHAR", "NVARCHAR", "TEXT", "NTEXT", "BINARY", "VARBINARY", "DATE", "DATETIME", "DATETIME2", "SMALLDATETIME", "DATETIMEOFFSET",
        "TIME", "UNIQUEIDENTIFIER", "XML", "SQL_VARIANT", "ROWVERSION", "JSON", "GEOGRAPHY", "GEOMETRY", "HIERARCHYID",
    ];

    // PascalCase, so a "pascal" setting can write them as people do; the other two cases are a ToUpper or ToLower away.
    private static readonly string[] Functions =
    [
        "Abs", "Approx_Count_Distinct", "Ascii", "Avg", "Cast", "Ceiling", "Char", "CharIndex", "Checksum", "Choose", "Coalesce", "Concat",
        "Concat_Ws", "Convert", "Count", "Count_Big", "DataLength", "DateAdd", "DateDiff", "DateDiff_Big", "DateFromParts", "DateName",
        "DatePart", "DateTimeFromParts", "DateTrunc", "Day", "Db_Id", "Db_Name", "Dense_Rank", "EoMonth", "Error_Line", "Error_Message",
        "Error_Number", "Error_Procedure", "Error_Severity", "Error_State", "First_Value", "Floor", "Format", "Generate_Series", "GetDate",
        "GetUtcDate", "Greatest", "HashBytes", "Ident_Current", "IIf", "IsDate", "IsJson", "IsNull", "IsNumeric", "Json_Modify", "Json_Query",
        "Json_Value", "Lag", "Last_Value", "Lead", "Least", "Left", "Len", "Log", "Log10", "Lower", "LTrim", "Max", "Min", "Month", "NChar",
        "NewId", "NewSequentialId", "NTile", "NullIf", "Object_Id", "Object_Name", "OpenJson", "Parse", "PatIndex", "Percentile_Cont",
        "Power", "QuoteName", "Rand", "Rank", "Replace", "Replicate", "Reverse", "Right", "Round", "Row_Number", "RTrim", "Schema_Name",
        "Scope_Identity", "Sign", "Space", "Sqrt", "Square", "Str", "String_Agg", "String_Split", "Stuff", "SubString", "Sum", "SysDateTime",
        "SysDateTimeOffset", "SysUtcDateTime", "Suser_Sname", "TimeFromParts", "ToDateTimeOffset", "Translate", "Trim", "Try_Cast",
        "Try_Convert", "Try_Parse", "Unicode", "Upper", "User_Name", "Year",
    ];

    /// <summary>Statement-start words, for an empty statement.</summary>
    public static IEnumerable<CompletionItem> StatementStart(KeywordCase c) => Words(Starters, c, rank: 0);

    /// <summary>
    /// The snippets, as list items: carrying the name to expand. The name is matched as a prefix, never as the whole word (the
    /// <c>~</c> in <see cref="CompletionItem.Filter"/>), so a keyword typed in full such as <c>sel</c> still leads the list: Enter
    /// takes the keyword, and Tab on the name is how a snippet is asked for.
    /// </summary>
    public static IEnumerable<CompletionItem> SnippetItems(IEnumerable<Snippets.Snippet> snippets) => snippets.Select((s, i) =>
        new CompletionItem(s.Name, CompletionKind.Snippet, s.Name, s.Description ?? "snippet") { Rank = 5, Order = i, SnippetName = s.Name, Filter = s.Name + "~" });

    /// <summary>Words that fit where an expression can go.</summary>
    public static IEnumerable<CompletionItem> ExpressionWords(KeywordCase c) => Words(Expression, c, rank: 3);

    /// <summary>Words that follow a table in a FROM clause: the next clause or join.</summary>
    public static IEnumerable<CompletionItem> AfterTableWords(KeywordCase c) => Words(AfterTable, c, rank: 0);

    /// <summary>The data types.</summary>
    public static IEnumerable<CompletionItem> TypeWords(KeywordCase c) => Words(Types, c, rank: 0, detail: "type");

    /// <summary>The built-in functions.</summary>
    public static IEnumerable<CompletionItem> FunctionWords(KeywordCase c) => Functions.Select(f =>
    {
        var text = Cased(f, c, pascal: true);
        return new CompletionItem(text, CompletionKind.Function, text, "built-in") { Rank = 2 };
    });

    private static readonly CompletionItem[] System = [.. new (string Name, string What)[]
        {
            ("@@ROWCOUNT", "rows the last statement affected"), ("@@ERROR", "the last statement's error number"), ("@@TRANCOUNT", "open transactions"),
            ("@@IDENTITY", "the session's last identity value"), ("@@FETCH_STATUS", "how the last FETCH went"), ("@@SPID", "this session's id"),
            ("@@SERVERNAME", "the server"), ("@@VERSION", "the server's version"), ("@@NESTLEVEL", "how deep in procedures"),
            ("@@PROCID", "the current module's id"), ("@@LANGUAGE", "the session's language"), ("@@DATEFIRST", "the first day of the week"),
        }.Select((v, i) => new CompletionItem(v.Name, CompletionKind.Variable, v.Name, v.What) { Rank = 0, Order = i })];

    /// <summary>The server's own <c>@@</c> values that scripts use.</summary>
    public static IEnumerable<CompletionItem> SystemVariables() => System;

    /// <summary>Every keyword and type: the fallback where nothing more is known.</summary>
    public static IEnumerable<CompletionItem> AnyWords(KeywordCase c) =>
        StatementStart(c).Concat(ExpressionWords(c)).Concat(AfterTableWords(c)).Concat(TypeWords(c)).DistinctBy(i => i.Label, StringComparer.Ordinal);

    private static IEnumerable<CompletionItem> Words(string[] words, KeywordCase c, int rank, string? detail = null) =>
        words.Select((w, i) => new CompletionItem(Cased(w, c), CompletionKind.Keyword, Cased(w, c), detail) { Rank = rank, Order = i });

    /// <summary>A keyword (written in capitals here) in the case the user chose.</summary>
    public static string Cased(string word, KeywordCase c, bool pascal = false) => c switch
    {
        KeywordCase.Lower => word.ToLowerInvariant(),
        KeywordCase.Pascal => pascal ? word : Pascal(word),
        _ => word.ToUpperInvariant(),
    };

    // "GROUP BY" is "Group By"; punctuation and the words around it are left as they are.
    private static string Pascal(string word)
    {
        var chars = word.ToLowerInvariant().ToCharArray();
        for (var i = 0; i < chars.Length; i++)
        {
            if (char.IsLetter(chars[i]) && (i == 0 || !char.IsLetter(chars[i - 1]))) chars[i] = char.ToUpper(chars[i], CultureInfo.InvariantCulture);
        }
        return new string(chars);
    }

    /// <summary>
    /// Whether <paramref name="name"/> must be written in brackets: anything but a plain identifier, or a reserved word.
    /// </summary>
    public static bool NeedsBrackets(string name)
    {
        if (name.Length == 0 || name.Length > 128) return true;
        if (!(char.IsLetter(name[0]) || name[0] == '_')) return true;
        foreach (var ch in name)
        {
            if (!(char.IsLetterOrDigit(ch) || ch is '_' or '@' or '#' or '$')) return true;
        }
        return Reserved.Contains(name);
    }

    /// <summary><paramref name="name"/> as it is written in a script: bare when it can be, in brackets (with <c>]</c> doubled) when not.</summary>
    public static string Written(string name, bool forceBrackets = false) =>
        forceBrackets || NeedsBrackets(name) ? "[" + name.Replace("]", "]]", StringComparison.Ordinal) + "]" : name;
}
