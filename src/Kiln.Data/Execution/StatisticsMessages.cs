using System.Globalization;
using System.Text.RegularExpressions;

namespace Kiln.Data.Execution;

/// <summary>
/// The I/O counters of one table in one statement, from a <c>Table 'X'. Scan count n, logical reads n, …</c>
/// line of <c>SET STATISTICS IO ON</c>. Counters a server version does not report (page server reads before
/// 2019, say) stay 0.
/// </summary>
/// <param name="Name">The table as the server names it, with the padding of a temp table's name taken off.</param>
public sealed record TableIo(string Name)
{
    /// <summary>Scan count.</summary>
    public long Scans { get; init; }

    /// <summary>Logical reads.</summary>
    public long Logical { get; init; }

    /// <summary>Physical reads.</summary>
    public long Physical { get; init; }

    /// <summary>Page server reads (Hyperscale).</summary>
    public long PageServer { get; init; }

    /// <summary>Read-ahead reads.</summary>
    public long ReadAhead { get; init; }

    /// <summary>Page server read-ahead reads (Hyperscale).</summary>
    public long PageServerReadAhead { get; init; }

    /// <summary>LOB logical reads.</summary>
    public long LobLogical { get; init; }

    /// <summary>LOB physical reads.</summary>
    public long LobPhysical { get; init; }

    /// <summary>LOB page server reads (Hyperscale).</summary>
    public long LobPageServer { get; init; }

    /// <summary>LOB read-ahead reads.</summary>
    public long LobReadAhead { get; init; }

    /// <summary>LOB page server read-ahead reads (Hyperscale).</summary>
    public long LobPageServerReadAhead { get; init; }

    /// <summary>Columnstore segments read.</summary>
    public long SegmentReads { get; init; }

    /// <summary>Columnstore segments skipped.</summary>
    public long SegmentSkipped { get; init; }

    /// <summary>Whether any hyperscale counter is set, so a view can leave their columns out otherwise.</summary>
    public bool HasPageServer => PageServer + PageServerReadAhead + LobPageServer + LobPageServerReadAhead > 0;

    /// <summary>Whether any columnstore counter is set.</summary>
    public bool HasSegments => SegmentReads + SegmentSkipped > 0;

    /// <summary>This table's counters added to <paramref name="other"/>'s, under this table's name (a total row, or a segment line joining its table's).</summary>
    public TableIo Plus(TableIo other) => this with
    {
        Scans = Scans + other.Scans,
        Logical = Logical + other.Logical,
        Physical = Physical + other.Physical,
        PageServer = PageServer + other.PageServer,
        ReadAhead = ReadAhead + other.ReadAhead,
        PageServerReadAhead = PageServerReadAhead + other.PageServerReadAhead,
        LobLogical = LobLogical + other.LobLogical,
        LobPhysical = LobPhysical + other.LobPhysical,
        LobPageServer = LobPageServer + other.LobPageServer,
        LobReadAhead = LobReadAhead + other.LobReadAhead,
        LobPageServerReadAhead = LobPageServerReadAhead + other.LobPageServerReadAhead,
        SegmentReads = SegmentReads + other.SegmentReads,
        SegmentSkipped = SegmentSkipped + other.SegmentSkipped,
    };
}

/// <summary>CPU and elapsed time of a <c>SET STATISTICS TIME ON</c> line, in milliseconds.</summary>
/// <param name="CpuMs">CPU time.</param>
/// <param name="ElapsedMs">Elapsed time.</param>
public sealed record StatisticsTime(long CpuMs, long ElapsedMs)
{
    /// <summary>Both times added.</summary>
    public StatisticsTime Plus(StatisticsTime? other) => other is null ? this : new(CpuMs + other.CpuMs, ElapsedMs + other.ElapsedMs);
}

/// <summary>One recognised line of <c>STATISTICS IO</c> or <c>STATISTICS TIME</c> output.</summary>
public abstract record StatisticsLine;

/// <summary>A table's I/O line.</summary>
/// <param name="Io">What it says.</param>
public sealed record TableIoLine(TableIo Io) : StatisticsLine;

/// <summary>A <c>SQL Server parse and compile time</c> line.</summary>
/// <param name="Time">What it says.</param>
public sealed record CompileTimeLine(StatisticsTime Time) : StatisticsLine;

