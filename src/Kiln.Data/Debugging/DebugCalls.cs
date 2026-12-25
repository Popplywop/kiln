using System.Collections.Immutable;
using System.Globalization;
using System.Text;

namespace Kiln.Data.Debugging;

/// <summary>
/// A call the debugger can step into: <c>EXEC [@rc =] proc args</c>, or a scalar function as the whole right side of
/// <c>SET @x = dbo.f(...)</c> or <c>SELECT @x = dbo.f(...)</c>. The statement still runs as written when it is stepped over.
/// </summary>
/// <param name="Database">The database the name gives, or null for the session's.</param>
/// <param name="Schema">The schema the name gives, or null.</param>
/// <param name="Name">The object's name.</param>
/// <param name="Arguments">The arguments, in the order written.</param>
/// <param name="IsFunction">A scalar function call rather than an EXEC.</param>
/// <param name="ResultVariable">Where the result goes: <c>@rc</c> of <c>EXEC @rc = …</c>, or <c>@x</c> of <c>SET @x = dbo.f(…)</c>; null for none.</param>
public sealed record CallInfo(string? Database, string? Schema, string Name, ImmutableArray<CallArgument> Arguments, bool IsFunction, string? ResultVariable)
{
    /// <summary>The name as written, for the server to resolve and for notes.</summary>
    public string Written => string.Join(".", new[] { Database, Schema, Name }.Where(p => p is not null).Select(p => Quote(p!)));

    /// <summary>Whether a module key (<see cref="DebugModule.Key"/>) could be what this name resolves to.</summary>
    public bool CouldBe(string key)
    {
        var parts = key.Split('.');
        if (parts.Length != 3) return false;
        return string.Equals(parts[2], Name, StringComparison.OrdinalIgnoreCase)
            && (Schema is null || string.Equals(parts[1], Schema, StringComparison.OrdinalIgnoreCase))
            && (Database is null || string.Equals(parts[0], Database, StringComparison.OrdinalIgnoreCase));
    }

    internal static string Quote(string name) => "[" + name.Replace("]", "]]", StringComparison.Ordinal) + "]";
}

/// <summary>One argument of a <see cref="CallInfo"/>.</summary>
/// <param name="Parameter">The parameter it names (<c>@a = …</c>), or null for a positional one.</param>
/// <param name="Sql">Its value as T-SQL, rewritten like any statement; empty for <c>DEFAULT</c>.</param>
/// <param name="Variables">The script variables the value mentions (lower case).</param>
/// <param name="IsDefault">The value is the keyword <c>DEFAULT</c>.</param>
/// <param name="OutputVariable">For <c>@x OUTPUT</c>: the caller's variable, written back when the call returns.</param>
public sealed record CallArgument(string? Parameter, string Sql, ImmutableArray<string> Variables, bool IsDefault = false, string? OutputVariable = null)
{
    /// <summary>Whether the argument asks for the value back.</summary>
    public bool IsOutput => OutputVariable is not null;
}

/// <summary>What a procedure or function is, as the debugger needs it to run its body.</summary>
/// <param name="Key"><c>database.schema.name</c> in lower case: what breakpoints in it are kept under.</param>
/// <param name="Database">The database it lives in.</param>
/// <param name="Schema">Its schema.</param>
/// <param name="Name">Its name.</param>
/// <param name="ObjectId">Its object id, for <c>@@PROCID</c>.</param>
/// <param name="IsFunction">A scalar function rather than a procedure.</param>
/// <param name="Definition">Its text, as <c>sys.sql_modules</c> keeps it: what the editor shows while it is stepped through.</param>
/// <param name="Parameters">Its parameters, in order.</param>
/// <param name="ReturnType">A function's return type; <c>int</c> for a procedure.</param>
/// <param name="PopCleanupSql">What its return removes: temp tables it created, its LOCAL cursors, its table variables' stand-ins; null for nothing.</param>
/// <param name="SetsOptions">Its body has <c>SET</c> statements for session options, which a real procedure's return undoes.</param>
public sealed record DebugModule(
    string Key, string Database, string Schema, string Name, int ObjectId, bool IsFunction, string Definition,
    ImmutableArray<ModuleParameter> Parameters, string ReturnType, string? PopCleanupSql, bool SetsOptions)
{
    /// <summary>The key for an object.</summary>
    public static string KeyOf(string database, string schema, string name) => $"{database}.{schema}.{name}".ToLowerInvariant();

    /// <summary><c>schema.name</c>, as the call stack and the editor's title show it.</summary>
    public string DisplayName => $"{Schema}.{Name}";
}

