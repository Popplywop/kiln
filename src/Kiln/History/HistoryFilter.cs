namespace Kiln.History;

/// <summary>What the history picker's filter line does with the entries: pure, so it is cheap to test.</summary>
internal static class HistoryFilter
{
    /// <summary>
    /// The entries containing every word of <paramref name="query"/> (any case) in their script, database or
    /// server, in the order given. An empty query keeps everything.
    /// </summary>
    public static IReadOnlyList<HistoryEntry> Apply(IReadOnlyList<HistoryEntry> entries, string query)
    {
        var words = query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0) return entries;
        return [.. entries.Where(e => words.All(w =>
            e.Text.Contains(w, StringComparison.OrdinalIgnoreCase)
            || e.Database.Contains(w, StringComparison.OrdinalIgnoreCase)
            || e.Server.Contains(w, StringComparison.OrdinalIgnoreCase)))];
    }

    /// <summary><c>850ms</c>, <c>1.2s</c>, <c>2m05s</c>, <c>1h02m</c>.</summary>
    public static string Duration(long ms) => ms switch
    {
        < 1000 => $"{Math.Max(0, ms)}ms",
        < 60_000 => (ms / 1000.0).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + "s",
        < 3_600_000 => $"{ms / 60_000}m{ms % 60_000 / 1000:00}s",
        _ => $"{ms / 3_600_000}h{ms % 3_600_000 / 60_000:00}m",
    };

    /// <summary>The marker the list shows for how a run ended.</summary>
    public static string Marker(HistoryStatus status) => status switch
    {
        HistoryStatus.Error => "✗",
        HistoryStatus.Cancelled => "⊘",
        _ => "✓",
    };

    /// <summary>One row of the list: when, how it went, where, how long, and the script's first line.</summary>
    public static string Row(HistoryEntry e) =>
        $"{Stamp(e)} {Marker(e.Status)} {Shorten(e.Database, 18),-18} {Duration(e.DurationMs),7}  {e.FirstLine}";

    /// <summary>When it started, in this machine's local time (entries are written in UTC).</summary>
    public static string Stamp(HistoryEntry e) => TimeZoneInfo.ConvertTime(e.Time, TimeZoneInfo.Local).ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture);

    private static string Shorten(string s, int max) => s.Length <= max ? s : s[..(max - 1)] + "…";
}
