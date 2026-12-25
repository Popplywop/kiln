using ConsoleForge.Core;

using Kiln.Data.Connections;
using Kiln.Data.Debugging;
using Kiln.Data.Execution;
using Kiln.Debugging;
using Kiln.Keys;
using Kiln.Results;

namespace Kiln;

// The T-SQL debugger. Kiln runs the script's control flow itself (DebugState, a pure reducer) and sends each statement to
// the buffer's session as a run of its own. Each commits as it would in a normal run, unless the session was started in
// rollback mode: then the debugger keeps a transaction open around everything, and asks at the end whether to commit it.
// Breakpoints and watches belong to the buffer and outlast a session.
internal sealed partial record KilnModel
{
    /// <summary>The active buffer's debugger; the other buffers' are on <see cref="Buffers.ScriptBuffer.Debugger"/>.</summary>
    public DebuggerState Debugger { get; init; } = new();

    /// <summary>What an edit, a format or a replace is told during a debug session.</summary>
    internal const string ReadOnlyWhileDebugging = "The editor is read-only while debugging; Shift+F5 stops.";

    /// <summary>Whether the active buffer is being debugged.</summary>
    public bool Debugging => Debugger.Session is not null;

    /// <summary>The debugger's messages, or null when <paramref name="msg"/> is not one of them.</summary>
    private Step? UpdateDebug(IMsg msg)
    {
        switch (msg)
        {
            case StartDebugMsg start:
                return StartDebug(DebugScript() with { Rollback = start.Rollback }, confirmed: false);
            case DebugGoMsg go:
                return DebugGo(go.Mode);
            case StopDebugMsg:
                return StopDebug();
            case ToggleBreakpointMsg t:
                return ToggleBreakpoint(t.Line ?? Editor.Text.CursorRow + 1);
            case ClearBreakpointsMsg:
                return (this with { Debugger = Debugger with { Breakpoints = [] }, ModuleBreakpoints = ModuleBreakpoints.Clear() }).Say("Breakpoints cleared, in procedures and functions too.");
            case ShowCallStackMsg:
                return ShowCallStack();
            case AddWatchMsg { Expression: { } expression }:
                return AddWatch(expression);
            case AddWatchMsg:
                return this with { Overlay = new WatchPromptOverlay(new TextInputState(Editor.Text.HasSelection ? Editor.Text.SelectedText.ReplaceLineEndings(" ") : "")) };
            case RemoveWatchMsg r:
                return RemoveWatch(r.Index);
            case DebugStepDoneMsg done when Run?.Id == done.RunId:
                return OnDebugStepDone(done.Outcome);
            case WatchesEvaluatedMsg w when Run?.Id == w.RunId:
                return OnWatchesEvaluated(w.Values);
            case DebugEndedMsg ended:
                return OnDebugEnded(ended);
        }
        return null;
    }

    /// <summary>The debugger's dialogs, or null when the open one is not theirs.</summary>
    private Step? UpdateDebugOverlay(IMsg msg)
    {
        switch (Overlay)
        {
            case DebugEndOverlay end when msg is KeyMsg k:
                {
                    var answer = k.Ctrl || k.Alt ? null : k.Character?.ToString().ToLowerInvariant();
                    if (answer == "c") return EndDebug(commit: true);
                    if (answer == "r") return EndDebug(commit: false);
                    if (k.Key == ConsoleKey.Enter) return EndDebug(commit: !end.RollbackByDefault);
                    if (k.Key == ConsoleKey.Escape)
                    {
                        var model = this with { Overlay = null };
                        return Debugger.Session is { } s
                            ? (model with { Debugger = Debugger with { Session = s with { StopRequested = false } } }).Say("Still debugging; Shift+F5 asks again.")
                            : model;
                    }
                    return this;
                }
            case DebugEndOverlay:
                return this;
            case DebugProdOverlay prod when msg is KeyMsg k:
                {
                    var answer = k.Ctrl || k.Alt ? null : k.Character?.ToString().ToLowerInvariant();
                    // Enter is not an answer: one choice changes prod for good, the other holds locks on it.
                    if (answer is "d" or "r") return (this with { Overlay = null }).StartDebug(prod.Request with { Rollback = answer == "r" }, confirmed: true);
                    return k.Key == ConsoleKey.Escape || answer is "c" or "n" ? (this with { Overlay = null }).Say("Not debugged.") : this;
                }
            case DebugProdOverlay:
                return this;
            case WatchRowsOverlay rows:
                return UpdateWatchRows(rows, msg);
            case WatchPromptOverlay prompt:
                switch (msg)
                {
                    case KeyMsg { Key: ConsoleKey.Escape }:
                        return this with { Overlay = null };
                    case KeyMsg { Key: ConsoleKey.Enter }:
                        return (this with { Overlay = null }).AddWatch(prompt.Input.Value);
                    case KeyMsg k:
                        return this with { Overlay = prompt with { Input = prompt.Input.HandleKey(k) } };
                    case PasteMsg p:
                        return this with { Overlay = prompt with { Input = prompt.Input.Insert(p.Text.ReplaceLineEndings(" ")) } };
                }
                return this;
        }
        return null;
    }

