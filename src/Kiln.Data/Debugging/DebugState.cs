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
    /// <summary>Run one statement (a procedure it calls runs whole, unless it has a breakpoint) and stop at the next in this frame or a caller.</summary>
    StepOver,

    /// <summary>Like <see cref="StepOver"/>, but a procedure or scalar function the statement calls is entered and stopped in at its first statement.</summary>
    StepInto,

    /// <summary>Run until the current frame returns; at the top that is the end of the script. Breakpoints and errors still stop it.</summary>
    StepOut,

    /// <summary>Run until a breakpoint, an error or the end.</summary>
    Continue,
}

/// <summary>
/// One level of the call stack: the code it runs, where it is, and its variables. The script's frame is the first; each
/// procedure or function stepped into pushes one, with variables of its own.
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

    /// <summary>How the frame was called and hands its results back; null for the script's frame.</summary>
    public FrameCall? Call { get; init; }

    /// <summary>The variables the script declared, without the debugger's own (a module's return value).</summary>
    public IEnumerable<DebugVariable> Visible => Variables.Where(v => !v.Name.StartsWith("@__kiln_", StringComparison.Ordinal));

    /// <summary>A module frame's return code or function result so far, or null for the script.</summary>
    public DebugVariable? ReturnValue => Call is null ? null : Find(CallBinding.ReturnValue);
}

/// <summary>The breakpoints the interpreter stops at: the script's editor lines, and each module's lines by its key.</summary>
/// <param name="Script">Editor lines of the script.</param>
/// <param name="Modules">Lines of each module's definition, by <see cref="DebugModule.Key"/>.</param>
public sealed record DebugBreakpoints(IReadOnlySet<int> Script, IReadOnlyDictionary<string, IReadOnlySet<int>>? Modules = null)
{
    /// <summary>None at all.</summary>
    public static readonly DebugBreakpoints None = new(ImmutableHashSet<int>.Empty);

    /// <summary>The lines with a breakpoint in <paramref name="program"/>.</summary>
    public IReadOnlySet<int> For(DebugProgram program) =>
        program.Module is { } m ? Modules?.GetValueOrDefault(m.Key) ?? ImmutableHashSet<int>.Empty : Script;

    /// <summary>Whether a module <paramref name="call"/> could resolve to has breakpoints: then it is looked up rather than run whole.</summary>
    public bool MayBeIn(CallInfo call) => Modules?.Any(kv => kv.Value.Count > 0 && call.CouldBe(kv.Key)) == true;

    /// <summary>Whether the module <paramref name="key"/> has breakpoints.</summary>
    public bool In(string key) => Modules?.TryGetValue(key, out var lines) == true && lines.Count > 0;
}

/// <summary>What the request on the server is for, so its answer is taken the right way.</summary>
public enum DebugPhase
{
    /// <summary>A statement or condition of the current frame.</summary>
    Statement,

    /// <summary>The cleanup at the end of a batch.</summary>
    BatchCleanup,

    /// <summary>Looking up the procedure or function a call names.</summary>
    Resolve,

    /// <summary>Evaluating the call's arguments as its parameters' types, in the caller's scope.</summary>
    Bind,

    /// <summary>Switching to the database of a module that lives in another.</summary>
    Enter,

    /// <summary>A frame's return: OUTPUT parameters and the return value handed back, what it created removed.</summary>
    Return,

    /// <summary>Frames left because of an error: what they created removed.</summary>
    Unwind,
}

/// <summary>A call being stepped into, between looking it up and pushing its frame.</summary>
/// <param name="Call">The call.</param>
/// <param name="Lookup">What the server said it is.</param>
/// <param name="Program">Its body, compiled.</param>
/// <param name="Binding">Its arguments matched to its parameters.</param>
public sealed record PendingCall(CallInfo Call, ModuleLookup? Lookup = null, DebugProgram? Program = null, CallBinding? Binding = null);

/// <summary>Where execution goes once the frames an error left have been unwound.</summary>
/// <param name="Handle">The error, for the CATCH of the instruction the session is then at.</param>
/// <param name="MoveTo">Otherwise, the program counter to go to (the end of the outermost batch, for an error that aborts it).</param>
public sealed record DebugUnwind(CaughtError? Handle, int? MoveTo);

/// <summary>What one move of the interpreter gave: the next state, and the request to send when it needs the server.</summary>
/// <param name="State">The state.</param>
/// <param name="Request">What to run next, or null when it paused or finished.</param>
public readonly record struct DebugAdvance(DebugState State, DebugRequest? Request);

