using System.Collections.Immutable;
using System.Globalization;
using System.Text;

namespace Kiln.Data.Debugging;

/// <summary>
/// Turns a <see cref="DebugRequest"/> into the batch sent to the server, and reads the values back. Pure, so what is
/// sent is tested without a server.
/// <para>
/// The batch is three parts. The first line, in rollback mode, opens the debugger's transaction if nothing is open (the script may have
/// rolled it back) and declares the variables the statement uses, with their current values, and the stand-ins for
/// <c>@@ROWCOUNT</c> and the rest. The statement follows from the second line, so an error's line maps straight back
/// to the editor. Then one SELECT reads what the statement left: <c>@@ROWCOUNT</c>, <c>@@ERROR</c>,
/// <c>SCOPE_IDENTITY()</c> (all only meaningful inside the statement's own batch), the transaction count and the
/// variables. Its first column is named <see cref="CaptureColumn"/>, so the executor can take it out of the results.
/// Inside a TRY of the script the statement is wrapped in a TRY of its own, whose CATCH reads the error the same way.
/// An error that aborts the batch skips the SELECT: no capture row means the batch was aborted.
/// </para>
/// </summary>
public static class DebugBatch
{
    /// <summary>The first column of the result set that carries the values back.</summary>
    public const string CaptureColumn = "__kiln_capture__";

    /// <summary>The first column of the result set that carries a watch expression's value.</summary>
    public const string WatchColumn = "__kiln_watch__";

    // Columns of the capture row before the variables.
    private const int Fixed = 15;

    /// <summary>The batch, and the editor line to give the runner for its first line.</summary>
    /// <param name="Sql">The batch text.</param>
    /// <param name="StartLine">Editor line of the batch's first line, as the runner takes it.</param>
    public readonly record struct Built(string Sql, int StartLine);

    /// <summary>The batch for <paramref name="r"/>.</summary>
    public static Built Build(DebugRequest r)
    {
        ArgumentNullException.ThrowIfNull(r);
        if (r.Kind is DebugRequestKind.Raw or DebugRequestKind.Resolve) return new Built(r.Sql, r.StartLine);

        const string InTransaction = "IF @@TRANCOUNT = 0 BEGIN TRANSACTION; ";
        var sql = new StringBuilder();
        var begin = r.System.RollbackMode ? InTransaction : "";
        if (r.Kind is not (DebugRequestKind.Watch or DebugRequestKind.WatchRows)) sql.Append(begin);
        sql.Append("DECLARE ");
        var e = r.Handling;
        sql.Append(CultureInfo.InvariantCulture, $"{SqlRewriter.RowCount} bigint = {r.System.RowCount}, ");
        sql.Append(CultureInfo.InvariantCulture, $"{SqlRewriter.Error} int = {r.System.Error}, ");
        sql.Append(CultureInfo.InvariantCulture, $"{SqlRewriter.ScopeIdentity} numeric(38, 0) = {SqlLiteral.Of(r.System.ScopeIdentity)}, ");
        sql.Append(CultureInfo.InvariantCulture, $"{SqlRewriter.ErrorNumber} int = {SqlLiteral.Of(e?.Number)}, ");
        sql.Append(CultureInfo.InvariantCulture, $"{SqlRewriter.ErrorMessage} nvarchar(4000) = {SqlLiteral.Of(e?.Message)}, ");
        sql.Append(CultureInfo.InvariantCulture, $"{SqlRewriter.ErrorSeverity} int = {SqlLiteral.Of(e?.Severity)}, ");
        sql.Append(CultureInfo.InvariantCulture, $"{SqlRewriter.ErrorState} int = {SqlLiteral.Of(e?.State)}, ");
        sql.Append(CultureInfo.InvariantCulture, $"{SqlRewriter.ErrorLine} int = {SqlLiteral.Of(e?.Line)}, ");
        sql.Append(CultureInfo.InvariantCulture, $"{SqlRewriter.ErrorProcedure} nvarchar(128) = {SqlLiteral.Of(e?.Procedure)}, ");
        sql.Append(CultureInfo.InvariantCulture, $"{SqlRewriter.Condition} bit = NULL, ");
        // Added to the live @@TRANCOUNT, so a statement that opens a transaction itself still sees it. XACT_STATE() is live too (NULL
        // here) unless the script has no transaction of its own, or has a doomed one that this request runs without.
        var doomed = r.System.Doomed > 0;
        var doom = doomed && !r.OutsideDoomed && r.Kind is not (DebugRequestKind.Watch or DebugRequestKind.WatchRows);
        sql.Append(CultureInfo.InvariantCulture, $"{SqlRewriter.TranOffset} int = {(doom ? 0 : r.System.Doomed) - (r.System.RollbackMode ? 1 : 0)}, ");
        sql.Append(CultureInfo.InvariantCulture, $"{SqlRewriter.XactState} smallint = {(doom ? "NULL" : doomed ? "-1" : r.System.RollbackMode && r.System.ScriptTranCount == 0 ? "0" : "NULL")}");
        foreach (var v in r.Inputs)
            sql.Append(CultureInfo.InvariantCulture, $", {v.Name} {v.Type} = {Literal(v)}");
        sql.Append(';');
        // The state the script's transaction is in: as many open, and a failed conversion, which dooms them whatever XACT_ABORT is.
        if (doom)
        {
            for (var i = 0; i < r.System.Doomed; i++) sql.Append(" BEGIN TRANSACTION;");
            sql.Append(CultureInfo.InvariantCulture, $" BEGIN TRY SET {SqlRewriter.Condition} = CONVERT(int, 'doomed'); END TRY BEGIN CATCH END CATCH;");
        }
        if (r.InTry) sql.Append(" BEGIN TRY");
        sql.Append('\n');

        switch (r.Kind)
        {
            case DebugRequestKind.Watch:
                sql.Append(CultureInfo.InvariantCulture, $"SELECT N'' AS [{WatchColumn}], ({r.Sql}\n) AS [value];");
                return new Built(begin + Contained(sql.ToString()), r.StartLine - 1);
            case DebugRequestKind.WatchRows:
                sql.Append(r.Sql).Append("\n;");
                return new Built(begin + Contained(sql.ToString()), r.StartLine - 1);
            case DebugRequestKind.Condition:
                sql.Append("IF ").Append(r.Sql).Append(CultureInfo.InvariantCulture, $"\nSET {SqlRewriter.Condition} = 1 ELSE SET {SqlRewriter.Condition} = 0");
                break;
            default:
                sql.Append(r.Sql);
                break;
        }
        sql.Append("\n;").Append(Capture(r, caught: false)).Append(';');
        if (r.InTry) sql.Append("\nEND TRY BEGIN CATCH ").Append(Capture(r, caught: true)).Append("; END CATCH");
        return new Built(sql.ToString(), r.StartLine - 1);
    }