    // ── Starting ─────────────────────────────────────────────────────────────

    /// <summary>The text Alt+F5 debugs: the selection, or the whole buffer, marked as a debug request.</summary>
    internal RunRequest DebugScript()
    {
        var t = Editor.Text;
        if (!t.HasSelection) return new RunRequest(Editor.FullText, 1, t.Lines.Count, Debug: true);
        var (from, to) = (t.SelectionStart, t.SelectionEnd);
        return new RunRequest(t.SelectedText, from.Row + 1, to.Row + 1, Debug: true, StartColumn: from.Col);
    }

    private Step StartDebug() => StartDebug(DebugScript(), confirmed: false);

    /// <summary>
    /// Starts debugging <paramref name="request"/>; after the dangerous-statement question when <paramref name="confirmed"/>. On a prod
    /// connection the user says whether to do it in rollback mode, unless the request says so already.
    /// </summary>
    internal Step StartDebug(RunRequest request, bool confirmed)
    {
        if (NotAScript() is { } refused) return refused;
        if (Debugging) return Say("Already debugging: F5 continues, Shift+F5 stops.");
        if (Session is null && Opener is null && Deferred is { } restored) return RunOnDeferred(restored, request);
        if (Session is null && Opener is null) return Say("Not connected.", error: true);
        if (Run is not null || PendingRun is not null) return Say("A query is running.", error: true);
        if (Switching is not null) return Say("Still connecting to " + Switching.Name + ".", error: true);
        if (string.IsNullOrWhiteSpace(request.Script)) return Say("Nothing to debug.");
        // In rollback mode the debugger's transaction must be the outermost, or its rollback would not undo the script.
        if (request.Rollback == true && OpenTransactions > 0)
            return Say("Commit or roll back the open transaction first: debugging with rollback needs a transaction of its own.", error: true);

        var compiled = DebugCompiler.Compile(request.Script, request.StartLine, request.StartColumn, $"{ActiveId}_{NextRunId}");
        if (compiled.Program is not { } program)
        {
            var results = Results.ForNewRun();
            foreach (var e in compiled.Errors) results = results.Apply(new QueryError { BatchIndex = 0, Message = "Cannot debug: " + e, Severity = 16 });
            return (this with { Results = results.WithTab(ResultsTab.Messages) }).Say("Cannot debug: " + compiled.Errors[0], error: true);
        }
        if (!confirmed && DangerousIn(request.Script, request.StartLine, PlanMode.None) is { Count: > 0 } risky)
            return this with { Overlay = new ConfirmDangerousOverlay(request, risky) };
        if (request.Rollback is null && Env == ConnectionEnvironment.Prod) return this with { Overlay = new DebugProdOverlay(request) };
        if (Session is null) return ConnectThenRun(request);

        var rollback = request.Rollback == true;
        var tag = $"{ActiveId}_{NextRunId}";
        var advance = DebugState.Start(program, tag, rollback ? null : SystemValues.AsItRuns(OpenTransactions));
        var session = new DebugSession { State = advance.State, Tag = tag, Lines = (request.StartLine, request.LastLine), OpenBefore = OpenTransactions > 0 };
        var started = Results.ForNewRun() with { Debugging = true };
        started = started.Apply(new InfoMessage
        {
            BatchIndex = 0,
            Message = $"Debugging lines {request.StartLine}-{request.LastLine}"
                + (!rollback ? ". Changes are kept, as in a normal run."
                    : " inside a transaction; the end asks whether to commit or roll back" + (Env == ConnectionEnvironment.Prod ? " (roll back on this prod connection)." : ".")),
        });
        var model = this with
        {
            Debugger = Debugger with { Session = session, Locals = new ListState(), WatchList = new ListState(), CallStack = new ListState() },
            Results = started.WithTab(ResultsTab.Locals),
            Editor = Editor with { RunErrorLines = [] },
            Last = null,
        };
        return model.AfterAdvance(advance);
    }

    // ── Moving ───────────────────────────────────────────────────────────────

