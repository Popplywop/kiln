using System.Collections.Immutable;

namespace Kiln.Data.Debugging;

/// <summary>Where a debug session is.</summary>
public enum DebugStatus
{
    /// <summary>Stopped at a statement, waiting for the user.</summary>
    Paused,

    /// <summary>A request is on the server; its outcome moves the session on.</summary>
    Running,

    /// <summary>Past the last statement.</summary>
    Finished,
}

/// <summary>How far a step goes.</summary>
public enum DebugMode
{
    /// <summary>Run one statement (a procedure it calls runs whole) and stop at the next.</summary>
    StepOver,

    /// <summary>Like <see cref="StepOver"/>; phase 2 will go into a procedure the statement calls.</summary>
    StepInto,

    /// <summary>Run until the current frame returns; at the top that is the end of the script. Breakpoints and errors still stop it.</summary>
    StepOut,

    /// <summary>Run until a breakpoint, an error or the end.</summary>
    Continue,
}

/// <summary>
/// One level of the call stack: the code it runs, where it is, and its variables. Phase 1 has only the script's
/// frame; phase 2 pushes one per procedure stepped into, each with variables of its own.
/// </summary>
/// <param name="Program">The code.</param>
/// <param name="Pc">The instruction to run next.</param>
/// <param name="Variables">The variables in scope, in the order they were declared.</param>
/// <param name="Caught">The errors the CATCH blocks the frame is in are handling, outermost first.</param>
/// <param name="Iteration">Which run of a <c>GO n</c> batch this is, from 1.</param>
public sealed record DebugFrame(DebugProgram Program, int Pc, ImmutableList<DebugVariable> Variables, ImmutableList<CaughtError> Caught, int Iteration = 1)
{
    /// <summary>The instruction at <see cref="Pc"/>, or null past the end.</summary>
    public Instruction? Current => Pc >= 0 && Pc < Program.Code.Length ? Program.Code[Pc] : null;

    /// <summary>The variable called <paramref name="name"/> (any case), or null.</summary>
    public DebugVariable? Find(string name) => Variables.FirstOrDefault(v => string.Equals(v.Name, name, StringComparison.OrdinalIgnoreCase));

    /// <summary>The table variables and the temp tables standing in for them, by lower-case name.</summary>
    public IReadOnlyDictionary<string, string> Tables => Variables.Where(v => v.IsTable).ToDictionary(v => v.Name.ToLowerInvariant(), v => v.TempTable!);
}

/// <summary>What one move of the interpreter gave: the next state, and the request to send when it needs the server.</summary>
/// <param name="State">The state.</param>
/// <param name="Request">What to run next, or null when it paused or finished.</param>
public readonly record struct DebugAdvance(DebugState State, DebugRequest? Request);

/// <summary>
/// The debugger's interpreter as a pure state machine. Kiln runs the control flow; every statement that touches data
/// is a <see cref="DebugRequest"/> the caller sends to the server (a command, never this record), whose
/// <see cref="DebugOutcome"/> it hands back to <see cref="Apply"/>. Breakpoints are passed in on each move, since
/// the user can change them while paused.
/// </summary>
public sealed record DebugState
{
    // A script that loops without ever reaching the server (lbl: GOTO lbl) must not hang the UI.
    private const int LocalStepLimit = 100_000;

    /// <summary>The call stack, the current frame last.</summary>
    public required ImmutableList<DebugFrame> Frames { get; init; }

    /// <summary>Paused, running or finished.</summary>
    public DebugStatus Status { get; init; }

    /// <summary>How far the move in progress goes.</summary>
    public DebugMode Mode { get; init; }

    /// <summary>For <see cref="DebugMode.StepOut"/>: the stack depth to pause below.</summary>
    public int StepOutDepth { get; init; }

    /// <summary>What the last statement left.</summary>
    public SystemValues System { get; init; } = new();

    /// <summary>The error the session paused on, or null.</summary>
    public CaughtError? Error { get; init; }

