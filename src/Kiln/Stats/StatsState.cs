using System.Collections.Immutable;
using System.Globalization;
using System.Text;

using ConsoleForge.Core;

using Kiln.Data.Execution;

namespace Kiln.Stats;

/// <summary>What a statement reported through <c>SET STATISTICS IO, TIME</c>.</summary>
/// <param name="Number">1-based position among everything the server reported on in the run (statements that report nothing count too, so it is the statement's place in the script when nothing branches).</param>
/// <param name="BatchIndex">The script's batch it ran in (0-based).</param>
internal sealed record StatementStats(int Number, int BatchIndex)
{
    /// <summary>Parse and compile time; the server reports it once per batch, with the batch's first statement.</summary>
    public StatisticsTime? Compile { get; init; }

    /// <summary>Execution time; its arrival is what ends a statement.</summary>
    public StatisticsTime? Execution { get; init; }

    /// <summary>The tables it read, in the order the server listed them.</summary>
    public ImmutableList<TableIo> Tables { get; init; } = [];

    /// <summary>
    /// Whether there is anything to show. A <c>DECLARE</c> or <c>SET</c> reports an execution time of 0 ms and no
    /// table; listing every one would bury the statements that read something.
    /// </summary>
    public bool HasContent => Tables.Count > 0 || Execution is { CpuMs: > 0 } or { ElapsedMs: > 0 } || Compile is { CpuMs: > 0 } or { ElapsedMs: > 0 };

    /// <summary>All the tables' counters added up, under the name <c>Total</c>.</summary>
    public TableIo Total => Tables.Aggregate(new TableIo("Total"), (sum, t) => sum.Plus(t));

    /// <summary>The table's counters added to those of the same name already listed (a segment line follows its table's line), or a new row.</summary>
    internal StatementStats WithTable(TableIo io)
    {
        // A table scanned twice in a statement (a self join) gets two lines of the same name from the server: only a
        // line that has no scan count of its own, the columnstore segment line, joins the row before it.
        var isSegmentLine = io is { Scans: 0, Logical: 0, Physical: 0 } && io.HasSegments;
        var at = isSegmentLine ? Tables.FindLastIndex(t => t.Name == io.Name && !t.HasSegments) : -1;
        return at >= 0 ? this with { Tables = Tables.SetItem(at, Tables[at].Plus(io)) } : this with { Tables = Tables.Add(io) };
    }
}

/// <summary>One line of the Stats tab, with what decides its style.</summary>
internal enum StatsLineKind
{
    /// <summary>A statement's title and its times.</summary>
    Heading,

    /// <summary>The column titles.</summary>
    ColumnHeader,

    /// <summary>A table.</summary>
    Row,

    /// <summary>The totals row.</summary>
    Total,

    /// <summary>Nothing.</summary>
    Blank,
}

/// <summary>A line of the Stats tab as plain text.</summary>
/// <param name="Text">The text, untruncated.</param>
/// <param name="Kind">How it is drawn.</param>
internal sealed record StatsLine(string Text, StatsLineKind Kind);

/// <summary>
/// The Stats tab of one buffer: what <c>SET STATISTICS IO, TIME</c> reported for the last run, folded in message by
/// message as the run's events arrive and cleared by the next run. Messages are tied to statements by order: a
/// statement's lines run from its parse-and-compile line (when it has one) or its first table line to its
/// <c>Execution Times</c> line.
/// </summary>
internal sealed record StatsState
{
    /// <summary>Longest a table name is shown before it is cut.</summary>
    public const int NameWidth = 40;

    /// <summary>Statements whose last line has arrived.</summary>
    public ImmutableList<StatementStats> Closed { get; init; } = [];

    /// <summary>The statement still being reported on, if any.</summary>
    public StatementStats? Open { get; init; }

    /// <summary>Statements numbered so far.</summary>
    public int Counted { get; init; }

    /// <summary>First line of <see cref="Lines"/> in view.</summary>
    public int Top { get; init; }

    /// <summary>Rows the tab shows at once.</summary>
    public int Viewport { get; init; }

    /// <summary>The statements worth showing, in order (the open one included).</summary>
    public IEnumerable<StatementStats> Statements => (Open is { } open ? Closed.Add(open) : Closed).Where(s => s.HasContent);