    private Step DebugGo(DebugMode mode)
    {
        if (Debugger.Session is not { } s) return mode == DebugMode.Continue ? Say("Not debugging.") : StartDebug();
        if (s.Ending) return Say("Ending the debug session…");
        if (Run is not null) return Say("The statement is still running; Esc cancels it.");
        if (s.State.Status == DebugStatus.Finished) return OpenEnd(finished: true);
        return AfterAdvance(s.State.Go(mode, DebugBreakpointSet));
    }

    private Step StopDebug()
    {
        if (Debugger.Session is not { } s) return Say("Not debugging.");
        if (s.Ending) return this;
        if (Run is { Debug: not null } run)
        {
            var stopping = this with { Debugger = Debugger with { Session = s with { StopRequested = true } } };
            if (run.Cancelling) return stopping;
            return (stopping with { Run = run with { Cancelling = true } }, Commands.CancelRun(run.Handle));
        }
        return OpenEnd(finished: s.State.Status == DebugStatus.Finished);
    }

    // What the interpreter did: its notes go to the Messages, an error it raised itself too; then either the next request
    // goes to the server, or the session has paused (watches are evaluated) or finished (the end question opens).
    private Step AfterAdvance(DebugAdvance advance)
    {
        if (Debugger.Session is not { } session) return this;
        var state = advance.State;
        var results = Results;
        foreach (var note in state.Notes) results = results.Apply(new InfoMessage { BatchIndex = 0, Message = note });
        if (state is { Status: DebugStatus.Paused, Error: { } kilns, ErrorFromKiln: true })
        {
            results = results.Apply(new QueryError
            {
                BatchIndex = 0, Message = kilns.Message, Number = kilns.Number, Severity = kilns.Severity, State = kilns.State,
                ScriptLine = kilns.ScriptLine, LineNumber = kilns.Line ?? 0,
            });
            state = state with { ErrorFromKiln = false };
        }
        var failed = state is { Status: DebugStatus.Paused, Error: not null };
        if (failed) results = results.WithTab(ResultsTab.Messages);
        // Any move puts the view back on the frame where execution is.
        session = session with { State = state.WithoutNotes(), ShownFrame = null };
        var model = (this with
        {
            Results = results,
            Debugger = Debugger with { Session = session, CallStack = Debugger.CallStack.WithCount(state.Frames.Count).MoveTo(0) },
            OpenTransactions = state.System.TranCount,
        }).WithFrameShown();
        if (failed) model = model.WithoutWatchRows();
        session = model.Debugger.Session!;
        // Marked once the editor shows the frame the error is in: its line is that frame's.
        if (advance.State is { Status: DebugStatus.Paused, Error: { ScriptLine: { } errorLine }, ErrorFromKiln: true })
            model = model with { Editor = model.Editor with { RunErrorLines = model.Editor.RunErrorLines.Add(errorLine) } };

        if (advance.Request is { } request)
            return session.StopRequested ? model.OpenEnd(finished: false) : model.StartDebugRun(new DebugStepWork(request, Results.Sets.Count + Results.PlanSets.Count), request.StartLine);

        if (state.CurrentSpan is { } span) model = model with { Editor = model.Editor.GoToLine(span.StartLine) };
        if (session.StopRequested) return model.OpenEnd(finished: state.Status == DebugStatus.Finished);
        var finished = state.Status == DebugStatus.Finished;
        if (model.WatchWork() is { } watches)
        {
            if (finished) model = model with { Debugger = model.Debugger with { Session = session with { EndAfterWatches = true } } };
            return model.StartDebugRun(watches, null);
        }
        return finished ? model.OpenEnd(finished: true) : model;
    }

    private Step StartDebugRun(DebugWork work, int? line)
    {
        var run = new Running.RunState
        {
            Id = NextRunId, Handle = new Running.RunHandle(), Script = "", StartLine = line ?? 1,
            TimeoutSeconds = EffectiveTimeout().Seconds, MaxRows = EffectiveMaxRows().Rows, Debug = work,
        };
        var span = work is DebugStepWork && Debugger.Session?.State.CurrentSpan is { } s ? (s.StartLine, s.EndLine) : ((int, int)?)null;
        return this with { Run = run, NextRunId = NextRunId + 1, Editor = Editor with { RunLines = span } };
    }

    private Step OnDebugStepDone(DebugOutcome outcome)
    {
        var model = this with { Run = null, Editor = Editor with { RunLines = null } };
        if (Debugger.Session is not { } session) return model;
        return model.AfterAdvance(session.State.Apply(outcome, model.DebugBreakpointSet));
    }