    /// <summary>Whether Kiln raised <see cref="Error"/> itself (it never reached the server, so it is not in the Messages yet).</summary>
    public bool ErrorFromKiln { get; init; }

    /// <summary>Where the next move starts after pausing on <see cref="Error"/>: the next statement, or the end of the batch when the error aborted it.</summary>
    public int? ResumeAt { get; init; }

    /// <summary>The request on the server, or null.</summary>
    public DebugRequest? Pending { get; init; }

    /// <summary>Whether <see cref="Pending"/> is a batch's cleanup rather than a statement of the script.</summary>
    public bool CleaningUp { get; init; }

    /// <summary>Things to tell the user since the caller last took them (<see cref="WithoutNotes"/>).</summary>
    public ImmutableList<string> Notes { get; init; } = [];

    /// <summary>Requests sent so far.</summary>
    public int Steps { get; init; }

    /// <summary>The current frame.</summary>
    public DebugFrame Frame => Frames[^1];

    /// <summary>The instruction the session is at, or null when finished.</summary>
    public Instruction? Current => Status == DebugStatus.Finished ? null : Frame.Current;

    /// <summary>The statement the session is stopped at, or about to run.</summary>
    public SourceSpan? CurrentSpan => Current?.Span;

    /// <summary>A session at the start of <paramref name="program"/>, paused at its first statement (or finished, for one with none).</summary>
    public static DebugAdvance Start(DebugProgram program)
    {
        ArgumentNullException.ThrowIfNull(program);
        var state = new DebugState { Frames = [new DebugFrame(program, 0, [], [])], Mode = DebugMode.StepInto };
        return state.Run(first: false, Breakpoints.None);
    }

    /// <summary>The state with its notes taken.</summary>
    public DebugState WithoutNotes() => Notes.IsEmpty ? this : this with { Notes = [] };

    /// <summary>Moves on from a pause: <paramref name="mode"/> says how far.</summary>
    /// <param name="mode">Step, step out or continue.</param>
    /// <param name="breakpoints">Editor lines with a breakpoint.</param>
    public DebugAdvance Go(DebugMode mode, IReadOnlySet<int> breakpoints)
    {
        if (Status != DebugStatus.Paused) return new DebugAdvance(this, null);
        var s = this with { Mode = mode, StepOutDepth = mode == DebugMode.StepOut ? Frames.Count : 0 };
        // After an error the failing statement is behind: the next move starts where it left the script, and pauses there when stepping.
        if (Error is not null)
        {
            s = s.MoveTo(ResumeAt ?? Frame.Pc + 1) with { Error = null, ErrorFromKiln = false, ResumeAt = null };
            return s.Run(first: false, breakpoints);
        }
        return s.Run(first: true, breakpoints);
    }

    /// <summary>Takes the server's answer to <see cref="Pending"/> and moves on.</summary>
    /// <param name="outcome">How the request went.</param>
    /// <param name="breakpoints">Editor lines with a breakpoint.</param>
    public DebugAdvance Apply(DebugOutcome outcome, IReadOnlySet<int> breakpoints)
    {
        ArgumentNullException.ThrowIfNull(outcome);
        if (Pending is not { } request || Status != DebugStatus.Running) return new DebugAdvance(this, null);
        var s = this with { Pending = null, Steps = Steps + 1 };

        if (s.CleaningUp)
        {
            s = (s with { CleaningUp = false }).EndBatch((EndBatchInstruction)Frame.Current!);
            return s.Run(first: false, breakpoints);
        }

        var ins = Frame.Current!;
        s = s.WithTransaction(outcome);
        if (outcome.Cancelled)
            return new DebugAdvance(s with { Status = DebugStatus.Paused, Notes = s.Notes.Add("Cancelled; the statement can be run again.") }, null);

        if (outcome.Completed || outcome.Caught is not null) s = s.WithValues(request, outcome.Values, ins);
        if (outcome.System is { } system) s = s with { System = system };

        if (outcome.Caught is { } caught)
        {
            s = s.Raise(InBatchLines(caught, ins), ins, catchable: true, abortsBatch: false, fromKiln: false);
            return s.Status == DebugStatus.Paused ? new DebugAdvance(s, null) : s.Run(first: false, breakpoints);
        }
        if (outcome.Error is { } error)
        {
            // The server's TRY did not catch it (it aborted the batch, or there is no TRY): the session stops on it.
            s = s.Raise(InBatchLines(error, ins), ins, catchable: false, abortsBatch: !outcome.Completed, fromKiln: false);
            return new DebugAdvance(s, null);
        }

        s = ins switch
        {
            ConditionInstruction c => s.MoveTo(outcome.Condition ? s.Frame.Pc + 1 : c.FalseTarget),
            _ => s.MoveTo(s.Frame.Pc + 1),
        };
        return s.Run(first: false, breakpoints);
    }

