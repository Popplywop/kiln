using System.Collections.Immutable;

namespace Kiln.Data.Debugging;

/// <summary>
/// A script compiled for the debugger: a flat list of instructions with jumps, so control flow (IF, WHILE, TRY,
/// GOTO, RETURN, GO) is Kiln's to run and every statement that touches data is one instruction sent to the server.
/// One program is one frame's code: the script's, or a procedure's or function's body, compiled when it is stepped
/// into (<see cref="DebugCompiler.CompileModule"/>) and run in a frame of its own.
/// </summary>
/// <param name="Code">The instructions, in order.</param>
/// <param name="Cursors">Every cursor the script declares, which stopping deallocates so the script can be debugged again.</param>
/// <param name="TempTables">The temp tables standing in for the script's table variables, dropped when debugging ends.</param>
/// <param name="Name">What the call stack calls this frame: <c>script</c>, or the module's <c>schema.name</c>.</param>
public sealed record DebugProgram(ImmutableArray<Instruction> Code, ImmutableArray<string> Cursors, ImmutableArray<string> TempTables, string Name = "script")
{
    /// <summary>The procedure or function this is the body of; null for the script.</summary>
    public DebugModule? Module { get; init; }

    /// <summary>T-SQL that deallocates the script's cursors and drops the table-variable stand-ins, whatever state they are in; null when there are none.</summary>
    public string? CleanupSql => Cleanup.Sql(Cursors, TempTables);
}

/// <summary>Where an instruction is in the editor.</summary>
/// <param name="StartLine">1-based editor line the statement starts on.</param>
/// <param name="EndLine">1-based editor line it ends on.</param>
/// <param name="StartColumn">0-based column of its first character on <paramref name="StartLine"/>.</param>
/// <param name="EndColumn">0-based column just past its last character on <paramref name="EndLine"/>.</param>
public readonly record struct SourceSpan(int StartLine, int EndLine, int StartColumn, int EndColumn)
{
    /// <summary>Whether <paramref name="line"/> is one of the lines it covers.</summary>
    public bool Covers(int line) => line >= StartLine && line <= EndLine;
}

/// <summary>A variable declared by a statement, with the type it was declared with.</summary>
/// <param name="Name">The name with its <c>@</c>, as written.</param>
/// <param name="Type">The type as written, e.g. <c>nvarchar(50)</c>.</param>
/// <param name="HasValue">Whether the declaration gives it a value; one without keeps the value it has when a loop declares it again.</param>
public sealed record DeclaredVariable(string Name, string Type, bool HasValue);

/// <summary>One step of a <see cref="DebugProgram"/>.</summary>
public abstract record Instruction
{
    /// <summary>The statement it comes from, or null for one the compiler made (the jump back of a loop): only an instruction with a span is a place to stop.</summary>
    public SourceSpan? Span { get; init; }

    /// <summary>Program counters of the CATCH blocks of the TRYs it is inside, outermost first. Empty outside any TRY.</summary>
    public ImmutableArray<int> Handlers { get; init; } = [];

    /// <summary>How many CATCH blocks it is inside, which is how many caught errors <c>ERROR_MESSAGE()</c> and its kin can see.</summary>
    public int CatchDepth { get; init; }

    /// <summary>Index of the <c>GO</c> batch it belongs to.</summary>
    public int Batch { get; init; }

    /// <summary>Editor line of the first line of its batch, for <c>ERROR_LINE()</c>, which counts from the top of the batch.</summary>
    public int BatchStartLine { get; init; } = 1;

    /// <summary>Program counter of its batch's <see cref="EndBatchInstruction"/>, where RETURN and an error that aborts the batch go.</summary>
    public int BatchEnd { get; init; }

    /// <summary>Whether the debugger can stop here.</summary>
    public bool IsStoppable => Span is not null;
}

/// <summary>What kind of statement an <see cref="ExecuteInstruction"/> is, where Kiln treats it specially.</summary>
public enum StatementKind
{
    /// <summary>Any statement Kiln only sends.</summary>
    Other,

    /// <summary><c>COMMIT</c>: refused when the script has no transaction of its own, since it would commit the debugger's.</summary>
    Commit,

    /// <summary><c>ROLLBACK</c> without a savepoint name: refused, likewise, when the script has no transaction of its own.</summary>
    Rollback,

    /// <summary>Declarations only, none with a value: kept on the client, nothing to send.</summary>
    LocalDeclare,

