using System.Collections.Immutable;

using Kiln.Data.Execution;

namespace Kiln.Data.Debugging;

/// <summary>A script variable as the debugger holds it between statements.</summary>
/// <param name="Name">The name with its <c>@</c>, as first declared.</param>
/// <param name="Type">The declared type, or <c>TABLE</c> for a table variable.</param>
/// <param name="Value">The value as SqlClient read it; null for SQL NULL.</param>
/// <param name="TempTable">For a table variable, the temp table standing in for it.</param>
public sealed record DebugVariable(string Name, string Type, object? Value, string? TempTable = null)
{
    /// <summary>Whether it is a table variable, which lives on the server and is never bound as a value.</summary>
    public bool IsTable => TempTable is not null;
}

/// <summary>
/// What T-SQL keeps per statement or per session that the script may ask for, as the last statement left it. Each
/// statement runs in a batch of its own, so these are read in that batch, right after it, and given to the next
/// statement in place of the functions.
/// </summary>
/// <param name="RowCount"><c>@@ROWCOUNT</c>.</param>
/// <param name="Error"><c>@@ERROR</c>.</param>
/// <param name="ScopeIdentity"><c>SCOPE_IDENTITY()</c>.</param>
/// <param name="Identity"><c>@@IDENTITY</c>.</param>
/// <param name="TranCount">The session's <c>@@TRANCOUNT</c>, the debugger's own transaction included when there is one.</param>
/// <param name="XactState">The session's <c>XACT_STATE()</c>; what the script sees is <see cref="ScriptXactState"/>.</param>
/// <param name="FetchStatus"><c>@@FETCH_STATUS</c>.</param>
public sealed record SystemValues(long RowCount = 0, int Error = 0, object? ScopeIdentity = null, object? Identity = null, int TranCount = 1, int XactState = 1, int FetchStatus = -1)
{
    /// <summary>
    /// The debugger keeps a transaction of its own open around the script, so everything can be rolled back at the end.
    /// False for a session that runs the script as it is, where each statement commits as it would in a normal run.
    /// </summary>
    public bool RollbackMode { get; init; } = true;

    /// <summary>
    /// The transactions the script had open when an error doomed them (<c>XACT_STATE()</c> -1), or 0. The server rolls a doomed
    /// transaction back at the end of the batch, which here is one statement; in a real run it lives on, unusable, until the
    /// script's ROLLBACK or the end of its batch. Until then every statement is sent with a doomed transaction made for it
    /// (<see cref="DebugBatch"/>), so the server refuses what it would refuse in a real run.
    /// </summary>
    public int Doomed { get; init; }

    /// <summary>What the script's <c>@@TRANCOUNT</c> is: the session's less the debugger's, or the doomed transaction's.</summary>
    public int ScriptTranCount => Doomed > 0 ? Doomed : Math.Max(0, TranCount - (RollbackMode ? 1 : 0));

    /// <summary>What the script's <c>XACT_STATE()</c> is.</summary>
    public int ScriptXactState => Doomed > 0 ? -1 : ScriptTranCount == 0 ? 0 : XactState;

    /// <summary>What a session starts with that runs the script as it is, on a connection with <paramref name="openTransactions"/> open.</summary>
    public static SystemValues AsItRuns(int openTransactions = 0) =>
        new(TranCount: openTransactions, XactState: openTransactions > 0 ? 1 : 0) { RollbackMode = false };
}

/// <summary>An error as <c>ERROR_MESSAGE()</c> and its kin report it in a CATCH block.</summary>
/// <param name="Number">Error number.</param>
/// <param name="Message">Message text.</param>
/// <param name="Severity">Severity.</param>
/// <param name="State">State.</param>
/// <param name="Line">Line in the batch, as <c>ERROR_LINE()</c> counts; null when unknown.</param>
/// <param name="Procedure">Procedure, function or trigger it was raised in, or null.</param>
/// <param name="ScriptLine">The editor line it points at, or null.</param>
public sealed record CaughtError(int Number, string Message, int Severity = 16, int State = 1, int? Line = null, string? Procedure = null, int? ScriptLine = null);

/// <summary>What a request asks the server to do.</summary>
public enum DebugRequestKind
{
    /// <summary>Run a statement.</summary>
    Statement,

    /// <summary>Evaluate the predicate of an IF or WHILE.</summary>
    Condition,

    /// <summary>Evaluate a watch expression.</summary>
    Watch,