    /// <summary>The request that evaluates <paramref name="expression"/> with the current variables, or null with <paramref name="error"/> when it does not parse.</summary>
    public DebugRequest? WatchRequest(string expression, out string? error)
    {
        ArgumentNullException.ThrowIfNull(expression);
        var frame = Frame;
        if (SqlRewriter.RewriteText(expression, frame.Tables, out error) is not { } r) return null;
        var inputs = r.Variables.Select(frame.Find).OfType<DebugVariable>().Where(v => !v.IsTable).ToImmutableArray();
        return new DebugRequest(DebugRequestKind.Watch, r.Sql, 1, inputs, [], false, System, frame.Caught.LastOrDefault());
    }

    // ── Running ──────────────────────────────────────────────────────────────

    private DebugAdvance Run(bool first, IReadOnlySet<int> breakpoints)
    {
        var s = this with { Status = DebugStatus.Running };
        for (var local = 0; local < LocalStepLimit; local++)
        {
            var frame = s.Frame;
            if (frame.Current is not { } ins) return new DebugAdvance(s with { Status = DebugStatus.Finished }, null);
            if (!first && ins.IsStoppable && s.ShouldPause(ins, breakpoints)) return new DebugAdvance(s with { Status = DebugStatus.Paused }, null);
            first = false;

            switch (ins)
            {
                case JumpInstruction j:
                    s = s.MoveTo(j.Target);
                    continue;
                case NopInstruction:
                    s = s.MoveTo(frame.Pc + 1);
                    continue;
                case RethrowInstruction:
                    // Only compiled inside a CATCH, which is only entered with an error.
                    s = s.Raise(frame.Caught[^1], ins, catchable: true, abortsBatch: true, fromKiln: true);
                    if (s.Status == DebugStatus.Paused) return new DebugAdvance(s, null);
                    continue;
                case EndBatchInstruction e when e.CleanupSql is { } cleanup:
                    {
                        var request = new DebugRequest(DebugRequestKind.Raw, cleanup, e.BatchStartLine, [], [], false, s.System, null);
                        return new DebugAdvance(s with { Pending = request, CleaningUp = true }, request);
                    }
                case EndBatchInstruction e:
                    s = s.EndBatch(e);
                    continue;
                case ExecuteInstruction { Kind: StatementKind.LocalDeclare } x:
                    s = s.DeclareLocally(x).MoveTo(frame.Pc + 1);
                    continue;
                case ExecuteInstruction { Kind: StatementKind.TableDeclare, TableVariable: { } table } when frame.Find(table.Variable) is not null:
                    // Declared once per batch however often a loop passes it, as T-SQL does.
                    s = s.MoveTo(frame.Pc + 1);
                    continue;
                case ExecuteInstruction { Kind: StatementKind.Commit or StatementKind.Rollback } x when s.System.ScriptTranCount == 0:
                    {
                        // Sent, it would end the debugger's own transaction; the server says this when there is none.
                        var commit = x.Kind == StatementKind.Commit;
                        var refused = new CaughtError(commit ? 3902 : 3903,
                            $"The {(commit ? "COMMIT" : "ROLLBACK")} TRANSACTION request has no corresponding BEGIN TRANSACTION.",
                            16, 1, x.Span!.Value.StartLine - x.BatchStartLine + 1, null, x.Span.Value.StartLine);
                        s = s.Raise(refused, ins, catchable: true, abortsBatch: false, fromKiln: true);
                        if (s.Status == DebugStatus.Paused) return new DebugAdvance(s, null);
                        continue;
                    }
                case ExecuteInstruction x:
                    {
                        // A table variable's stand-in is a table, not a value to read back.
                        var request = s.RequestFor(x.Kind == StatementKind.Raw ? DebugRequestKind.Raw : DebugRequestKind.Statement, x.Sql, x, x.Variables,
                            x.Kind == StatementKind.TableDeclare ? [] : x.Declares);
                        return new DebugAdvance(s with { Pending = request }, request);
                    }
                case ConditionInstruction c:
                    {
                        var request = s.RequestFor(DebugRequestKind.Condition, c.Predicate, c, c.Variables, []);
                        return new DebugAdvance(s with { Pending = request }, request);
                    }
            }
            s = s.MoveTo(frame.Pc + 1);
        }
        return new DebugAdvance(s with
        {
            Status = DebugStatus.Paused,
            Notes = s.Notes.Add($"Paused after {LocalStepLimit:N0} jumps that never reached the server: the script seems to loop without doing anything."),
        }, null);
    }