    private Step OnWatchesEvaluated(IReadOnlyList<WatchValue> values)
    {
        var model = this with { Run = null };
        if (Debugger.Session is not { } session) return model;
        model = model with
        {
            Debugger = Debugger with
            {
                Session = session with { WatchValues = [.. values], EndAfterWatches = false },
                WatchList = Debugger.WatchList.WithCount(values.Count),
            },
        };
        model = model.WithWatchRowsRefreshed(values);
        if (session.StopRequested || session.EndAfterWatches) return model.OpenEnd(finished: session.State.Status == DebugStatus.Finished);
        return model;
    }

    private DebugWatchWork? WatchWork()
    {
        if (Debugger.Watches.Count == 0 || Debugger.Session is not { } session) return null;
        var state = session.State;
        var rows = EffectiveMaxRows().Rows is > 0 and var limit ? limit : DebugState.DefaultWatchRows;
        return new DebugWatchWork([.. Debugger.Watches.Select(w => (w, state.WatchRequest(w, out var error, rows), error))]);
    }

    // ── Ending ───────────────────────────────────────────────────────────────

    // Asks about the open transaction, when there is one the session has to answer for: the debugger's own, or one the
    // script left. One that was open before is the user's, and stays as it is.
    private Step OpenEnd(bool finished)
    {
        if (Debugger.Session is { OpenBefore: var before, State.System: { RollbackMode: false } system } && (before || system.TranCount == 0)) return EndDebug(commit: null);
        return this with { Overlay = new DebugEndOverlay(finished, RollbackByDefault: Env == ConnectionEnvironment.Prod) };
    }

    private Step EndDebug(bool? commit)
    {
        if (Debugger.Session is not { } s) return this with { Overlay = null };
        if (Run is not null) return Say("Still running; wait for it, or Esc to cancel.");
        var model = (this with { Overlay = null, Debugger = Debugger with { Session = s with { Ending = true, StopRequested = false } } })
            .Say(commit switch { true => "Committing…", false => "Rolling back…", null => "Ending the debug session…" });
        return (model, DebugCommands.End(Session, commit, s.State.EndCleanupSql, ActiveId));
    }

    private Step OnDebugEnded(DebugEndedMsg ended)
    {
        if (Debugger.Session is not { } s) return this;
        // With nothing to commit there is nothing to try again: the session ends, and the error says what was left behind.
        if (ended is { Error: { } error, Commit: { } tried })
        {
            return (this with { Debugger = Debugger with { Session = s with { Ending = false } } })
                .Say($"Could not {(tried ? "commit" : "roll back")}: {error}", error: true);
        }
        var stopped = s.State.Status != DebugStatus.Finished;
        var (message, notice) = ended.Commit switch
        {
            true => ("Debugging ended; the transaction was committed.", "Debugging ended; committed."),
            false => ("Debugging ended; the transaction was rolled back.", "Debugging ended; rolled back."),
            null when ended.Error is { } left => ($"Debugging ended, but its temp tables and cursors could not be removed: {left}", "Debugging ended."),
            null when stopped => ("Debugging stopped. What the script changed so far is kept.", "Debugging stopped."),
            null => ("Debugging ended.", "Debugging ended."),
        };
        var results = Results.Apply(new InfoMessage { BatchIndex = 0, Message = message }) with { Debugging = false };
        if (results.Tab is ResultsTab.Locals or ResultsTab.Watch or ResultsTab.CallStack) results = results.WithTab(ResultsTab.Messages);
        return (this with
        {
            Debugger = Debugger with { Session = null },
            Results = results,
            OpenTransactions = ended.Remaining ?? OpenTransactions,
            Editor = ScriptEditorBack(s) with { RunLines = null },
        }).Say(notice);
    }

    // ── Breakpoints and watches ──────────────────────────────────────────────

    private Step ToggleBreakpoint(int line)
    {
        if (NotAScript() is { } refused) return refused;
        if (Debugger.Session?.ShownModule is { } module) return ToggleModuleBreakpoint(module, line);
        if (line < 1 || line > Editor.Text.Lines.Count) return Say($"No line {line}.", error: true);
        var next = Debugger.Toggled(line);
        return (this with { Debugger = next }).Say(next.Breakpoints.Contains(line) ? $"Breakpoint on line {line}." : $"Breakpoint on line {line} removed.");
    }

    private Step AddWatch(string expression)
    {
        expression = expression.Trim();
        if (expression.Length == 0) return this;
        var model = this with
        {
            Debugger = Debugger with { Watches = Debugger.Watches.Add(expression), WatchList = DebugList(Debugger.WatchList, Debugger.Watches.Count + 1).MoveTo(Debugger.Watches.Count) },
            Results = Results.Debugging ? Results.WithTab(ResultsTab.Watch) : Results,
        };
        var (next, cmd) = model.Rewatched();
        return (((KilnModel)next).Say("Watching " + expression), cmd);
    }