    /// <summary>A table variable's declaration, run as the CREATE TABLE of its temp table; skipped when a loop declares it again.</summary>
    TableDeclare,

    /// <summary>A statement that must be the only one in its batch (CREATE PROCEDURE and the like): sent alone, without the debugger's own lines.</summary>
    Raw,
}

/// <summary>A statement sent to the server, with the variables it uses bound to their current values.</summary>
/// <param name="Sql">The statement as sent: the script's text with table variables, <c>@@ROWCOUNT</c> and the like rewritten.</param>
/// <param name="Variables">The script variables it mentions (lower case, with <c>@</c>), bound before it runs and read back after.</param>
/// <param name="Declares">The variables it declares.</param>
/// <param name="Kind">How Kiln treats it.</param>
/// <param name="TableVariable">For <see cref="StatementKind.TableDeclare"/>: the variable and its temp table.</param>
public sealed record ExecuteInstruction(
    string Sql, ImmutableArray<string> Variables, ImmutableArray<DeclaredVariable> Declares, StatementKind Kind = StatementKind.Other,
    (string Variable, string TempTable)? TableVariable = null) : Instruction
{
    /// <summary>
    /// What a doomed transaction allows but would refuse here: a write to a table variable, which is a temp table while debugging,
    /// and cursors, which would be closed when the statement's batch ends and its transaction with it.
    /// </summary>
    public bool OutsideDoomed { get; init; }

    /// <summary>The procedure or scalar function the statement calls, which step into can go into; null when it calls none the debugger can step into.</summary>
    public CallInfo? Call { get; init; }

    /// <summary>Why step into runs this statement as one step although it calls something (dynamic SQL, a linked server); null otherwise.</summary>
    public string? NoStepReason { get; init; }
}

/// <summary>The predicate of an IF or WHILE, evaluated on the server; on false, execution goes to <paramref name="FalseTarget"/>.</summary>
/// <param name="Predicate">The boolean expression as sent.</param>
/// <param name="Variables">The variables it mentions.</param>
/// <param name="FalseTarget">Where to go when it is false or unknown.</param>
/// <param name="ExitTarget">The first instruction after the whole IF or WHILE: where an error in the predicate leaves the statement.</param>
public sealed record ConditionInstruction(string Predicate, ImmutableArray<string> Variables, int FalseTarget, int ExitTarget) : Instruction;

/// <summary>Go to <paramref name="Target"/>: BREAK, CONTINUE, GOTO, RETURN, or the compiler's jumps around ELSE and back to a loop's test.</summary>
/// <param name="Target">The program counter to go to.</param>
public sealed record JumpInstruction(int Target) : Instruction;

/// <summary>Nothing; marks the start of a CATCH block, so a caught error has an instruction inside it to land on.</summary>
public sealed record NopInstruction : Instruction;

/// <summary><c>THROW;</c> with no arguments in a CATCH block: raises the error being handled again.</summary>
public sealed record RethrowInstruction : Instruction;

/// <summary>The end of a <c>GO</c> batch: its variables go out of scope, its LOCAL cursors and table variables with them, and <c>GO n</c> repeats it.</summary>
/// <param name="BatchStart">Program counter of the batch's first instruction.</param>
/// <param name="Repeat">How many times the batch runs.</param>
/// <param name="CleanupSql">What ends the batch's local cursors and table variables, or null.</param>
public sealed record EndBatchInstruction(int BatchStart, int Repeat, string? CleanupSql) : Instruction;

/// <summary>Builds the T-SQL that removes cursors and temp tables whether or not they exist.</summary>
internal static class Cleanup
{
    public static string? Sql(IEnumerable<string> cursors, IEnumerable<string> tempTables)
    {
        var parts = new List<string>();
        foreach (var c in cursors)
            parts.Add($"IF CURSOR_STATUS('global', N'{c.Replace("'", "''", StringComparison.Ordinal)}') > -3 DEALLOCATE GLOBAL {Quote(c)};");
        foreach (var t in tempTables)
            parts.Add($"IF OBJECT_ID(N'tempdb..{t}') IS NOT NULL DROP TABLE {t};");
        return parts.Count == 0 ? null : string.Join("\n", parts);
    }

    private static string Quote(string name) => "[" + name.Replace("]", "]]", StringComparison.Ordinal) + "]";
}
