using System.Collections.Immutable;

using ConsoleForge.Core;

using Kiln.Data.Debugging;

namespace Kiln.Debugging;

/// <summary>
/// One buffer's debugger: its breakpoints and watch expressions, which outlast a debug session, and the session
/// itself while one runs. Plain data in the model; the interpreter is <see cref="DebugState"/>, a pure reducer too.
/// </summary>
internal sealed record DebuggerState
{
    /// <summary>1-based editor lines with a breakpoint.</summary>
    public ImmutableSortedSet<int> Breakpoints { get; init; } = [];

    /// <summary>T-SQL expressions evaluated after each step, in the order added.</summary>
    public ImmutableList<string> Watches { get; init; } = [];

    /// <summary>The debug session, or null when the buffer is not being debugged.</summary>
    public DebugSession? Session { get; init; }

    /// <summary>The Locals tab's cursor and scroll.</summary>
    public ListState Locals { get; init; } = new();

    /// <summary>The Watch tab's cursor and scroll.</summary>
    public ListState WatchList { get; init; } = new();

    /// <summary>The Call stack tab's cursor and scroll; row 0 is the top frame.</summary>
    public ListState CallStack { get; init; } = new();

    /// <summary>Whether a debug session is open.</summary>
    public bool Active => Session is not null;

    /// <summary>A breakpoint on <paramref name="line"/> added, or taken away when there is one.</summary>
    public DebuggerState Toggled(int line) =>
        this with { Breakpoints = Breakpoints.Contains(line) ? Breakpoints.Remove(line) : Breakpoints.Add(line) };

    /// <summary>
    /// The breakpoints moved with an edit that added or removed lines, so each stays on the statement it was set on.
    /// Where the edit was is taken from the cursor, before and after: lines past it move by the difference, and a
    /// breakpoint on a line that was removed goes with it.
    /// </summary>
    public DebuggerState Shifted(TextAreaState before, TextAreaState after)
    {
        var delta = after.Lines.Count - before.Lines.Count;
        if (delta == 0 || Breakpoints.IsEmpty) return this;
        var pivot = Math.Min(before.CursorRow, after.CursorRow) + 1;
        var moved = ImmutableSortedSet.CreateBuilder<int>();
        foreach (var line in Breakpoints)
        {
            if (line <= pivot) moved.Add(line);
            else if (delta > 0) moved.Add(line + delta);
            else if (line > pivot - delta) moved.Add(line + delta);
            // Otherwise its line was deleted.
        }
        return this with { Breakpoints = moved.ToImmutable().Where(l => l <= after.Lines.Count).ToImmutableSortedSet() };
    }
}

/// <summary>A debug session in progress: the interpreter and what Kiln shows around it.</summary>
internal sealed record DebugSession
{
    /// <summary>The interpreter.</summary>
    public required DebugState State { get; init; }

    /// <summary>Makes the session's temp tables unique.</summary>
    public required string Tag { get; init; }

    /// <summary>Editor lines the debugged text covers.</summary>
    public (int From, int To) Lines { get; init; }

    /// <summary>A transaction was open on the connection before debugging started, so ending leaves it alone.</summary>
    public bool OpenBefore { get; init; }

    /// <summary>The watch values as of the last pause, in the order of <see cref="DebuggerState.Watches"/>.</summary>
    public ImmutableList<WatchValue> WatchValues { get; init; } = [];

    /// <summary>The user asked to stop while a statement ran; the commit or roll back question comes when it has stopped.</summary>
    public bool StopRequested { get; init; }

    /// <summary>The commit or rollback is in flight.</summary>
    public bool Ending { get; init; }

    /// <summary>The end question is waiting for watch values before it opens (the script has finished).</summary>
    public bool EndAfterWatches { get; init; }

    /// <summary>
    /// The frame the editor and Locals show, as an index into the stack, when the user picked one in the Call stack tab;
    /// null for the top frame. Only what is shown: execution stays in the top frame.
    /// </summary>
    public int? ShownFrame { get; init; }

    /// <summary>The module whose text the editor shows (<see cref="DebugModule.Key"/>), or null while it shows the script.</summary>
    public string? ShownModule { get; init; }

    /// <summary>The buffer's own editor, kept here while the editor shows a module, and put back when the script's frame is shown again.</summary>
    public Editor.EditorState? ScriptEditor { get; init; }

    /// <summary>The read-only editors of the modules shown so far, by key, so each keeps its scroll when it is shown again.</summary>
    public ImmutableDictionary<string, Editor.EditorState> ModuleEditors { get; init; } = ImmutableDictionary<string, Editor.EditorState>.Empty;
}