/// <summary>
/// The debugger's interpreter as a pure state machine. Kiln runs the control flow; every statement that touches data
/// is a <see cref="DebugRequest"/> the caller sends to the server (a command, never this record), whose
/// <see cref="DebugOutcome"/> it hands back to <see cref="Apply(DebugOutcome, DebugBreakpoints)"/>. Breakpoints are passed in on each move, since
/// the user can change them while paused.
/// </summary>
public sealed record DebugState
{
    // A script that loops without ever reaching the server (lbl: GOTO lbl) must not hang the UI.
    private const int LocalStepLimit = 100_000;

    /// <summary>How deep frames may nest, as SQL Server limits <c>@@NESTLEVEL</c>.</summary>
    public const int MaxNesting = 32;

    /// <summary>The call stack, the current frame last.</summary>
    public required ImmutableList<DebugFrame> Frames { get; init; }

    /// <summary>Paused, running or finished.</summary>
    public DebugStatus Status { get; init; }

    /// <summary>How far the move in progress goes.</summary>
    public DebugMode Mode { get; init; }

    /// <summary>For <see cref="DebugMode.StepOut"/>: the stack depth to pause below.</summary>
    public int StepOutDepth { get; init; }

    /// <summary>For <see cref="DebugMode.StepOver"/>: the stack depth to pause at or below, so a frame entered for its breakpoints is not stopped in otherwise.</summary>
    public int StepDepth { get; init; }

    /// <summary>Makes the temp tables of the frames' table variables unique to this session and frame.</summary>
    public string Tag { get; init; } = "0";

    /// <summary>Frames pushed so far, for their temp tables' names.</summary>
    public int FrameSerial { get; init; }

    /// <summary>What the last statement left.</summary>
    public SystemValues System { get; init; } = new();

    /// <summary>The error the session paused on, or null.</summary>
    public CaughtError? Error { get; init; }

    /// <summary>Whether Kiln raised <see cref="Error"/> itself (it never reached the server, so it is not in the Messages yet).</summary>
    public bool ErrorFromKiln { get; init; }

    /// <summary>Where the next move starts after pausing on <see cref="Error"/>: the next statement, or the end of the batch when the error aborted it.</summary>
    public int? ResumeAt { get; init; }

    /// <summary>The error aborted the batch inside a stepped-into frame: the next move leaves every frame and goes to the end of the script's batch.</summary>
    public bool ResumeUnwinds { get; init; }

    /// <summary>The request on the server, or null.</summary>
    public DebugRequest? Pending { get; init; }

    /// <summary>What <see cref="Pending"/> is for.</summary>
    public DebugPhase Phase { get; init; }

    /// <summary>Whether <see cref="Pending"/> is a batch's cleanup rather than a statement of the script.</summary>
    public bool CleaningUp => Phase == DebugPhase.BatchCleanup;

    /// <summary>The call being stepped into, while it is looked up and bound.</summary>
    public PendingCall? Calling { get; init; }

    /// <summary>Where an unwind in flight goes when it is done.</summary>
    public DebugUnwind? Unwinding { get; init; }

    /// <summary>What a procedure's return leaves in <c>@@ROWCOUNT</c> and the rest, while its hand-back is on the server.</summary>
    public SystemValues? Returning { get; init; }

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
    /// <param name="program">The script, compiled.</param>
    /// <param name="tag">Makes the temp tables of the frames it steps into unique to the session.</param>
    /// <param name="system">
    /// What the session starts with: <see cref="SystemValues.AsItRuns"/> to run the script as it is; null for rollback mode, in a
    /// transaction of the debugger's.
    /// </param>
    public static DebugAdvance Start(DebugProgram program, string tag = "0", SystemValues? system = null)
    {
        ArgumentNullException.ThrowIfNull(program);
        var state = new DebugState { Frames = [new DebugFrame(program, 0, [], [])], Mode = DebugMode.StepInto, Tag = tag, System = system ?? new SystemValues() };
        return state.Run(first: false, DebugBreakpoints.None);
    }

    /// <summary>The state with its notes taken.</summary>
    public DebugState WithoutNotes() => Notes.IsEmpty ? this : this with { Notes = [] };

    /// <summary>Moves on from a pause, with breakpoints in the script only.</summary>
    public DebugAdvance Go(DebugMode mode, IReadOnlySet<int> breakpoints) => Go(mode, new DebugBreakpoints(breakpoints));