/// <summary>A <c>SQL Server Execution Times</c> line: the statement is done.</summary>
/// <param name="Time">What it says.</param>
public sealed record ExecutionTimeLine(StatisticsTime Time) : StatisticsLine;

/// <summary>
/// Reads the info messages <c>SET STATISTICS IO, TIME ON</c> makes SQL Server send. English only: the
/// server writes them in its own language, and a message in another one is simply not recognised (it stays in
/// the Messages tab, where it was anyway).
/// </summary>
public static partial class StatisticsMessages
{
    // The table is whatever sits between the first quote and the quote before ". Scan count" (or "Segment reads"), as
    // a table's name may itself hold quotes and dots.
    [GeneratedRegex(@"^\s*Table '(?<name>.*?)'\. (?<rest>(?:Scan count|Segment reads) .*?)\.?\s*$", RegexOptions.Singleline | RegexOptions.CultureInvariant)]
    private static partial Regex TableLine();

    [GeneratedRegex(@"^\s*SQL Server (?<kind>parse and compile time|Execution Times):\s*CPU time = (?<cpu>\d+) ms,\s*elapsed time = (?<elapsed>\d+) ms\.?\s*$", RegexOptions.Singleline | RegexOptions.CultureInvariant)]
    private static partial Regex TimeLine();

    // A temp table is named with its own name padded by underscores to 116 characters and a 12 digit hex id.
    [GeneratedRegex(@"^(?<name>#[^_]*?)_{3,}[0-9A-Fa-f]{12}$", RegexOptions.CultureInvariant)]
    private static partial Regex PaddedTempName();

    /// <summary>Whether <paramref name="message"/> is a statistics line, and what it says.</summary>
    public static bool TryParse(string message, out StatisticsLine line)
    {
        line = null!;
        if (message.Length < 20) return false;
        if (TimeLine().Match(message) is { Success: true } time)
        {
            var t = new StatisticsTime(ToLong(time.Groups["cpu"].Value), ToLong(time.Groups["elapsed"].Value));
            line = time.Groups["kind"].Value.StartsWith("parse", StringComparison.Ordinal) ? new CompileTimeLine(t) : new ExecutionTimeLine(t);
            return true;
        }
        if (TableLine().Match(message) is { Success: true } table)
        {
            line = new TableIoLine(ReadCounters(CleanName(table.Groups["name"].Value), table.Groups["rest"].Value));
            return true;
        }
        return false;
    }

    /// <summary>Whether <paramref name="message"/> is one of the statistics lines.</summary>
    public static bool IsStatistics(string message) => TryParse(message, out _);

    private static string CleanName(string name) =>
        PaddedTempName().Match(name) is { Success: true } m ? m.Groups["name"].Value : name;

    // "Scan count 13, logical reads 83, physical reads 0, …": a label then a number, comma separated. A label this
    // version of Kiln does not know is skipped, so a counter a later server adds cannot break the line.
    private static TableIo ReadCounters(string name, string rest)
    {
        var io = new TableIo(name);
        foreach (var part in rest.Split(','))
        {
            var text = part.Trim().TrimEnd('.');
            var space = text.LastIndexOf(' ');
            if (space < 0 || !long.TryParse(text[(space + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out var n)) continue;
            io = text[..space] switch
            {
                "Scan count" => io with { Scans = n },
                "logical reads" => io with { Logical = n },
                "physical reads" => io with { Physical = n },
                "page server reads" => io with { PageServer = n },
                "read-ahead reads" => io with { ReadAhead = n },
                "page server read-ahead reads" => io with { PageServerReadAhead = n },
                "lob logical reads" => io with { LobLogical = n },
                "lob physical reads" => io with { LobPhysical = n },
                "lob page server reads" => io with { LobPageServer = n },
                "lob read-ahead reads" => io with { LobReadAhead = n },
                "lob page server read-ahead reads" => io with { LobPageServerReadAhead = n },
                "Segment reads" => io with { SegmentReads = n },
                "segment skipped" => io with { SegmentSkipped = n },
                _ => io,
            };
        }
        return io;
    }

    private static long ToLong(string digits) => long.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : 0;
}
