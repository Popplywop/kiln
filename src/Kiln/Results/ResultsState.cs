using System.Collections.Immutable;
using System.Globalization;

using ConsoleForge.Core;

using Kiln.Data.Execution;
using Kiln.Data.Plans;
using Kiln.Plans;
using Kiln.References;
using Kiln.Stats;

namespace Kiln.Results;

/// <summary>The tabs of the results pane.</summary>
internal enum ResultsTab
{
    /// <summary>Result set grids.</summary>
    Results,

    /// <summary>PRINT output, errors and row counts.</summary>
    Messages,

    /// <summary>The execution plan of the last run, when it collected one.</summary>
    Plan,

    /// <summary>STATISTICS IO and TIME of the last run, when it asked for them.</summary>
    Stats,

    /// <summary>What refers to an object and what it uses, once the buffer has asked.</summary>
    References,

    /// <summary>The debugged script's variables, while debugging.</summary>
    Locals,

    /// <summary>The debugger's watch expressions and their values, while debugging.</summary>
    Watch,

    /// <summary>The debugger's call stack: the script and each procedure or function stepped into, while debugging.</summary>
    CallStack,
}

/// <summary>
/// Everything the results pane shows: the result sets of the last run, the Messages log, and which
/// tab and set are in front. Folding a <see cref="QueryEvent"/> into it is a pure function, so the
/// streaming behaviour is tested without a server.
/// </summary>
internal sealed record ResultsState
{
    /// <summary>Result sets of the last run, in the order the server sent them.</summary>
    public ImmutableList<ResultSetState> Sets { get; init; } = [];

    /// <summary>A debug session fills the pane, so it has the Locals and Watch tabs.</summary>
    public bool Debugging { get; init; }

    /// <summary>Index into <see cref="Sets"/> of the set in view.</summary>
    public int Current { get; init; }

    /// <summary>Tab in front.</summary>
    public ResultsTab Tab { get; init; }

    /// <summary>The Messages tab's lines.</summary>
    public ImmutableList<LogLine> Log { get; init; } = [];

    /// <summary>Scroll of the Messages tab; selected index is the last line while following the tail.</summary>
    public ListState LogScroll { get; init; } = new();

    /// <summary>Rows the grid shows at once, from the table's region; new sets start with it.</summary>
    public int Viewport { get; init; } = DefaultGridRows;

    /// <summary>Width of the grid, for its sideways scrolling.</summary>
    public int ViewportWidth { get; init; } = DefaultGridWidth;

    /// <summary>
    /// What the grid is assumed to be until its first region arrives (one frame after the first set is
    /// drawn). Zero would make PageUp and PageDown do nothing; a typical pane is close enough that the
    /// first frame scrolls sensibly and the real size corrects it at once.
    /// </summary>
    public const int DefaultGridRows = 10, DefaultGridWidth = 80;

    /// <summary>The Plan tab: the execution plans the last run collected.</summary>
    public PlanState Plan { get; init; } = new();

    /// <summary>The Stats tab: what <c>SET STATISTICS IO, TIME</c> reported for the last run.</summary>
    public StatsState Stats { get; init; } = new();

    /// <summary>The References tab. It is not of a run, so running leaves it.</summary>
    public ReferencesState References { get; init; } = new();

    /// <summary>
    /// Result sets of the run that are plans (one column named like SQL Server names it): they feed
    /// <see cref="Plan"/> and never reach <see cref="Sets"/>, so the grid shows data only.
    /// </summary>
    public ImmutableHashSet<int> PlanSets { get; init; } = [];

    /// <summary>
    /// The plan set that just ended is waiting for its "(1 row affected)", which SQL Server sends for it as for any
    /// result set and which has no business in the Messages tab.
    /// </summary>
    public bool PlanRowCountPending { get; init; }

    /// <summary>Errors reported by the last run.</summary>
    public int ErrorCount { get; init; }