    /// <summary>Moves on from a pause: <paramref name="mode"/> says how far.</summary>
    /// <param name="mode">Step, step out or continue.</param>
    /// <param name="breakpoints">Lines with a breakpoint, in the script and in modules.</param>
    public DebugAdvance Go(DebugMode mode, DebugBreakpoints breakpoints)
    {
        ArgumentNullException.ThrowIfNull(breakpoints);
        if (Status != DebugStatus.Paused) return new DebugAdvance(this, null);
        var s = this with
        {
            Mode = mode,
            StepOutDepth = mode == DebugMode.StepOut ? Frames.Count : 0,
            StepDepth = mode == DebugMode.StepOver ? Frames.Count : 0,
        };
        // After an error the failing statement is behind: the next move starts where it left the script, and pauses there when stepping.
        if (Error is not null)
        {
            s = s with { Error = null, ErrorFromKiln = false };
            if (s.ResumeUnwinds)
            {
                // It aborted the batch in a frame: every frame goes, as the server would end the whole batch the script called it from.
                s = (s with { ResumeUnwinds = false, ResumeAt = null, StepDepth = Math.Min(s.StepDepth, 1), StepOutDepth = Math.Min(s.StepOutDepth, 1) })
                    .Unwind(1, new DebugUnwind(null, Frames[0].Current?.BatchEnd ?? Frames[0].Program.Code.Length));
                return s.Settled(breakpoints);
            }
            s = s.MoveTo(ResumeAt ?? Frame.Pc + 1) with { ResumeAt = null };
            return s.Run(first: false, breakpoints);
        }
        return s.Run(first: true, breakpoints);
    }

    /// <summary>Takes the server's answer to <see cref="Pending"/>, with breakpoints in the script only.</summary>
    public DebugAdvance Apply(DebugOutcome outcome, IReadOnlySet<int> breakpoints) => Apply(outcome, new DebugBreakpoints(breakpoints));

    /// <summary>Takes the server's answer to <see cref="Pending"/> and moves on.</summary>
    /// <param name="outcome">How the request went.</param>
    /// <param name="breakpoints">Lines with a breakpoint, in the script and in modules.</param>
    public DebugAdvance Apply(DebugOutcome outcome, DebugBreakpoints breakpoints)
    {
        ArgumentNullException.ThrowIfNull(outcome);
        ArgumentNullException.ThrowIfNull(breakpoints);
        if (Pending is not { } request || Status != DebugStatus.Running) return new DebugAdvance(this, null);
        var phase = Phase;
        var s = this with { Pending = null, Steps = Steps + 1, Phase = DebugPhase.Statement };

        switch (phase)
        {
            case DebugPhase.BatchCleanup:
                s = s.EndBatch((EndBatchInstruction)Frame.Current!);
                return s.Run(first: false, breakpoints);
            case DebugPhase.Unwind:
                {
                    var then = s.Unwinding!;
                    s = s.WithTransaction(outcome) with { Unwinding = null };
                    if (outcome.Error is { } e) s = s with { Notes = s.Notes.Add("Could not remove what the frames left: " + e.Message) };
                    return s.AfterUnwind(then).Settled(breakpoints);
                }
            case DebugPhase.Resolve:
                return s.WithTransaction(outcome).Resolved(outcome, breakpoints);
            case DebugPhase.Enter:
                return s.WithTransaction(outcome).Entered(outcome, breakpoints);
        }

        var ins = Frame.Current!;
        s = s.WithTransaction(outcome);
        if (outcome.Cancelled)
        {
            if (phase == DebugPhase.Return)
            {
                // The frame is gone already: the call is over, without what it would have handed back.
                s = s.MoveTo(s.Frame.Pc + 1) with { Returning = null, Mode = DebugMode.StepInto, Notes = s.Notes.Add("Cancelled while returning: OUTPUT parameters and the return value were not handed back.") };
                return s.Run(first: false, breakpoints);
            }
            return new DebugAdvance(s with { Status = DebugStatus.Paused, Calling = null, Notes = s.Notes.Add("Cancelled; the statement can be run again.") }, null);
        }

        // Binding declares placeholders in the caller's scope: they are the callee's, not variables of the caller.
        if (phase != DebugPhase.Bind && (outcome.Completed || outcome.Caught is not null)) s = s.WithValues(request, outcome.Values, ins);
        if (phase == DebugPhase.Return && s.Returning is { } returned)
            s = s with { System = returned with { TranCount = outcome.System?.TranCount ?? s.System.TranCount, XactState = outcome.System?.XactState ?? returned.XactState }, Returning = null };
        else if (phase != DebugPhase.Bind && outcome.System is { } system)
            s = s with { System = system with { RollbackMode = System.RollbackMode, Doomed = System.Doomed }, Returning = null };
        s = s.WithDoomed(outcome);

        if (outcome.Caught is { } caught)
        {
            s = (s with { Calling = null }).Raise(InBatchLines(caught, ins), ins, catchable: true, abortsBatch: false, fromKiln: false);
            return s.Settled(breakpoints);
        }
        if (outcome.Error is { } error)
        {
            // The server's TRY did not catch it (it aborted the batch, or there is no TRY): the session stops on it.
            s = (s with { Calling = null }).Raise(InBatchLines(error, ins), ins, catchable: false, abortsBatch: !outcome.Completed, fromKiln: false);
            return new DebugAdvance(s, null);
        }

        switch (phase)
        {
            case DebugPhase.Bind:
                return s.Push(s.Calling!, outcome.Values, breakpoints);
            case DebugPhase.Return:
                return s.MoveTo(s.Frame.Pc + 1).Run(first: false, breakpoints);
        }
        s = ins switch
        {
            ConditionInstruction c => s.MoveTo(outcome.Condition ? s.Frame.Pc + 1 : c.FalseTarget),
            _ => s.MoveTo(s.Frame.Pc + 1),
        };
        return s.Run(first: false, breakpoints);
    }