/// <summary>A parameter of a <see cref="DebugModule"/>.</summary>
/// <param name="Name">The name with its <c>@</c>.</param>
/// <param name="Type">The type as written in the definition.</param>
/// <param name="Default">The default as written, or null when it has none.</param>
/// <param name="IsOutput">Declared <c>OUTPUT</c>.</param>
/// <param name="IsReadOnly">Declared <c>READONLY</c>: a table-valued parameter.</param>
public sealed record ModuleParameter(string Name, string Type, string? Default, bool IsOutput, bool IsReadOnly);

/// <summary>What the server said about a name the debugger asked to step into.</summary>
/// <param name="ObjectId">Its object id.</param>
/// <param name="Type"><c>sys.objects.type</c>: <c>P</c>, <c>PC</c>, <c>FN</c>, <c>FS</c>, <c>IF</c>, <c>TF</c>, …</param>
/// <param name="Database">The database it is in.</param>
/// <param name="Schema">Its schema.</param>
/// <param name="Name">Its name.</param>
/// <param name="Definition">Its text, or null when encrypted (or hidden by permissions).</param>
/// <param name="NativelyCompiled">A natively compiled module.</param>
/// <param name="IsSystem">Shipped with SQL Server (<c>is_ms_shipped</c>).</param>
/// <param name="CurrentDatabase">The session's database at the call, to go back to when the frame returns.</param>
/// <param name="Options"><c>@@OPTIONS</c> at the call, to put back when it returns.</param>
public sealed record ModuleLookup(
    int ObjectId, string Type, string Database, string Schema, string Name, string? Definition, bool NativelyCompiled, bool IsSystem,
    string CurrentDatabase, int Options);

/// <summary>How a stepped-into call hands its results back, kept on the callee's frame.</summary>
/// <param name="Outputs">Each OUTPUT parameter that an <c>OUTPUT</c> argument asked for, and the caller's variable it goes to.</param>
/// <param name="ResultVariable">Where the return code or the function's value goes, or null.</param>
/// <param name="CallerSystem">The caller's <c>@@ROWCOUNT</c> and the rest at the call; its <c>SCOPE_IDENTITY()</c> comes back on return.</param>
/// <param name="ReturnDatabase">The caller's database, when the module lives in another: the session goes back to it on return.</param>
/// <param name="Options">The caller's <c>@@OPTIONS</c>, put back on return when the module sets options; null when it does not.</param>
/// <param name="Arguments">The arguments as bound, for the call stack.</param>
public sealed record FrameCall(
    ImmutableArray<(string Parameter, string CallerVariable)> Outputs, string? ResultVariable, SystemValues CallerSystem,
    string? ReturnDatabase, int? Options, string Arguments);

/// <summary>A call's arguments matched to the module's parameters.</summary>
/// <param name="Values">Per parameter, in order: the T-SQL giving its value.</param>
/// <param name="Variables">The caller's variables those values mention.</param>
/// <param name="Outputs">OUTPUT parameters and the caller variables they go back to.</param>
public sealed record CallBinding(ImmutableArray<string> Values, ImmutableArray<string> Variables, ImmutableArray<(string Parameter, string CallerVariable)> Outputs)
{
    /// <summary>The placeholder a parameter is declared as while it is bound, so it cannot clash with a caller variable of the same name.</summary>
    public static string Placeholder(int index) => $"@__kiln_p{index}";