    private bool ShouldPause(Instruction ins, IReadOnlySet<int> breakpoints) => Mode switch
    {
        DebugMode.StepOver or DebugMode.StepInto => true,
        DebugMode.StepOut => Frames.Count < StepOutDepth || Hits(ins, breakpoints),
        _ => Hits(ins, breakpoints),
    };

    private static bool Hits(Instruction ins, IReadOnlySet<int> breakpoints)
    {
        if (ins.Span is not { } span || breakpoints.Count == 0) return false;
        foreach (var line in breakpoints)
            if (span.Covers(line)) return true;
        return false;
    }

    private DebugRequest RequestFor(DebugRequestKind kind, string sql, Instruction ins, ImmutableArray<string> names, ImmutableArray<DeclaredVariable> declares)
    {
        var frame = Frame;
        var inputs = names.Select(frame.Find).OfType<DebugVariable>().Where(v => !v.IsTable).ToImmutableArray();
        return new DebugRequest(kind, sql, ins.Span?.StartLine ?? ins.BatchStartLine, inputs, declares, !ins.Handlers.IsEmpty, System,
            ins.CatchDepth > 0 ? frame.Caught.LastOrDefault() : null);
    }

    // ── Changing the state ───────────────────────────────────────────────────

    private DebugState MoveTo(int pc)
    {
        var frame = Frame;
        var depth = pc >= 0 && pc < frame.Program.Code.Length ? frame.Program.Code[pc].CatchDepth : 0;
        var caught = frame.Caught.Count > depth ? frame.Caught.GetRange(0, depth) : frame.Caught;
        return WithFrame(frame with { Pc = pc, Caught = caught });
    }

    private DebugState WithFrame(DebugFrame frame) => this with { Frames = Frames.SetItem(Frames.Count - 1, frame) };

    private DebugState Raise(CaughtError error, Instruction ins, bool catchable, bool abortsBatch, bool fromKiln)
    {
        var system = System with { Error = error.Number, RowCount = 0 };
        if (catchable && !ins.Handlers.IsEmpty)
        {
            var frame = Frame;
            var handler = ins.Handlers[^1];
            var outer = frame.Program.Code[handler].CatchDepth - 1;
            var caught = (frame.Caught.Count > outer ? frame.Caught.GetRange(0, outer) : frame.Caught).Add(error);
            return (this with { System = system }).WithFrame(frame with { Pc = handler, Caught = caught });
        }
        var resume = abortsBatch ? ins.BatchEnd : ins is ConditionInstruction c ? c.ExitTarget : Frame.Pc + 1;
        return this with { Status = DebugStatus.Paused, System = system, Error = error, ErrorFromKiln = fromKiln, ResumeAt = resume };
    }