    // A watch that fails (a temp table that does not exist yet is the usual one) must not take the script's work with it, which
    // any error does under SET XACT_ABORT ON: the server rolls the transaction back. A SET inside sp_executesql ends with it,
    // so the script's own setting is untouched, even when the error ends the inner batch before anything could restore it.
    // Nor may a watch that reads a table open a transaction, which it would under SET IMPLICIT_TRANSACTIONS ON.
    private static string Contained(string batch) =>
        "EXEC sys.sp_executesql N'SET XACT_ABORT OFF; SET IMPLICIT_TRANSACTIONS OFF; " + batch.Replace("'", "''", StringComparison.Ordinal) + "';";

    /// <summary>The outcome a capture row describes.</summary>
    /// <param name="r">The request it answers.</param>
    /// <param name="row">The row of the result set whose first column is <see cref="CaptureColumn"/>.</param>
    public static DebugOutcome Read(DebugRequest r, IReadOnlyList<object?> row)
    {
        ArgumentNullException.ThrowIfNull(r);
        ArgumentNullException.ThrowIfNull(row);
        var values = ImmutableDictionary.CreateBuilder<string, object?>();
        var at = Fixed;
        foreach (var v in r.Inputs) values[v.Name.ToLowerInvariant()] = Value(row, ref at, v.Type);
        foreach (var d in r.Declares) values[d.Name.ToLowerInvariant()] = Value(row, ref at, d.Type);

        var tranCount = Int(At(row, 5)) ?? r.System.TranCount;
        var system = r.System with
        {
            RowCount = Long(At(row, 1)) ?? 0,
            Error = Int(At(row, 2)) ?? 0,
            ScopeIdentity = At(row, 3),
            Identity = At(row, 4),
            TranCount = tranCount,
            XactState = Int(At(row, 6)) ?? 0,
            FetchStatus = Int(At(row, 7)) ?? r.System.FetchStatus,
        };

        CaughtError? caught = null;
        if (Int(At(row, 8)) is { } number)
        {
            var procedure = At(row, 13) as string;
            var line = Int(At(row, 12));
            // Line 1 is the debugger's own; the statement starts on line 2, which is its first editor line.
            int? scriptLine = procedure is null && line is >= 2 ? r.StartLine + line.Value - 2 : null;
            caught = new CaughtError(number, At(row, 9) as string ?? "", Int(At(row, 10)) ?? 16, Int(At(row, 11)) ?? 1, line, procedure, scriptLine);
        }
        var condition = At(row, 14) is bool b ? b : Int(At(row, 14)) == 1;
        return new DebugOutcome(true, values.ToImmutable(), system, caught, Condition: condition, TranCount: tranCount);
    }