    /// <summary>The variable that holds a frame's return code or function result.</summary>
    public const string ReturnValue = "@__kiln_rv";
}

/// <summary>
/// Matches a call's arguments to a module's parameters as SQL Server does, and builds the T-SQL the debugger needs
/// around a call. Pure. Where SQL Server would refuse the call (a missing parameter, too many arguments, an OUTPUT
/// argument for a parameter that is not OUTPUT) the binding gives the reason instead, and the debugger runs the
/// statement as one step, so the server raises its own error.
/// </summary>
public static class DebugCalls
{
    /// <summary>The binding of <paramref name="call"/> to <paramref name="module"/>, or null with <paramref name="reason"/>.</summary>
    public static CallBinding? Bind(CallInfo call, DebugModule module, out string? reason)
    {
        ArgumentNullException.ThrowIfNull(call);
        ArgumentNullException.ThrowIfNull(module);
        reason = null;
        var parameters = module.Parameters;
        if (parameters.Any(p => p.IsReadOnly))
        {
            reason = "it takes a table-valued parameter";
            return null;
        }
        if (parameters.Any(p => p.Type.Trim().StartsWith("cursor", StringComparison.OrdinalIgnoreCase)))
        {
            reason = "it takes a cursor parameter";
            return null;
        }

        var given = new CallArgument?[parameters.Length];
        var named = false;
        for (var i = 0; i < call.Arguments.Length; i++)
        {
            var a = call.Arguments[i];
            int at;
            if (a.Parameter is null)
            {
                if (named) { reason = "a positional argument follows a named one"; return null; }
                at = i;
                if (at >= parameters.Length) { reason = "it is given too many arguments"; return null; }
            }
            else
            {
                named = true;
                at = -1;
                for (var j = 0; j < parameters.Length && at < 0; j++)
                    if (string.Equals(parameters[j].Name, a.Parameter, StringComparison.OrdinalIgnoreCase)) at = j;
                if (at < 0) { reason = $"{a.Parameter} is not one of its parameters"; return null; }
            }
            if (given[at] is not null) { reason = $"{parameters[at].Name} is given twice"; return null; }
            if (a.IsOutput && !parameters[at].IsOutput) { reason = $"{parameters[at].Name} is not an OUTPUT parameter"; return null; }
            given[at] = a;
        }

        var values = ImmutableArray.CreateBuilder<string>();
        var variables = new List<string>();
        var outputs = ImmutableArray.CreateBuilder<(string, string)>();
        for (var i = 0; i < parameters.Length; i++)
        {
            var p = parameters[i];
            var a = given[i];
            if (a is null || a.IsDefault)
            {
                // A function's arguments are all required; DEFAULT is how a call asks for the default.
                if (p.Default is null || (a is null && call.IsFunction))
                {
                    reason = $"{p.Name} is not given and has no default";
                    return null;
                }
                values.Add(p.Default);
                continue;
            }
            values.Add(a.Sql);
            foreach (var v in a.Variables)
                if (!variables.Contains(v)) variables.Add(v);
            if (a.OutputVariable is { } output) outputs.Add((p.Name, output));
        }
        return new CallBinding(values.ToImmutable(), [.. variables], outputs.ToImmutable());
    }

    /// <summary>The DECLARE that evaluates a binding's values in the caller's scope, each as its parameter's type, under placeholder names.</summary>
    public static string BindSql(DebugModule module, CallBinding binding)
    {
        ArgumentNullException.ThrowIfNull(module);
        ArgumentNullException.ThrowIfNull(binding);
        var sql = new StringBuilder("DECLARE ");
        for (var i = 0; i < module.Parameters.Length; i++)
        {
            if (i > 0) sql.Append(", ");
            sql.Append(CultureInfo.InvariantCulture, $"{CallBinding.Placeholder(i)} {module.Parameters[i].Type} = {binding.Values[i]}");
        }
        return sql.Append(';').ToString();
    }