    /// <summary>Errors of the last run that name a script line (what <see cref="ErrorTargets"/> would hold), counted as they arrive so a frame need not scan the log.</summary>
    public int JumpableErrors { get; init; }

    /// <summary>
    /// Index in <see cref="Log"/> of the error header last jumped to, for the next and previous error to step on
    /// from, as a quickfix list's current entry; null before any jump in this run.
    /// </summary>
    public int? ErrorCursor { get; init; }

    /// <summary>Indexes in <see cref="Log"/> of the errors that name a script line: the places next and previous error visit.</summary>
    public List<int> ErrorTargets => Log.Select((l, i) => (l, i)).Where(t => t.l is { IsHeader: true, ScriptLine: not null }).Select(t => t.i).ToList();

    /// <summary>The script line of the Messages line the cursor is on, or null when it is not on an error with a line.</summary>
    public int? SelectedErrorLine => Log.Count > 0 && LogScroll.SelectedIndex < Log.Count ? Log[LogScroll.SelectedIndex].ScriptLine : null;

    /// <summary>
    /// The error line at Log index <paramref name="index"/> made the current one, with the Messages cursor on its header.
    /// <paramref name="scriptLine"/> is the script line to go to, or null when that line is no error.
    /// </summary>
    public ResultsState WithErrorAt(int index, out int? scriptLine)
    {
        scriptLine = index >= 0 && index < Log.Count ? Log[index].ScriptLine : null;
        if (scriptLine is null) return this;
        // The header, not the line under the cursor: that is the entry next/previous continue from.
        var header = index;
        while (header > 0 && !Log[header].IsHeader) header--;
        return this with { ErrorCursor = header, LogScroll = LogScroll.MoveTo(header) };
    }

    /// <summary>
    /// The error <paramref name="delta"/> entries on from the current one (wrapping; from none, the first or the last),
    /// made current; <paramref name="scriptLine"/> is where it points. Unchanged with a null line when the run had no
    /// error that names a line.
    /// </summary>
    public ResultsState StepError(int delta, out int? scriptLine)
    {
        var targets = ErrorTargets;
        scriptLine = null;
        if (targets.Count == 0) return this;
        int at;
        if (ErrorCursor is { } current)
        {
            var i = targets.IndexOf(current);
            at = i < 0 ? 0 : ((i + delta) % targets.Count + targets.Count) % targets.Count;
        }
        else
        {
            at = delta >= 0 ? 0 : targets.Count - 1;
        }
        return WithErrorAt(targets[at], out scriptLine);
    }

    /// <summary>The <paramref name="number"/>th error (1-based) made current, as <c>:cc N</c> says; null line when there is no such error.</summary>
    public ResultsState NthError(int number, out int? scriptLine)
    {
        var targets = ErrorTargets;
        scriptLine = null;
        return number >= 1 && number <= targets.Count ? WithErrorAt(targets[number - 1], out scriptLine) : this;
    }

    /// <summary>The set in view, or null.</summary>
    public ResultSetState? CurrentSet => Current >= 0 && Current < Sets.Count ? Sets[Current] : null;

    /// <summary>Rows across all sets of the run.</summary>
    public long TotalRows => Sets.Sum(s => (long)s.Rows.Count);

    /// <summary>A fresh pane for a new run. The tab stays where the user left it until the run decides.</summary>
    public ResultsState ForNewRun() => new()
    {
        // The plan goes with the run it came from; the tab it was on has nothing to show until the next one.
        Tab = Tab is ResultsTab.Plan or ResultsTab.Stats or ResultsTab.Locals or ResultsTab.Watch or ResultsTab.CallStack ? ResultsTab.Results : Tab,
        Plan = new PlanState { Viewport = Plan.Viewport },
        Stats = new StatsState { Viewport = Stats.Viewport },
        References = References,
        Viewport = Viewport,
        ViewportWidth = ViewportWidth,
        LogScroll = new ListState(0, viewportHeight: LogScroll.ViewportHeight),
    };