    /// <summary>Run a watch that is a query, for its rows.</summary>
    WatchRows,

    /// <summary>Run Kiln's own T-SQL as it is (the end of a batch), outside the script.</summary>
    Raw,

    /// <summary>Find the procedure or function a call names (<see cref="DebugRequest.Call"/>), to step into it.</summary>
    Resolve,
}

/// <summary>One trip to the server the interpreter needs before it can go on. Plain data; see <see cref="DebugBatch"/> for what is sent.</summary>
/// <param name="Kind">What to do.</param>
/// <param name="Sql">The statement, predicate or expression (already rewritten).</param>
/// <param name="StartLine">Editor line of the first line of <paramref name="Sql"/>, so messages point into the editor.</param>
/// <param name="Inputs">The variables it uses, bound before it runs and read back after.</param>
/// <param name="Declares">Variables it declares, read back after.</param>
/// <param name="InTry">Whether it is inside a TRY block, so an error is caught on the server and goes to the CATCH.</param>
/// <param name="System">What the last statement left, for <c>@@ROWCOUNT</c> and its kin.</param>
/// <param name="Handling">The error the enclosing CATCH block is handling, for <c>ERROR_MESSAGE()</c> and its kin; null outside one.</param>
public sealed record DebugRequest(
    DebugRequestKind Kind, string Sql, int StartLine, ImmutableArray<DebugVariable> Inputs, ImmutableArray<DeclaredVariable> Declares,
    bool InTry, SystemValues System, CaughtError? Handling)
{
    /// <summary>For <see cref="DebugRequestKind.Resolve"/>: the call whose target is looked up.</summary>
    public CallInfo? Call { get; init; }

    /// <summary>Runs outside the script's doomed transaction, when it has one (<see cref="SystemValues.Doomed"/>).</summary>
    public bool OutsideDoomed { get; init; }

    /// <summary>For <see cref="DebugRequestKind.WatchRows"/>: the most rows to keep.</summary>
    public long MaxRows { get; init; }
}

/// <summary>How a <see cref="DebugRequest"/> went.</summary>
/// <param name="Completed">The statement ran to its end, error or not, and the values after it were read; false when an error aborted the batch or the run was cancelled.</param>
/// <param name="Values">The variables after it ran, by lower-case name.</param>
/// <param name="System">What it left, when read.</param>
/// <param name="Caught">The error the server's TRY caught (only for a request <see cref="DebugRequest.InTry"/>).</param>
/// <param name="Error">The first error it reported outside a TRY, or one no TRY could catch.</param>
/// <param name="Cancelled">The user cancelled it.</param>
/// <param name="Condition">For a condition: true, or false for false or unknown.</param>
/// <param name="TranCount">The session's <c>@@TRANCOUNT</c> afterwards, when it could be read.</param>
public sealed record DebugOutcome(
    bool Completed, ImmutableDictionary<string, object?> Values, SystemValues? System = null, CaughtError? Caught = null, CaughtError? Error = null,
    bool Cancelled = false, bool Condition = false, int? TranCount = null)
{
    /// <summary>For <see cref="DebugRequestKind.Resolve"/>: what the name is, or null when there is no such object.</summary>
    public ModuleLookup? Lookup { get; init; }

    /// <summary>A statement that ran without trouble and changed nothing Kiln tracks.</summary>
    public static DebugOutcome Ok(SystemValues? system = null) => new(true, ImmutableDictionary<string, object?>.Empty, system);
}

/// <summary>A watch expression's value after a step.</summary>
/// <param name="Expression">The expression as typed.</param>
/// <param name="Value">Its value, or null for NULL.</param>
/// <param name="Type">The SQL type of the value, as the server described the column.</param>
/// <param name="Error">Why it could not be evaluated, or null.</param>
public sealed record WatchValue(string Expression, object? Value, string Type, string? Error)
{
    /// <summary>The rows of a watch that is a query; null for an expression, which has a <see cref="Value"/>.</summary>
    public WatchRows? Rows { get; init; }
}

/// <summary>What a watched query returned.</summary>
/// <param name="Columns">Its columns.</param>
/// <param name="Rows">Its rows, up to the limit.</param>
/// <param name="More">It had more rows than were kept.</param>
public sealed record WatchRows(IReadOnlyList<ColumnInfo> Columns, IReadOnlyList<object?[]> Rows, bool More);