    /// <summary>
    /// The query that finds what <paramref name="call"/> names, as SQL Server would resolve it from the session's database: one
    /// row whose first column is <see cref="DebugBatch.CaptureColumn"/>, or none when there is no such object.
    /// </summary>
    public static string ResolveSql(CallInfo call)
    {
        ArgumentNullException.ThrowIfNull(call);
        var name = "N'" + call.Written.Replace("'", "''", StringComparison.Ordinal) + "'";
        // The catalog views of the module's own database; all_objects and all_sql_modules so system procedures are found and refused by name.
        var db = call.Database is null ? "" : CallInfo.Quote(call.Database) + ".";
        var dbName = call.Database is null ? "DB_NAME()" : "N'" + call.Database.Replace("'", "''", StringComparison.Ordinal) + "'";
        // The COMMIT is for SET IMPLICIT_TRANSACTIONS ON, under which the SELECT opens a transaction the script did not ask for.
        return $"""
            DECLARE @__kiln_id int = OBJECT_ID({name}), @__kiln_open int = @@TRANCOUNT;
            SELECT N'' AS [{DebugBatch.CaptureColumn}], o.object_id, RTRIM(o.type), {dbName}, s.name, o.name, m.definition,
                CAST(ISNULL(m.uses_native_compilation, 0) AS bit), o.is_ms_shipped, DB_NAME(), @@OPTIONS
            FROM {db}sys.all_objects o
            JOIN {db}sys.schemas s ON s.schema_id = o.schema_id
            LEFT JOIN {db}sys.all_sql_modules m ON m.object_id = o.object_id
            WHERE o.object_id = @__kiln_id;
            IF @__kiln_open = 0 AND @@TRANCOUNT > 0 COMMIT;
            """;
    }

    /// <summary>Reads the row <see cref="ResolveSql"/> returns.</summary>
    public static ModuleLookup ReadLookup(IReadOnlyList<object?> row)
    {
        ArgumentNullException.ThrowIfNull(row);
        object? At(int i) => i < row.Count && row[i] is not DBNull ? row[i] : null;
        return new ModuleLookup(
            Convert.ToInt32(At(1), CultureInfo.InvariantCulture), (At(2) as string ?? "").Trim(), At(3) as string ?? "", At(4) as string ?? "",
            At(5) as string ?? "", At(6) as string, At(7) is true, At(8) is true, At(9) as string ?? "", Convert.ToInt32(At(10) ?? 0, CultureInfo.InvariantCulture));
    }

    // The options a SET statement in a procedure changes for the session, by @@OPTIONS bit, and that a real return puts back.
    // ANSI_NULLS and QUOTED_IDENTIFIER are left out: a module keeps the ones it was created with whatever it sets.
    private static readonly (int Bit, string Name)[] Restorable =
    [
        (2, "IMPLICIT_TRANSACTIONS"), (8, "ANSI_WARNINGS"), (64, "ARITHABORT"), (128, "ARITHIGNORE"), (512, "NOCOUNT"),
        (4096, "CONCAT_NULL_YIELDS_NULL"), (8192, "NUMERIC_ROUNDABORT"), (16384, "XACT_ABORT"),
    ];

    /// <summary>The SET statements that put the session's options back to <paramref name="options"/> (<c>@@OPTIONS</c>).</summary>
    public static string RestoreOptionsSql(int options) =>
        string.Join(" ", Restorable.Select(o => $"SET {o.Name} {((options & o.Bit) != 0 ? "ON" : "OFF")};"));

    /// <summary>The statement that sets <paramref name="variable"/> to <paramref name="value"/>, a value of <paramref name="type"/> from the callee.</summary>
    public static string Assign(string variable, object? value, string type)
    {
        var literal = SqlLiteral.Of(value);
        // CAST to the callee's type first, so the caller's variable converts from that type as a real hand-back would.
        var typed = type.Trim().Equals("sql_variant", StringComparison.OrdinalIgnoreCase) ? literal : $"CAST({literal} AS {type})";
        return $"SET {variable} = {typed};";
    }
}