    /// <summary>Whether the run reported anything to show; the tab exists only then.</summary>
    public bool HasData => Closed.Any(s => s.HasContent) || Open is { HasContent: true };

    /// <summary>Folds one statistics line of batch <paramref name="batchIndex"/> in.</summary>
    public StatsState Add(int batchIndex, StatisticsLine line)
    {
        // A statement that never reported its time (the batch broke off) must not swallow the next batch's lines.
        var state = Open is { } open && open.BatchIndex != batchIndex ? Closing() : this;
        switch (line)
        {
            // Only the first statement of a batch has one, and it comes first. One that finds a statement already open is a
            // recompile in its middle, which adds to the statement's compile time.
            case CompileTimeLine compile:
                return state.Editing(batchIndex, s => s with { Compile = s.Compile?.Plus(compile.Time) ?? compile.Time });
            case TableIoLine table:
                return state.Editing(batchIndex, s => s.WithTable(table.Io));
            case ExecutionTimeLine execution:
                return state.Editing(batchIndex, s => s with { Execution = execution.Time }).Closing();
        }
        return state;
    }

    // The open statement changed by `edit`, opened first when there is none.
    private StatsState Editing(int batchIndex, Func<StatementStats, StatementStats> edit) =>
        Open is { } open
            ? this with { Open = edit(open) }
            : this with { Open = edit(new StatementStats(Counted + 1, batchIndex)), Counted = Counted + 1 };

    // The open statement, if any, moved to the closed ones.
    private StatsState Closing() => Open is { } open ? this with { Closed = Closed.Add(open), Open = null } : this;

    /// <summary>Scrolls by <paramref name="delta"/> lines, kept within the text.</summary>
    public StatsState Scrolled(int delta) =>
        this with { Top = Math.Clamp(Top + delta, 0, Math.Max(0, Lines.Count - Math.Max(1, Viewport))) };

    /// <summary>The tab's room, in rows.</summary>
    public StatsState WithViewport(int rows)
    {
        rows = Math.Max(0, rows);
        return rows == Viewport ? this : (this with { Viewport = rows }).Scrolled(0);
    }

    /// <summary>A scrolling key; the same state when it moves nothing.</summary>
    public StatsState HandleKey(KeyMsg key)
    {
        var page = Math.Max(1, Viewport - 1);
        var next = key.Key switch
        {
            ConsoleKey.UpArrow => Scrolled(-1),
            ConsoleKey.DownArrow => Scrolled(1),
            ConsoleKey.PageUp => Scrolled(-page),
            ConsoleKey.PageDown => Scrolled(page),
            ConsoleKey.Home => Scrolled(-Top),
            ConsoleKey.End => Scrolled(int.MaxValue / 2),
            _ => this,
        };
        return next.Top == Top ? this : next;
    }

    /// <summary>The tab's text: per statement a heading with its times and a table of what it read, then the totals of the whole run when there was more than one.</summary>
    public IReadOnlyList<StatsLine> Lines => BuildLines(Statements.ToList());