    private static string Capture(DebugRequest r, bool caught)
    {
        var sql = new StringBuilder($"SELECT N'' AS [{CaptureColumn}], ");
        // @@ROWCOUNT and @@ERROR first, before anything here can change them. SCOPE_IDENTITY() is NULL in a batch that inserted
        // nothing with an identity, where the script would still see the last one: so the last one is kept.
        sql.Append(caught
            ? $"0, ERROR_NUMBER(), {SqlRewriter.ScopeIdentity}, "
            : $"@@ROWCOUNT, @@ERROR, COALESCE(SCOPE_IDENTITY(), {SqlRewriter.ScopeIdentity}), ");
        sql.Append("@@IDENTITY, @@TRANCOUNT, XACT_STATE(), @@FETCH_STATUS, ");
        sql.Append(caught
            ? "ERROR_NUMBER(), ERROR_MESSAGE(), ERROR_SEVERITY(), ERROR_STATE(), ERROR_LINE(), ERROR_PROCEDURE(), "
            : "NULL, NULL, NULL, NULL, NULL, NULL, ");
        sql.Append(SqlRewriter.Condition);
        foreach (var v in r.Inputs) Column(sql, v.Name, v.Type);
        foreach (var d in r.Declares) Column(sql, d.Name, d.Type);
        return sql.ToString();
    }

    private static bool IsVariant(string type) => type.Trim().Equals("sql_variant", StringComparison.OrdinalIgnoreCase);

    // A sql_variant comes back as the .NET value alone, which would go back as an N'' string, a datetime2 or a decimal
    // of another precision: so its base type comes too, in the column after it, and the literal is cast to it.
    private static void Column(StringBuilder sql, string name, string type)
    {
        sql.Append(", ").Append(name);
        if (!IsVariant(type)) return;
        // The properties are sql_variants themselves, which CONCAT will not take: hence the casts.
        string P(string property) => property == "BaseType"
            ? $"SQL_VARIANT_PROPERTY({name}, '{property}')"
            : $"CAST(SQL_VARIANT_PROPERTY({name}, '{property}') AS int)";
        sql.Append(CultureInfo.InvariantCulture, $"""
            , CASE CAST({P("BaseType")} AS sysname)
              WHEN 'decimal' THEN CONCAT('decimal(', {P("Precision")}, ',', {P("Scale")}, ')')
              WHEN 'numeric' THEN CONCAT('numeric(', {P("Precision")}, ',', {P("Scale")}, ')')
              WHEN 'varchar' THEN CONCAT('varchar(', {P("MaxLength")}, ')')
              WHEN 'char' THEN CONCAT('char(', {P("MaxLength")}, ')')
              WHEN 'varbinary' THEN CONCAT('varbinary(', {P("MaxLength")}, ')')
              WHEN 'binary' THEN CONCAT('binary(', {P("MaxLength")}, ')')
              WHEN 'nvarchar' THEN CONCAT('nvarchar(', {P("MaxLength")} / 2, ')')
              WHEN 'nchar' THEN CONCAT('nchar(', {P("MaxLength")} / 2, ')')
              WHEN 'datetime2' THEN CONCAT('datetime2(', {P("Scale")}, ')')
              WHEN 'datetimeoffset' THEN CONCAT('datetimeoffset(', {P("Scale")}, ')')
              WHEN 'time' THEN CONCAT('time(', {P("Scale")}, ')')
              ELSE CAST({P("BaseType")} AS sysname) END
            """);
    }

    private static object? Value(IReadOnlyList<object?> row, ref int at, string type)
    {
        var value = At(row, at++);
        if (!IsVariant(type)) return value;
        return At(row, at++) is string baseType && value is not null ? new SqlVariant(value, baseType) : value;
    }

    // Binary goes through CAST so a CLR type (hierarchyid, geography) declared from its bytes gets them.
    private static string Literal(DebugVariable v) => v.Value is byte[] ? $"CAST({SqlLiteral.Of(v.Value)} AS {v.Type})" : SqlLiteral.Of(v.Value);

    private static object? At(IReadOnlyList<object?> row, int i) => i < row.Count ? row[i] : null;

    private static int? Int(object? value) => value is null ? null : Convert.ToInt32(value, CultureInfo.InvariantCulture);

    private static long? Long(object? value) => value is null ? null : Convert.ToInt64(value, CultureInfo.InvariantCulture);
}