    private Step RemoveWatch(int? index)
    {
        if (index is not { } i) return (this with { Debugger = Debugger with { Watches = [], WatchList = new ListState() } }).Rewatched();
        if (i < 0 || i >= Debugger.Watches.Count) return this;
        var watches = Debugger.Watches.RemoveAt(i);
        return (this with { Debugger = Debugger with { Watches = watches, WatchList = Debugger.WatchList.WithCount(watches.Count) } }).Rewatched();
    }

    // The watch values again after the list changed, when the session is paused and the session free to ask.
    private Step Rewatched()
    {
        if (Debugger.Session is not { } s) return this;
        var cleared = this with { Debugger = Debugger with { Session = s with { WatchValues = [] } } };
        if (Run is not null || s.Ending || s.State.Status == DebugStatus.Running) return cleared;
        return cleared.WatchWork() is { } work ? cleared.StartDebugRun(work, null) : cleared;
    }

    /// <summary>The Locals, Watch and Call stack tabs' keys: the arrows move, in Watch <c>a</c> adds, <c>d</c> removes and Enter opens a query's rows, in Call stack Enter shows the frame.</summary>
    private Step DebugTabKey(KeyMsg key)
    {
        if (Results.Tab == ResultsTab.CallStack) return CallStackKey(key);
        if (Results.Tab == ResultsTab.Watch)
        {
            if (key is { Character: 'a' or 'i', Ctrl: false, Alt: false } or { Key: ConsoleKey.Insert }) return Route(new AddWatchMsg());
            if (key is { Character: 'd' or 'x', Ctrl: false, Alt: false } or { Key: ConsoleKey.Delete }) return RemoveWatch(Debugger.WatchList.SelectedIndex);
            if (key is { Key: ConsoleKey.Enter, Ctrl: false, Alt: false }) return OpenWatchRows();
            return this with { Debugger = Debugger with { WatchList = DebugList(Debugger.WatchList, Debugger.Watches.Count).HandleKey(key) } };
        }
        var count = ShownDebugFrame?.Visible.Count() ?? 0;
        return this with { Debugger = Debugger with { Locals = DebugList(Debugger.Locals, count).HandleKey(key) } };
    }

    // A debug tab's list with its rows counted and the pane's height known: without the height the list cannot tell when
    // the cursor has left the pane, so it never scrolled. The tabs draw in the rows the Messages log has.
    private ListState DebugList(ListState list, int count) => list.WithCount(count).WithViewport(Layout.LogRows);

    /// <summary>The debugger's ex commands (<c>:debug</c>, <c>:break</c>, <c>:step</c>, …), or null when <paramref name="ex"/> is none of them.</summary>
    private Step? DebugEx(VimExCommand ex)
    {
        var args = ex.Args.Trim();
        switch (ex.Name)
        {
            case "debug" when args.Length == 0:
                return StartDebug();
            case "debug":
                return args.Equals("rollback", StringComparison.OrdinalIgnoreCase) ? Route(new StartDebugMsg(Rollback: true)) : Say("Usage: :debug [rollback]", error: true);
            case "break" or "breakpoint":
                if (args.Length == 0) return ToggleBreakpoint(Editor.Text.CursorRow + 1);
                if (args.Equals("clear", StringComparison.OrdinalIgnoreCase)) return Route(new ClearBreakpointsMsg());
                return int.TryParse(args, out var line) ? ToggleBreakpoint(line) : Say("Usage: :break [line | clear]", error: true);
            case "step" or "stepover":
                return DebugGo(DebugMode.StepOver);
            case "stepin" or "stepinto":
                return DebugGo(DebugMode.StepInto);
            case "stepout" or "finish":
                return DebugGo(DebugMode.StepOut);
            case "continue" or "cont":
                return DebugGo(DebugMode.Continue);
            case "stop":
                return StopDebug();
            case "callstack" or "stack" or "bt":
                return ShowCallStack();
            case "frame" when int.TryParse(args, out var frame):
                return ShowFrame(frame);
            case "watch":
                return args.Length == 0 ? Route(new AddWatchMsg()) : AddWatch(args);
            case "unwatch":
                if (args.Length == 0 || args == "*") return RemoveWatch(null);
                return int.TryParse(args, out var n) ? RemoveWatch(n - 1) : Say("Usage: :unwatch [number | *]", error: true);
        }
        return null;
    }
}
