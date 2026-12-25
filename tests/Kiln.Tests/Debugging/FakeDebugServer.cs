using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;

using Kiln.Data.Debugging;
using Kiln.Data.Execution;

namespace Kiln.Tests.Debugging;

/// <summary>
/// A stand-in for SQL Server that understands just enough T-SQL for the interpreter's tests: integer variables,
/// + and -, comparisons, PRINT, BEGIN TRAN/COMMIT/ROLLBACK, and a few ways to fail (1/0, THROW, RAISERROR, and
/// <c>ABORT</c>, which ends the batch as a conversion error would). Everything it was asked to run is kept in order.
/// </summary>
internal sealed partial class FakeDebugServer : IDebugExecutor
{
    public List<DebugRequest> Requests { get; } = [];

    public List<string> Printed { get; } = [];

    public int TranCount { get; set; } = 1;

    public bool XactAbort { get; set; }

    public long RowsAffected { get; set; } = 1;

    /// <summary>Procedures and functions the fake knows, by lower-case <c>schema.name</c>, as their definitions.</summary>
    public Dictionary<string, string> Modules { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The sys.objects type to report for a module, when it is not P or FN (a CLR procedure is PC).</summary>
    public Dictionary<string, string> ModuleTypes { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The fake's own database, which every module is in unless its name says otherwise.</summary>
    public string Database { get; set; } = "db";

    /// <summary>Temp tables dropped and databases switched to, in order.</summary>
    public List<string> Housekeeping { get; } = [];

    public DebugOutcome Answer(DebugRequest r)
    {
        Requests.Add(r);
        var vars = r.Inputs.ToDictionary(v => v.Name.ToLowerInvariant(), v => v.Value, StringComparer.OrdinalIgnoreCase);
        foreach (var d in r.Declares) vars[d.Name.ToLowerInvariant()] = null;

        if (r.Kind == DebugRequestKind.Resolve) return Resolve(r.Call!);
        if (r.Kind == DebugRequestKind.Raw)
        {
            foreach (var line in r.Sql.Split('\n')) Housekeep(line.Trim());
            return DebugOutcome.Ok() with { TranCount = TranCount };
        }

        try
        {
            var condition = false;
            long rowCount = 0;
            if (r.Kind == DebugRequestKind.Condition)
            {
                condition = Test(r.Sql, vars, r);
            }
            else
            {
                foreach (var line in r.Sql.Split('\n'))
                {
                    var statement = line.Trim().TrimEnd(';').Trim();
                    if (statement.Length == 0 || Housekeep(statement)) continue;
                    rowCount = Execute(statement, vars, r);
                }
            }
            return Done(r, vars, condition, rowCount);
        }
        catch (AbortException a)
        {
            if (XactAbort || a.Aborts) TranCount = XactAbort ? 0 : TranCount;
            var error = new CaughtError(a.Number, a.Message, 16, 1, 1, null, r.StartLine);
            if (r.InTry && !a.Aborts) return Done(r, vars, false, 0) with { Caught = error, System = new SystemValues(Error: a.Number, TranCount: TranCount) };
            return new DebugOutcome(!a.Aborts && !XactAbort, ImmutableDictionary<string, object?>.Empty, Error: error, TranCount: TranCount);
        }
    }

    private DebugOutcome Resolve(CallInfo call)
    {
        var key = $"{call.Schema ?? "dbo"}.{call.Name}";
        if (!Modules.TryGetValue(key, out var definition)) return DebugOutcome.Ok() with { TranCount = TranCount };
        var type = ModuleTypes.GetValueOrDefault(key) ?? (definition.Contains("FUNCTION", StringComparison.OrdinalIgnoreCase) ? "FN" : "P");
        var lookup = new ModuleLookup(Math.Abs(key.GetHashCode(StringComparison.OrdinalIgnoreCase)) % 100_000, type, call.Database ?? Database,
            call.Schema ?? "dbo", call.Name, definition, false, false, Database, 0);
        return DebugOutcome.Ok() with { TranCount = TranCount, Lookup = lookup };
    }

    // Kiln's own cleanup: dropping a frame's temp tables, switching database, putting options back.
    private bool Housekeep(string line)
    {
        if (line.StartsWith("IF OBJECT_ID", StringComparison.OrdinalIgnoreCase))
        {
            Housekeeping.Add(line[(line.IndexOf("DROP TABLE", StringComparison.Ordinal))..].TrimEnd(';'));
            return true;
        }
        if (line.StartsWith("USE ", StringComparison.OrdinalIgnoreCase))
        {
            Housekeeping.Add(line.TrimEnd(';'));
            return true;
        }
        return line.StartsWith("IF CURSOR_STATUS", StringComparison.OrdinalIgnoreCase) || line.StartsWith("SET NOCOUNT", StringComparison.OrdinalIgnoreCase)
            || line.StartsWith("SET IMPLICIT_TRANSACTIONS", StringComparison.OrdinalIgnoreCase);
    }

    private DebugOutcome Done(DebugRequest r, Dictionary<string, object?> vars, bool condition, long rowCount)
    {
        var values = vars.ToImmutableDictionary(StringComparer.OrdinalIgnoreCase);
        return new DebugOutcome(true, values, new SystemValues(RowCount: rowCount, TranCount: TranCount), Condition: condition, TranCount: TranCount);
    }

    private long Execute(string sql, Dictionary<string, object?> vars, DebugRequest r)
    {
        if (Declare().Match(sql) is { Success: true } d)
        {
            foreach (Match part in DeclarePart().Matches(d.Groups[1].Value))
                vars[part.Groups[1].Value.ToLowerInvariant()] = part.Groups[2].Success ? Eval(part.Groups[2].Value, vars, r) : null;
            return 0;
        }
        if (Assign().Match(sql) is { Success: true } a)
        {
            vars[a.Groups[1].Value.ToLowerInvariant()] = Eval(a.Groups[2].Value, vars, r);
            return 1;
        }
        if (sql.StartsWith("PRINT ", StringComparison.OrdinalIgnoreCase))
        {
            Printed.Add(Convert.ToString(Eval(sql[6..], vars, r)) ?? "NULL");
            return 0;
        }
        if (sql.Equals("BEGIN TRAN", StringComparison.OrdinalIgnoreCase)) { TranCount++; return 0; }
        if (sql.Equals("COMMIT", StringComparison.OrdinalIgnoreCase)) { TranCount--; return 0; }
        if (sql.Equals("ROLLBACK", StringComparison.OrdinalIgnoreCase)) { TranCount = 0; return 0; }
        if (sql.Equals("SET XACT_ABORT ON", StringComparison.OrdinalIgnoreCase)) { XactAbort = true; return 0; }
        if (sql.Equals("EXEC abort_batch", StringComparison.OrdinalIgnoreCase)) throw new AbortException(245, "Conversion failed.", aborts: true);
        if (sql.StartsWith("THROW ", StringComparison.OrdinalIgnoreCase))
        {
            var parts = sql[6..].Split(',');
            throw new AbortException(int.Parse(parts[0].Trim()), parts[1].Trim().Trim('\'', 'N'), aborts: false);
        }
        if (sql.Contains("1/0", StringComparison.Ordinal)) throw new AbortException(8134, "Divide by zero error encountered.", aborts: false);
        return RowsAffected;
    }

    private bool Test(string predicate, Dictionary<string, object?> vars, DebugRequest r)
    {
        var m = Comparison().Match(predicate.Trim());
        if (!m.Success) throw new InvalidOperationException("The fake cannot evaluate " + predicate);
        var left = Eval(m.Groups[1].Value, vars, r);
        var right = Eval(m.Groups[3].Value, vars, r);
        if (left is null || right is null) return false;
        var (a, b) = (Convert.ToInt64(left), Convert.ToInt64(right));
        return m.Groups[2].Value switch
        {
            "<" => a < b,
            ">" => a > b,
            "<=" => a <= b,
            ">=" => a >= b,
            "<>" => a != b,
            _ => a == b,
        };
    }

    private static object? Eval(string expr, Dictionary<string, object?> vars, DebugRequest r)
    {
        expr = expr.Trim();
        if (Cast().Match(expr) is { Success: true } cast) expr = cast.Groups[1].Value.Trim();
        if (expr.Contains("1/0", StringComparison.Ordinal)) throw new AbortException(8134, "Divide by zero error encountered.", aborts: false);
        if (expr.StartsWith("N'", StringComparison.Ordinal) || expr.StartsWith('\'')) return expr.TrimStart('N').Trim('\'');
        if (expr.Equals("NULL", StringComparison.OrdinalIgnoreCase)) return null;
        if (expr.Equals("@__kiln_rowcount", StringComparison.OrdinalIgnoreCase)) return r.System.RowCount;
        if (expr.Equals("@__kiln_error", StringComparison.OrdinalIgnoreCase)) return (long)r.System.Error;
        if (expr.Equals("@__kiln_error_message", StringComparison.OrdinalIgnoreCase)) return r.Handling?.Message;
        if (expr.Equals("@__kiln_error_number", StringComparison.OrdinalIgnoreCase)) return (long?)r.Handling?.Number;
        if (expr.Equals("@__kiln_error_procedure", StringComparison.OrdinalIgnoreCase)) return r.Handling?.Procedure;
        if (expr.Equals("@__kiln_error_line", StringComparison.OrdinalIgnoreCase)) return (long?)r.Handling?.Line;
        if (expr.Equals("(@@TRANCOUNT + @__kiln_tran_offset)", StringComparison.Ordinal)) return (long)r.System.ScriptTranCount;
        long total = 0;
        var sign = 1;
        foreach (var token in Tokens().Matches(expr).Select(t => t.Value))
        {
            if (token == "+") { sign = 1; continue; }
            if (token == "-") { sign = -1; continue; }
            var value = token.StartsWith('@')
                ? vars.TryGetValue(token.ToLowerInvariant(), out var v) ? v : throw new AbortException(137, $"Must declare the scalar variable \"{token}\".", aborts: true)
                : long.Parse(token);
            if (value is null) return null;
            total += sign * Convert.ToInt64(value);
        }
        return total;
    }

    public async IAsyncEnumerable<DebugEvent> RunAsync(DebugRequest request, int resultSetBase, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        await Task.Yield();
        var outcome = Answer(request);
        if (outcome.Error is { } e) yield return new DebugQueryEvent(new QueryError { BatchIndex = 0, Message = e.Message, Number = e.Number, Severity = 16, ScriptLine = request.StartLine });
        yield return new DebugCompleted(outcome);
    }

    public Task<WatchValue> WatchAsync(string expression, DebugRequest request, CancellationToken cancellationToken = default)
    {
        var vars = request.Inputs.ToDictionary(v => v.Name.ToLowerInvariant(), v => v.Value, StringComparer.OrdinalIgnoreCase);
        try { return Task.FromResult(new WatchValue(expression, Eval(request.Sql, vars, request), "bigint", null)); }
        catch (AbortException a) { return Task.FromResult(new WatchValue(expression, null, "", a.Message)); }
    }

    private sealed class AbortException(int number, string message, bool aborts) : Exception(message)
    {
        public int Number { get; } = number;

        public bool Aborts { get; } = aborts;
    }

    [GeneratedRegex(@"^CAST\((.*) AS [\w()]+\)$", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex Cast();

    [GeneratedRegex(@"^DECLARE\s+(.*)$", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex Declare();

    [GeneratedRegex(@"(@\w+)\s+\w+(?:\(\d+\))?(?:\s*=\s*([^,]+))?", RegexOptions.IgnoreCase)]
    private static partial Regex DeclarePart();

    [GeneratedRegex(@"^(?:SET|SELECT)\s+(@\w+)\s*=\s*(.+)$", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex Assign();

    [GeneratedRegex(@"^(.+?)\s*(<=|>=|<>|<|>|=)\s*(.+)$", RegexOptions.Singleline)]
    private static partial Regex Comparison();

    [GeneratedRegex(@"@\w+|\d+|[+-]")]
    private static partial Regex Tokens();
}

/// <summary>Drives a debug session against an executor, as the model does with its commands.</summary>
internal static class DebugDriver
{
    /// <summary>Sends requests until the session pauses or finishes.</summary>
    public static DebugState Settle(DebugAdvance advance, FakeDebugServer server, IReadOnlySet<int>? breakpoints = null)
    {
        var bps = breakpoints ?? ImmutableHashSet<int>.Empty;
        var (state, request) = advance;
        var guard = 0;
        while (request is not null)
        {
            if (++guard > 10_000) throw new InvalidOperationException("The session never settled.");
            (state, request) = state.Apply(server.Answer(request), bps);
        }
        return state;
    }

    public static DebugState Start(string script, FakeDebugServer server, SystemValues? system = null)
    {
        var compiled = DebugCompiler.Compile(script);
        Assert.Empty(compiled.Errors);
        return Settle(DebugState.Start(compiled.Program!, system: system), server);
    }

    public static DebugState Go(this DebugState state, DebugMode mode, FakeDebugServer server, params int[] breakpoints) =>
        Settle(state.Go(mode, breakpoints.ToImmutableHashSet()), server, breakpoints.ToImmutableHashSet());

    /// <summary>Sends requests until the session pauses or finishes, with breakpoints in modules too.</summary>
    public static DebugState Settle(DebugAdvance advance, FakeDebugServer server, DebugBreakpoints breakpoints)
    {
        var (state, request) = advance;
        var guard = 0;
        while (request is not null)
        {
            if (++guard > 10_000) throw new InvalidOperationException("The session never settled.");
            (state, request) = state.Apply(server.Answer(request), breakpoints);
        }
        return state;
    }

    public static DebugState Go(this DebugState state, DebugMode mode, FakeDebugServer server, DebugBreakpoints breakpoints) =>
        Settle(state.Go(mode, breakpoints), server, breakpoints);

    public static DebugState Into(this DebugState state, FakeDebugServer server) => state.Go(DebugMode.StepInto, server);

    public static DebugState Out(this DebugState state, FakeDebugServer server) => state.Go(DebugMode.StepOut, server);

    public static DebugState Step(this DebugState state, FakeDebugServer server) => state.Go(DebugMode.StepOver, server);

    public static object? Var(this DebugState state, string name) => state.Frame.Find(name)?.Value;

    public static int? Line(this DebugState state) => state.CurrentSpan?.StartLine;
}