    /// <summary>
    /// The grid's room, from the table's region. Every set takes it, not just the one in view: they
    /// share one table, so switching sets must not bring back a size from an earlier layout.
    /// </summary>
    public ResultsState WithGridViewport(int rows, int width)
    {
        rows = Math.Max(0, rows);
        width = Math.Max(0, width);
        if (rows == Viewport && width == ViewportWidth) return this;
        return this with
        {
            Viewport = rows,
            ViewportWidth = width,
            Sets = [.. Sets.Select(s => s.WithViewport(rows, width))],
        };
    }

    /// <summary>The Messages log resized to show <paramref name="rows"/> lines.</summary>
    public ResultsState WithLogRows(int rows) => this with { LogScroll = LogScroll.WithViewport(Math.Max(0, rows)), Stats = Stats.WithViewport(rows) };

    /// <summary>Show another tab.</summary>
    public ResultsState WithTab(ResultsTab tab) => this with { Tab = tab };

    /// <summary>Move to another set, clamped.</summary>
    public ResultsState MoveSet(int delta) =>
        Sets.Count == 0 ? this : this with { Current = Math.Clamp(Current + delta, 0, Sets.Count - 1) };

    /// <summary>Replace the set in view.</summary>
    public ResultsState WithCurrent(ResultSetState set) =>
        CurrentSet is null ? this : this with { Sets = Sets.SetItem(Current, set) };

    /// <summary>
    /// Fold one event of the run into the pane.
    /// </summary>
    /// <param name="e">The event.</param>
    /// <param name="started">When the run started, for the completion time line.</param>
    public ResultsState Apply(QueryEvent e, DateTimeOffset? started = null)
    {
        // With NOCOUNT on there is no count to swallow, so the wait ends at the first event that is not one.
        if (!PlanRowCountPending) return Fold(e, started);
        var waiting = this with { PlanRowCountPending = false };
        return e is RecordsAffected ? waiting : waiting.Fold(e, started);
    }

    private ResultsState Fold(QueryEvent e, DateTimeOffset? started) => e switch
    {
        ResultSetStarted s when IsPlan(s) => this with { PlanSets = PlanSets.Add(s.ResultSetIndex) },
        RowsReceived r when PlanSets.Contains(r.ResultSetIndex) => AddPlans(r.Rows),
        ResultSetCompleted c when PlanSets.Contains(c.ResultSetIndex) => this with { PlanRowCountPending = true },
        ResultSetStarted s => this with
        {
            Sets = Sets.Add(ResultSetState.From(s, Viewport, ViewportWidth)),
            // The first grid to appear takes the pane; a later one does not steal it back from Messages.
            Tab = Sets.Count == 0 ? ResultsTab.Results : Tab,
        },
        RowsReceived r => UpdateSet(r.ResultSetIndex, set => set.AddRows(r.Rows)),
        ResultSetTruncated t => Append(new LogLine(LogKind.Meta,
            $"Showing first {t.Limit.ToString("N0", CultureInfo.InvariantCulture)} rows of result set {t.ResultSetIndex + 1} (maxRows); the rest were not loaded.")),
        ResultSetCompleted c => UpdateSet(c.ResultSetIndex, set => set.Complete()),
        RecordsAffected a => Append(new LogLine(LogKind.Rows,
            a.Count == 1 ? "(1 row affected)" : $"({a.Count.ToString("N0", CultureInfo.InvariantCulture)} rows affected)")),
        QueryError q => (this with { ErrorCount = ErrorCount + 1, JumpableErrors = JumpableErrors + (q.ScriptLine is null ? 0 : 1) }).Append(ErrorLines(q)),
        // The numbers go to the Stats tab; the server's own lines stay in Messages, muted. The ones the runner's SET made
        // itself (outside any batch of the script) are nobody's statement and would only be noise.
        InfoMessage m when StatisticsMessages.TryParse(m.Message, out var line) =>
            m.BatchIndex < 0 ? this : (this with { Stats = Stats.Add(m.BatchIndex, line) }).Append([.. SplitLines(m.Message).Where(l => l.Trim().Length > 0).Select(l => new LogLine(LogKind.Stats, l))]),
        ServerMessage m => Append([.. SplitLines(m.Message).Select(l => new LogLine(LogKind.Info, l))]),
        QueryCompleted done => Finish(done.Elapsed, done.ErrorCount > 0 ? "Query completed with errors." : null, started),
        QueryCancelled cancelled => Finish(cancelled.Elapsed, "Query cancelled.", started),
        _ => this,
    };