    /// <summary>Rows a watched query keeps when no limit is given.</summary>
    public const long DefaultWatchRows = 1000;

    /// <summary>
    /// The request that evaluates <paramref name="expression"/> with the current variables, or null with <paramref name="error"/>
    /// when it does not parse. A SELECT, or the name of a temp table or table variable alone, asks for rows.
    /// </summary>
    /// <param name="expression">The watch as typed.</param>
    /// <param name="error">Why there is no request.</param>
    /// <param name="maxRows">Most rows a query keeps.</param>
    public DebugRequest? WatchRequest(string expression, out string? error, long maxRows = DefaultWatchRows)
    {
        ArgumentNullException.ThrowIfNull(expression);
        var frame = Frame;
        var query = WatchQuery.Read(expression, frame.Tables, maxRows, out error);
        if (error is not null) return null;
        if ((query ?? SqlRewriter.RewriteText(expression, frame.Tables, out error)) is not { } r) return null;
        var inputs = r.Variables.Select(frame.Find).OfType<DebugVariable>().Where(v => !v.IsTable).ToImmutableArray();
        return new DebugRequest(query is null ? DebugRequestKind.Watch : DebugRequestKind.WatchRows, r.Sql, 1, inputs, [], false, System, frame.Caught.LastOrDefault())
        {
            MaxRows = query is null ? 0 : maxRows,
        };
    }

    /// <summary>
    /// What ending the session must remove after its transaction ends: every frame's cursors, temp tables and table-variable
    /// stand-ins, and the database the script was in when it is stopped inside a module of another one. Null when nothing.
    /// </summary>
    public string? EndCleanupSql
    {
        get
        {
            var parts = new List<string?>();
            for (var i = Frames.Count - 1; i >= 1; i--) parts.Add(Frames[i].Program.Module?.PopCleanupSql);
            if (Frames.Count > 1)
            {
                if (Frames[1].Call?.Options is { } options) parts.Add(DebugCalls.RestoreOptionsSql(options));
                if (Frames.Skip(1).Select(f => f.Call?.ReturnDatabase).FirstOrDefault(d => d is not null) is { } database)
                    parts.Add($"USE {CallInfo.Quote(database)};");
            }
            foreach (var f in Frames) parts.Add(f.Program.CleanupSql);
            var sql = string.Join("\n", parts.OfType<string>().Distinct());
            return sql.Length == 0 ? null : sql;
        }
    }

    // ── Running ──────────────────────────────────────────────────────────────