    // The server counts ERROR_LINE() from the top of the batch it ran, which here is one statement; the script counts from its own batch.
    private static CaughtError InBatchLines(CaughtError error, Instruction ins) =>
        error.ScriptLine is { } line && error.Procedure is null ? error with { Line = line - ins.BatchStartLine + 1 } : error;

    private DebugState WithValues(DebugRequest request, ImmutableDictionary<string, object?> values, Instruction ins)
    {
        var frame = Frame;
        var variables = frame.Variables;
        foreach (var input in request.Inputs)
        {
            if (!values.TryGetValue(input.Name.ToLowerInvariant(), out var value)) continue;
            var i = variables.FindIndex(v => string.Equals(v.Name, input.Name, StringComparison.OrdinalIgnoreCase));
            if (i >= 0) variables = variables.SetItem(i, variables[i] with { Value = value });
        }
        if (ins is ExecuteInstruction { TableVariable: { } table } x)
        {
            variables = Declare(variables, new DebugVariable(x.Declares[0].Name, "TABLE", null, table.TempTable));
        }
        else
        {
            foreach (var d in request.Declares)
            {
                values.TryGetValue(d.Name.ToLowerInvariant(), out var value);
                variables = Declare(variables, new DebugVariable(d.Name, d.Type, value));
            }
        }
        return WithFrame(frame with { Variables = variables });
    }

    private DebugState DeclareLocally(ExecuteInstruction x)
    {
        var variables = Frame.Variables;
        foreach (var d in x.Declares)
        {
            // A DECLARE without a value that a loop passes again keeps what the variable holds, as T-SQL does.
            if (variables.Any(v => string.Equals(v.Name, d.Name, StringComparison.OrdinalIgnoreCase))) continue;
            variables = variables.Add(new DebugVariable(d.Name, d.Type, null));
        }
        return WithFrame(Frame with { Variables = variables });
    }

    private static ImmutableList<DebugVariable> Declare(ImmutableList<DebugVariable> variables, DebugVariable v)
    {
        var i = variables.FindIndex(x => string.Equals(x.Name, v.Name, StringComparison.OrdinalIgnoreCase));
        return i >= 0 ? variables.SetItem(i, v) : variables.Add(v);
    }

    private DebugState WithTransaction(DebugOutcome outcome)
    {
        var count = outcome.System?.TranCount ?? outcome.TranCount;
        if (count is not { } now) return this;
        var s = this with { System = System with { TranCount = now } };
        // The debugger's transaction was the outermost; a ROLLBACK (or XACT_ABORT) of the script's ended it too.
        if (System.TranCount >= 1 && now == 0)
            s = s with { Notes = s.Notes.Add("The script rolled back the debugger's transaction with its own (ROLLBACK, or an error under XACT_ABORT): everything done so far is undone. A new one starts with the next statement.") };
        return s;
    }

    private DebugState EndBatch(EndBatchInstruction e)
    {
        var frame = Frame;
        var system = new SystemValues(Identity: System.Identity, TranCount: System.TranCount, XactState: System.XactState, FetchStatus: System.FetchStatus);
        var next = frame.Iteration < e.Repeat
            ? frame with { Pc = e.BatchStart, Iteration = frame.Iteration + 1, Variables = [], Caught = [] }
            // The last batch keeps its variables, so the Locals still show how the script ended.
            : frame with { Pc = frame.Pc + 1, Iteration = 1, Variables = frame.Pc + 1 >= frame.Program.Code.Length ? frame.Variables : [], Caught = [] };
        return (this with { System = system }).WithFrame(next);
    }
}

/// <summary>Breakpoint sets the interpreter uses itself.</summary>
internal static class Breakpoints
{
    public static readonly IReadOnlySet<int> None = ImmutableHashSet<int>.Empty;
}