    private ResultsState Finish(TimeSpan elapsed, string? note, DateTimeOffset? started)
    {
        var lines = new List<LogLine>();
        if (note is not null) lines.Add(new LogLine(note.StartsWith("Query cancelled", StringComparison.Ordinal) ? LogKind.Error : LogKind.Meta, note));
        if (started is { } at)
            lines.Add(new LogLine(LogKind.Meta, "Completion time: " + at.Add(elapsed).ToLocalTime().ToString("yyyy-MM-ddTHH:mm:ss.fffzzz", CultureInfo.InvariantCulture)));
        var next = Append(lines);
        // An estimated plan has no grid, and the plan is what was asked for; an actual one comes with its
        // data, which stays in front. Only messages and errors (no grid, no plan): show them rather than an empty Results tab.
        if (next.Sets.Count == 0) return next with { Tab = next.Plan.HasPlan ? ResultsTab.Plan : ResultsTab.Messages };
        return next with { Tab = ResultsTab.Results };
    }

    private static bool IsPlan(ResultSetStarted s) => s.Columns is [{ Name: ShowPlanParser.ResultColumn }];

    private ResultsState AddPlans(IReadOnlyList<object?[]> rows)
    {
        var state = this;
        foreach (var row in rows)
        {
            if (row.Length > 0 && row[0] is string xml && ShowPlanParser.TryParse(xml, out var document))
                state = state with { Plan = state.Plan.Added(document) };
            else
                state = state.Append(new LogLine(LogKind.Error, "The execution plan could not be read."));
        }
        return state;
    }

    private ResultsState UpdateSet(int resultSetIndex, Func<ResultSetState, ResultSetState> change)
    {
        // Runner indexes count from the start of the run, which is also this list's order.
        var at = resultSetIndex >= 0 && resultSetIndex < Sets.Count && Sets[resultSetIndex].Index == resultSetIndex
            ? resultSetIndex
            : Sets.FindIndex(s => s.Index == resultSetIndex);
        return at < 0 ? this : this with { Sets = Sets.SetItem(at, change(Sets[at])) };
    }

    private ResultsState Append(params IReadOnlyList<LogLine> lines)
    {
        if (lines.Count == 0) return this;
        var following = LogScroll.SelectedIndex >= Log.Count - 1;
        var log = Log.AddRange(lines);
        var scroll = LogScroll.WithCount(log.Count);
        return this with { Log = log, LogScroll = following ? scroll.MoveTo(log.Count - 1) : scroll };
    }

    private static List<LogLine> ErrorLines(QueryError q)
    {
        var header = $"Msg {q.Number}, Level {q.Severity}, State {q.State}";
        if (!string.IsNullOrEmpty(q.Procedure)) header += $", Procedure {q.Procedure}";
        // The line in the editor, not in the batch, so it can be found without counting.
        var shown = q.ScriptLine ?? (q.LineNumber > 0 ? q.LineNumber : null);
        if (shown is { } line) header += $", Line {line}";
        var lines = new List<LogLine> { new(LogKind.Error, header) { ScriptLine = q.ScriptLine, IsHeader = true } };
        lines.AddRange(SplitLines(q.Message).Select(l => new LogLine(LogKind.Error, l) { ScriptLine = q.ScriptLine }));
        return lines;
    }

    private static string[] SplitLines(string text) => text.ReplaceLineEndings("\n").TrimEnd('\n').Split('\n');
}