    private DebugAdvance Run(bool first, DebugBreakpoints breakpoints)
    {
        var s = this with { Status = DebugStatus.Running };
        for (var local = 0; local < LocalStepLimit; local++)
        {
            var frame = s.Frame;
            if (frame.Current is not { } ins)
            {
                if (s.Frames.Count == 1) return new DebugAdvance(s with { Status = DebugStatus.Finished }, null);
                s = s.Return();
                if (s.Pending is { } handBack) return new DebugAdvance(s, handBack);
                continue;
            }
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
                    if (s.Pending is { } unwind) return new DebugAdvance(s, unwind);
                    continue;
                case EndBatchInstruction e when e.CleanupSql is { } cleanup:
                    {
                        var request = new DebugRequest(DebugRequestKind.Raw, cleanup, e.BatchStartLine, [], [], false, s.System, null);
                        return new DebugAdvance(s with { Pending = request, Phase = DebugPhase.BatchCleanup }, request);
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
                case ExecuteInstruction { Kind: StatementKind.Rollback } when s.System.Doomed > 0:
                    // The server has done it already, when the batch the error was in ended.
                    s = (s with { System = s.System with { Doomed = 0, RowCount = 0, Error = 0 } }).MoveTo(frame.Pc + 1);
                    continue;
                case ExecuteInstruction { Kind: StatementKind.Commit or StatementKind.Rollback } x when s.System.ScriptTranCount == 0 || s.System.Doomed > 0:
                    {
                        // Sent, it would end the debugger's own transaction in rollback mode; the server says this when there is none.
                        var commit = x.Kind == StatementKind.Commit;
                        var doomed = s.System.Doomed > 0;
                        var refused = new CaughtError(doomed ? 3930 : commit ? 3902 : 3903,
                            doomed ? "The current transaction cannot be committed and cannot support operations that write to the log file. Roll back the transaction."
                                : $"The {(commit ? "COMMIT" : "ROLLBACK")} TRANSACTION request has no corresponding BEGIN TRANSACTION.",
                            16, 1, x.Span!.Value.StartLine - x.BatchStartLine + 1, null, x.Span.Value.StartLine);
                        s = s.Raise(refused, ins, catchable: true, abortsBatch: doomed, fromKiln: true);
                        if (s.Status == DebugStatus.Paused) return new DebugAdvance(s, null);
                        if (s.Pending is { } unwinding) return new DebugAdvance(s, unwinding);
                        continue;
                    }
                case ExecuteInstruction { Call: { } call } when s.Mode == DebugMode.StepInto || breakpoints.MayBeIn(call):
                    {
                        // Step into, or a module the name may resolve to has breakpoints: what the name is has to be asked first.
                        var request = new DebugRequest(DebugRequestKind.Resolve, DebugCalls.ResolveSql(call), ins.Span?.StartLine ?? 1, [], [], false, s.System, null) { Call = call };
                        return new DebugAdvance(s with { Pending = request, Phase = DebugPhase.Resolve, Calling = new PendingCall(call) }, request);
                    }
                case ExecuteInstruction x:
                    {
                        if (x.NoStepReason is { } why && s.Mode == DebugMode.StepInto)
                            s = s with { Notes = s.Notes.Add($"Line {x.Span?.StartLine}: {why}; it runs as one step.") };
                        return s.RunAsOne(x);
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

    // The state as an advance: paused, waiting on a request, or running on.
    private DebugAdvance Settled(DebugBreakpoints breakpoints) =>
        Status == DebugStatus.Paused ? new DebugAdvance(this, null)
        : Pending is { } request ? new DebugAdvance(this, request)
        : Run(first: false, breakpoints);

    private DebugAdvance RunAsOne(ExecuteInstruction x)
    {
        // A table variable's stand-in is a table, not a value to read back.
        var request = RequestFor(x.Kind == StatementKind.Raw ? DebugRequestKind.Raw : DebugRequestKind.Statement, x.Sql, x, x.Variables,
            x.Kind == StatementKind.TableDeclare ? [] : x.Declares);
        return new DebugAdvance(this with { Pending = request, Phase = DebugPhase.Statement, Calling = null }, request);
    }

    private bool ShouldPause(Instruction ins, DebugBreakpoints breakpoints) => Mode switch
    {
        DebugMode.StepInto => true,
        DebugMode.StepOver => Frames.Count <= StepDepth || Hits(ins, breakpoints.For(Frame.Program)),
        DebugMode.StepOut => Frames.Count < StepOutDepth || Hits(ins, breakpoints.For(Frame.Program)),
        _ => Hits(ins, breakpoints.For(Frame.Program)),
    };

    private static bool Hits(Instruction ins, IReadOnlySet<int> breakpoints)
    {
        if (ins.Span is not { } span || breakpoints.Count == 0) return false;
        foreach (var line in breakpoints)
            if (span.Covers(line)) return true;
        return false;
    }

    // An error in a frame goes to a CATCH of a caller when the call was inside its TRY, so the server must catch it there too.
    private bool CallerInTry => Frames.Take(Frames.Count - 1).Any(f => f.Current is { Handlers.IsEmpty: false });

    private DebugRequest RequestFor(DebugRequestKind kind, string sql, Instruction ins, ImmutableArray<string> names, ImmutableArray<DeclaredVariable> declares)
    {
        var frame = Frame;
        var inputs = names.Select(frame.Find).OfType<DebugVariable>().Where(v => !v.IsTable).ToImmutableArray();
        return new DebugRequest(kind, sql, ins.Span?.StartLine ?? ins.BatchStartLine, inputs, declares, !ins.Handlers.IsEmpty || CallerInTry, System,
            ins.CatchDepth > 0 ? frame.Caught.LastOrDefault() : null);
    }

    // ── Calls ────────────────────────────────────────────────────────────────

    // What the name the call gives turned out to be: stepped into, or (with a note when stepping into) run as one statement.
    private DebugAdvance Resolved(DebugOutcome outcome, DebugBreakpoints breakpoints)
    {
        var call = Calling!.Call;
        var ins = (ExecuteInstruction)Frame.Current!;
        var s = this with { Calling = null };
        if (outcome.Cancelled)
            return new DebugAdvance(s with { Status = DebugStatus.Paused, Notes = s.Notes.Add("Cancelled; the statement can be run again.") }, null);

        var stepping = Mode == DebugMode.StepInto;
        string? why = null;
        DebugProgram? program = null;
        CallBinding? binding = null;
        if (outcome.Error is { } error) why = "it could not be looked up: " + error.Message;
        else if (outcome.Lookup is not { } lookup) why = "there is no such procedure or function in this database";
        else
        {
            // Looked up for its breakpoints only: a namesake without any runs whole.
            if (!stepping && !breakpoints.In(DebugModule.KeyOf(lookup.Database, lookup.Schema, lookup.Name))) return s.RunAsOne(ins);
            program = DebugCompiler.CompileModule(lookup, Frames.Count, $"{Tag}_f{FrameSerial + 1}", out why);
            if (program?.Module is { } module)
            {
                if (module.IsFunction != call.IsFunction) why = call.IsFunction ? "it is not a function" : "EXEC of a function runs as one step";
                else binding = DebugCalls.Bind(call, module, out why);
            }
        }
        if (binding is null || program is null)
        {
            if (stepping) s = s with { Notes = s.Notes.Add($"Line {ins.Span?.StartLine}: not stepping into {call.Written}: {why}; it runs as one step.") };
            return s.RunAsOne(ins);
        }

        if (Frames.Count > MaxNesting)
        {
            var line = ins.Span?.StartLine;
            var limit = new CaughtError(217, $"Maximum stored procedure, function, trigger, or view nesting level exceeded (limit {MaxNesting}).", 16, 1,
                line - ins.BatchStartLine + 1, null, line);
            return s.Raise(limit, ins, catchable: true, abortsBatch: true, fromKiln: true).Settled(breakpoints);
        }

        var pending = new PendingCall(call, outcome.Lookup, program, binding);
        s = s with { FrameSerial = FrameSerial + 1 };
        var parameters = program.Module!.Parameters;
        if (parameters.IsEmpty) return s.Push(pending, ImmutableDictionary<string, object?>.Empty, breakpoints);
        var declares = parameters.Select((p, i) => new DeclaredVariable(CallBinding.Placeholder(i), p.Type, true)).ToImmutableArray();
        var request = s.RequestFor(DebugRequestKind.Statement, DebugCalls.BindSql(program.Module, binding), ins, binding.Variables, declares);
        return new DebugAdvance(s with { Pending = request, Phase = DebugPhase.Bind, Calling = pending }, request);
    }

    // The callee's frame, with its parameters holding the values bound in the caller.
    private DebugAdvance Push(PendingCall pending, ImmutableDictionary<string, object?> values, DebugBreakpoints breakpoints)
    {
        var (call, lookup, program, binding) = (pending.Call, pending.Lookup!, pending.Program!, pending.Binding!);
        var module = program.Module!;
        var variables = ImmutableList.CreateBuilder<DebugVariable>();
        for (var i = 0; i < module.Parameters.Length; i++)
        {
            var p = module.Parameters[i];
            values.TryGetValue(CallBinding.Placeholder(i), out var value);
            variables.Add(new DebugVariable(p.Name, p.Type, value));
        }
        // A procedure returns 0 unless it says otherwise; a function's value is whatever its RETURN gives.
        variables.Add(new DebugVariable(CallBinding.ReturnValue, module.ReturnType, module.IsFunction ? null : 0));
        var arguments = string.Join(", ", variables.Take(module.Parameters.Length).Select(v => $"{v.Name} = {Shown(v.Value)}"));
        var otherDatabase = !string.Equals(lookup.Database, lookup.CurrentDatabase, StringComparison.OrdinalIgnoreCase);
        var frameCall = new FrameCall(binding.Outputs, call.ResultVariable, System, otherDatabase ? lookup.CurrentDatabase : null,
            module.SetsOptions ? lookup.Options : null, arguments);
        var frame = new DebugFrame(program, 0, variables.ToImmutable(), []) { Call = frameCall };
        var s = this with
        {
            Frames = Frames.Add(frame),
            Calling = null,
            // The callee's scope has no identity of its own yet; @@IDENTITY and the transaction are the session's.
            System = System with { RowCount = 0, Error = 0, ScopeIdentity = null },
        };
        if (otherDatabase)
        {
            var request = new DebugRequest(DebugRequestKind.Raw, $"USE {CallInfo.Quote(lookup.Database)};", 1, [], [], false, s.System, null);
            return new DebugAdvance(s with { Pending = request, Phase = DebugPhase.Enter }, request);
        }
        return s.Run(first: false, breakpoints);
    }

    private DebugAdvance Entered(DebugOutcome outcome, DebugBreakpoints breakpoints)
    {
        if (outcome.Error is null && !outcome.Cancelled) return Run(first: false, breakpoints);
        // The session could not go to the module's database: the call runs whole from the caller instead.
        var module = Frame.Program.Module!;
        var s = this with { Frames = Frames.RemoveAt(Frames.Count - 1), System = Frame.Call!.CallerSystem };
        s = s with { Notes = s.Notes.Add($"Not stepping into {module.DisplayName}: could not switch to {module.Database} ({outcome.Error?.Message ?? "cancelled"}); it runs as one step.") };
        return s.RunAsOne((ExecuteInstruction)s.Frame.Current!);
    }

    // The frame has run to its end: hand OUTPUT parameters and the return value back, remove what it created, and go on in the caller.
    private DebugState Return()
    {
        var callee = Frame;
        var call = callee.Call!;
        var module = callee.Program.Module!;
        var parts = new List<string>();
        if (module.PopCleanupSql is { } cleanup) parts.Add(cleanup);
        if (call.Options is { } options) parts.Add(DebugCalls.RestoreOptionsSql(options));
        if (call.ReturnDatabase is { } database) parts.Add($"USE {CallInfo.Quote(database)};");
        var assigned = new List<string>();
        foreach (var (parameter, target) in call.Outputs)
        {
            if (callee.Find(parameter) is not { } value) continue;
            parts.Add(DebugCalls.Assign(target, value.Value, value.Type));
            assigned.Add(target.ToLowerInvariant());
        }
        if (call.ResultVariable is { } result && callee.ReturnValue is { } returned)
        {
            parts.Add(DebugCalls.Assign(result, returned.Value, returned.Type));
            assigned.Add(result.ToLowerInvariant());
        }

        // SCOPE_IDENTITY() is the caller's again; @@ROWCOUNT and @@ERROR are what the procedure's last statement left, as after a real EXEC.
        var system = System with { ScopeIdentity = call.CallerSystem.ScopeIdentity };
        var s = this with { Frames = Frames.RemoveAt(Frames.Count - 1), System = system };
        var ins = s.Frame.Current!;
        if (assigned.Count > 0)
        {
            var request = s.RequestFor(DebugRequestKind.Statement, string.Join("\n", parts), ins, [.. assigned], []);
            // A function's value is the SET's: @@ROWCOUNT 1, as the statement that called it would leave.
            return s with { Pending = request, Phase = DebugPhase.Return, Returning = module.IsFunction ? null : system };
        }
        if (parts.Count > 0)
        {
            var request = new DebugRequest(DebugRequestKind.Raw, string.Join("\n", parts), ins.Span?.StartLine ?? 1, [], [], false, system, null);
            return s with { Pending = request, Phase = DebugPhase.Return, Returning = system };
        }
        return s.MoveTo(s.Frame.Pc + 1);
    }

    // Leaves the frames above `depth` because of an error: no OUTPUT hand-back, but what they created goes.
    private DebugState Unwind(int depth, DebugUnwind then)
    {
        var popped = Frames.Skip(depth).ToList();
        var parts = new List<string>();
        for (var i = popped.Count - 1; i >= 0; i--)
            if (popped[i].Program.Module?.PopCleanupSql is { } cleanup) parts.Add(cleanup);
        if (popped[0].Call?.Options is { } options) parts.Add(DebugCalls.RestoreOptionsSql(options));
        if (popped.Select(f => f.Call?.ReturnDatabase).FirstOrDefault(d => d is not null) is { } database) parts.Add($"USE {CallInfo.Quote(database)};");
        var s = this with
        {
            Frames = Frames.GetRange(0, depth),
            System = System with { ScopeIdentity = popped[0].Call?.CallerSystem.ScopeIdentity },
            Status = DebugStatus.Running,
        };
        if (parts.Count == 0) return s.AfterUnwind(then);
        var request = new DebugRequest(DebugRequestKind.Raw, string.Join("\n", parts), 1, [], [], false, s.System, null);
        return s with { Pending = request, Phase = DebugPhase.Unwind, Unwinding = then };
    }

    private DebugState AfterUnwind(DebugUnwind then)
    {
        if (then.MoveTo is { } pc) return MoveTo(pc);
        var ins = Frame.Current!;
        return Caught(then.Handle!, ins);
    }

    private static string Shown(object? value) => value switch
    {
        null or DBNull => "NULL",
        string text => "'" + text + "'",
        DateTime t => t.ToString("yyyy-MM-dd HH:mm:ss.FFFFFFF", global::System.Globalization.CultureInfo.InvariantCulture).TrimEnd('.'),
        _ => Convert.ToString(value, global::System.Globalization.CultureInfo.InvariantCulture) ?? "",
    };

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
        // Raised inside a module, it is that module's error: ERROR_PROCEDURE() names it, ERROR_LINE() counts in its definition.
        if (Frame.Program.Module is { } module && error.Procedure is null) error = error with { Procedure = module.Name };
        var s = this with { System = System with { Error = error.Number, RowCount = 0 } };
        if (catchable && !ins.Handlers.IsEmpty) return s.Caught(error, ins);
        if (catchable)
        {
            // No TRY in this frame: the nearest caller whose call is inside a TRY catches it, and the frames above it go.
            for (var i = Frames.Count - 2; i >= 0; i--)
                if (Frames[i].Current is { Handlers.IsEmpty: false }) return s.Unwind(i + 1, new DebugUnwind(error, null));
        }
        var resume = abortsBatch ? ins.BatchEnd : ins is ConditionInstruction c ? c.ExitTarget : Frame.Pc + 1;
        return s with
        {
            Status = DebugStatus.Paused, Error = error, ErrorFromKiln = fromKiln, ResumeAt = resume,
            ResumeUnwinds = abortsBatch && Frames.Count > 1,
        };
    }

    // The error goes to the CATCH of the innermost TRY `ins` is in, in the current frame.
    private DebugState Caught(CaughtError error, Instruction ins)
    {
        var frame = Frame;
        var handler = ins.Handlers[^1];
        var outer = frame.Program.Code[handler].CatchDepth - 1;
        var caught = (frame.Caught.Count > outer ? frame.Caught.GetRange(0, outer) : frame.Caught).Add(error);
        return WithFrame(frame with { Pc = handler, Caught = caught }) with { Status = DebugStatus.Running };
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
        if (System.RollbackMode && System.TranCount >= 1 && now == 0) s = s with { Notes = s.Notes.Add(EndedOurs) };
        return s;
    }

    // The debugger's transaction is the outermost; a ROLLBACK (or XACT_ABORT) of the script's ends it too.
    private const string EndedOurs = "The script rolled back the debugger's transaction with its own (ROLLBACK, or an error under XACT_ABORT): everything done so far is undone. A new one starts with the next statement.";

    // An error that a CATCH took doomed the transaction: the capture row still saw it, but the server rolled it back right
    // after, when the statement's batch ended. The script goes on seeing it, as it would in a real run.
    private DebugState WithDoomed(DebugOutcome outcome)
    {
        if (outcome.System is { XactState: -1 } seen)
        {
            var own = Math.Max(0, seen.TranCount - (System.RollbackMode ? 1 : 0));
            var s = this with { System = System with { TranCount = 0, XactState = 0, Doomed = own } };
            if (System.RollbackMode) s = s with { Notes = s.Notes.Add(EndedOurs) };
            return own == 0 ? s : s with
            {
                Notes = s.Notes.Add("The error doomed the transaction (XACT_STATE() is -1), and the server has rolled it back. Until ROLLBACK or the end of the batch, a real run would refuse to write anything; here it is written."),
            };
        }
        // A new transaction of the script's: what it sees is the server's again.
        return System.Doomed > 0 && System.TranCount > (System.RollbackMode ? 1 : 0) ? this with { System = System with { Doomed = 0 } } : this;
    }

    private DebugState EndBatch(EndBatchInstruction e)
    {
        var frame = Frame;
        // A module's body is one batch: the end of it is the procedure's return, which keeps what its last statement left.
        var system = frame.Program.Module is not null ? System
            : System with { RowCount = 0, Error = 0, ScopeIdentity = null, Doomed = 0 };
        var next = frame.Iteration < e.Repeat
            ? frame with { Pc = e.BatchStart, Iteration = frame.Iteration + 1, Variables = [], Caught = [] }
            // The last batch keeps its variables, so the Locals still show how the script ended.
            : frame with { Pc = frame.Pc + 1, Iteration = 1, Variables = frame.Pc + 1 >= frame.Program.Code.Length ? frame.Variables : [], Caught = [] };
        return (this with { System = system }).WithFrame(next);
    }
}