    private static List<StatsLine> BuildLines(IReadOnlyList<StatementStats> statements)
    {
        var lines = new List<StatsLine>();
        if (statements.Count == 0) return lines;

        var all = statements.SelectMany(s => s.Tables).ToList();
        var columns = Columns(all);
        var nameWidth = Math.Clamp(Math.Max("Table".Length, Math.Max("Total".Length, all.Count == 0 ? 0 : all.Max(t => t.Name.Length))), 5, NameWidth);
        var widths = columns.Select(c => Math.Max(c.Title.Length, Math.Max(
            c.Value(statements.SelectMany(s => s.Tables).Aggregate(new TableIo("Total"), (a, b) => a.Plus(b))).ToString("N0", CultureInfo.InvariantCulture).Length,
            all.Count == 0 ? 0 : all.Max(t => c.Value(t).ToString("N0", CultureInfo.InvariantCulture).Length)))).ToList();

        void Table(IEnumerable<(TableIo Io, StatsLineKind Kind)> rows)
        {
            var header = new StringBuilder("Table".PadRight(nameWidth));
            for (var i = 0; i < columns.Count; i++) header.Append("  ").Append(columns[i].Title.PadLeft(widths[i]));
            lines.Add(new StatsLine(header.ToString(), StatsLineKind.ColumnHeader));
            foreach (var (io, kind) in rows)
            {
                var row = new StringBuilder(Cut(io.Name, nameWidth).PadRight(nameWidth));
                for (var i = 0; i < columns.Count; i++) row.Append("  ").Append(columns[i].Value(io).ToString("N0", CultureInfo.InvariantCulture).PadLeft(widths[i]));
                lines.Add(new StatsLine(row.ToString(), kind));
            }
        }

        foreach (var s in statements)
        {
            lines.Add(new StatsLine($"Statement {s.Number} · batch {s.BatchIndex + 1}{Times(s.Compile, s.Execution)}", StatsLineKind.Heading));
            if (s.Tables.Count > 0)
            {
                var rows = s.Tables.Select(t => (t, StatsLineKind.Row)).ToList();
                if (s.Tables.Count > 1) rows.Add((s.Total, StatsLineKind.Total));
                Table(rows);
            }
            lines.Add(new StatsLine("", StatsLineKind.Blank));
        }

        if (statements.Count > 1)
        {
            var total = statements.SelectMany(s => s.Tables).Aggregate(new TableIo("Total"), (a, b) => a.Plus(b));
            var compile = statements.Aggregate((StatisticsTime?)null, (a, s) => s.Compile is null ? a : (a ?? new StatisticsTime(0, 0)).Plus(s.Compile));
            var execution = statements.Aggregate((StatisticsTime?)null, (a, s) => s.Execution is null ? a : (a ?? new StatisticsTime(0, 0)).Plus(s.Execution));
            lines.Add(new StatsLine($"All {statements.Count} statements{Times(compile, execution)}", StatsLineKind.Heading));
            if (all.Count > 0) Table([(total, StatsLineKind.Total)]);
            lines.Add(new StatsLine("", StatsLineKind.Blank));
        }
        return lines;
    }

    private static string Times(StatisticsTime? compile, StatisticsTime? execution)
    {
        var parts = new List<string>();
        if (compile is not null) parts.Add($"compile: cpu {compile.CpuMs:N0} ms, elapsed {compile.ElapsedMs:N0} ms");
        if (execution is not null) parts.Add($"execution: cpu {execution.CpuMs:N0} ms, elapsed {execution.ElapsedMs:N0} ms");
        return parts.Count == 0 ? "" : " · " + string.Join(" · ", parts);
    }

    private static string Cut(string text, int width) => text.Length <= width ? text : text[..(width - 1)] + "…";

    private readonly record struct Column(string Title, Func<TableIo, long> Value);

    // The columns every run has, and the ones only a run that used them gets: LOB physical and read-ahead reads, hyperscale's page
    // server counters and a columnstore's segments are 0 almost everywhere and would only push the rest out of a narrow pane.
    private static List<Column> Columns(IReadOnlyList<TableIo> tables)
    {
        var columns = new List<Column>
        {
            new("Scans", t => t.Scans),
            new("Logical", t => t.Logical),
            new("Physical", t => t.Physical),
            new("Read-ahead", t => t.ReadAhead),
            new("LOB logical", t => t.LobLogical),
        };
        if (tables.Any(t => t.LobPhysical + t.LobReadAhead > 0))
        {
            columns.Add(new("LOB physical", t => t.LobPhysical));
            columns.Add(new("LOB read-ahead", t => t.LobReadAhead));
        }
        if (tables.Any(t => t.HasPageServer))
        {
            columns.Add(new("Page server", t => t.PageServer));
            columns.Add(new("PS read-ahead", t => t.PageServerReadAhead));
            columns.Add(new("LOB PS", t => t.LobPageServer));
            columns.Add(new("LOB PS read-ahead", t => t.LobPageServerReadAhead));
        }
        if (tables.Any(t => t.HasSegments))
        {
            columns.Add(new("Segments read", t => t.SegmentReads));
            columns.Add(new("Segments skipped", t => t.SegmentSkipped));
        }
        return columns;
    }
}
