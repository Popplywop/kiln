using System.Globalization;
using System.Text;

using ConsoleForge.Core;
using ConsoleForge.Layout;
using ConsoleForge.Styling;
using ConsoleForge.Widgets;

using Kiln.Activity;
using Kiln.Data.Activity;
using Kiln.Keys;

namespace Kiln.Views;

/// <summary>How the monitor's dialog divides the window.</summary>
/// <param name="Width">Columns of the dialog, border included.</param>
/// <param name="Height">Rows of the dialog, border included.</param>
/// <param name="InnerWidth">Columns of text inside the border.</param>
/// <param name="ListRows">Rows of the session list.</param>
/// <param name="DetailRows">Rows of the details of one session.</param>
internal readonly record struct ActivityGeometry(int Width, int Height, int InnerWidth, int ListRows, int DetailRows);

/// <summary>
/// The activity monitor: a summary, the sessions as a list in blocking-tree order (head blockers marked, those they
/// block indented beneath), the statement of the one under the cursor, and the keys. Enter swaps the list for that
/// session's details.
/// </summary>
internal static class ActivityView
{
    /// <summary>Widest the dialog gets; past this a wider window only adds blank.</summary>
    public const int MaxWidth = 220;

    // Rows around the list: the summary, the column titles, the statement preview (a title and three lines), the message, the keys.
    private const int ListChrome = 1 + 1 + 4 + 1 + 1;

    // Rows around the details: the summary, the message, the keys.
    private const int DetailChrome = 3;

    /// <summary>The dialog's size for <paramref name="m"/>'s window.</summary>
    public static ActivityGeometry Geometry(KilnModel m)
    {
        var width = Math.Min(MaxWidth, Math.Max(20, m.Width - 2));
        var height = Math.Min(60, Math.Max(3, m.Height - 2));
        var inner = Math.Max(1, width - 2);
        return new ActivityGeometry(width, height, inner, Math.Max(1, height - 2 - ListChrome), Math.Max(1, height - 2 - DetailChrome));
    }

    /// <summary>The dialog (and the kill question over it, while one is up).</summary>
    public static IWidget Render(KilnModel m, ActivityOverlay a)
    {
        var g = Geometry(m);
        var rows = a.Rows;
        var children = new List<IWidget> { new TextBlock(Summary(a, rows), Style.Default) { Wrap = false } };

        if (a.Detail is not null && a.Selected is { } selected)
            children.Add(Details(a, selected, g));
        else if (a.Snapshot is { Permitted: false })
            children.Add(new TextBlock(NoPermission, Theming.Warning) { Height = SizeConstraint.Flex(1) });
        else
            children.AddRange(List(m, a, rows, g));

        children.Add(MessageLine(a));
        children.Add(new TextBlock(" " + Keys(m, a), Theming.Muted) { Wrap = false });

        IWidget dialog = OverlayView.Dialog(m, $"Activity · {a.Server}", new Container(Axis.Vertical, [.. children]), g.Width, g.Height);
        if (a.Confirm is not { } confirm) return dialog;
        return new ZStack([dialog, OverlayView.Dialog(m, "Kill session", new Container(Axis.Vertical, [.. ConfirmBody(confirm.Session)]), 72, 8, dim: true)]);
    }

    // ── The list ─────────────────────────────────────────────────────────────

    private static IEnumerable<IWidget> List(KilnModel m, ActivityOverlay a, IReadOnlyList<ActivityRow> rows, ActivityGeometry g)
    {
        var columns = Columns(rows, g.InnerWidth - 1);
        yield return new TextBlock(Line(columns, null), Theming.Muted) { Wrap = false };
        if (rows.Count == 0)
        {
            yield return new TextBlock(a.Snapshot is null ? " reading…" : NoSessions(m), Theming.Muted) { Height = SizeConstraint.Fixed(g.ListRows) };
        }
        else
        {
            var items = rows.Select(r => new StyledText([new StyledSpan(Line(columns, r), RowStyle(r, a))])).ToList();
            var list = a.List(rows);
            yield return new List
            {
                StyledItems = items, SelectedIndex = list.SelectedIndex, ScrollOffset = list.ScrollOffset,
                Height = SizeConstraint.Fixed(g.ListRows), PaddingLeft = 0,
            };
        }
        yield return Preview(a.Selected);
    }

    private static string NoSessions(KilnModel m) =>
        m.KeyLine(KeySurface.Activity, (KeyCommands.ActivitySleeping, "lists sleeping ones"), (KeyCommands.ActivitySystem, "the server's own")) is { Length: > 0 } keys
            ? $" no sessions to show ({keys.Replace(" · ", ", ", StringComparison.Ordinal)})" : " no sessions to show";

    private static Style RowStyle(ActivityRow r, ActivityOverlay a) =>
        r.IsHeadBlocker || r.InCycle ? Theming.Error.Bold()
        : r.IsBlocked ? Theming.Warning
        : a.OwnSpids.Contains(r.Spid) ? Theming.Accent
        : r.Session.IsSleeping || !r.Session.IsUserProcess ? Theming.Muted
        : Style.Default;

    private static IWidget Preview(ActivityRow? row)
    {
        if (row is null) return new TextBlock("", Theming.Muted) { Height = SizeConstraint.Fixed(4) };
        var s = row.Session;
        var who = $" session {s.Spid} · {s.Login ?? "?"}{(s.Host is { Length: > 0 } ? " on " + s.Host : "")}{(s.Program is { Length: > 0 } ? " · " + s.Program : "")}\n";
        var text = s.Statement is { Length: > 0 } t ? " " + Collapse(t) : " (no statement)";
        return new TextBlock(new StyledText([new StyledSpan(who, Theming.Muted), new StyledSpan(text, Style.Default)])) { Wrap = true, Height = SizeConstraint.Fixed(4) };
    }

    private sealed record Column(string Title, int Width, bool Right, Func<ActivityRow, string> Cell, int Keep);

    // The columns that fit `width`, in their fixed order. Each has a rank for how soon it is the one to go when the window is
    // narrow; the statement takes whatever is left, and is the last to be dropped only because it comes last in the rank.
    private static List<Column> Columns(IReadOnlyList<ActivityRow> rows, int width)
    {
        var depth = rows.Count == 0 ? 0 : rows.Max(r => r.Depth);
        var all = new List<Column>
        {
            new("Spid", 6 + (depth > 0 ? 2 * depth : 0), false, Spid, 0),
            new("Login", 14, false, r => r.Session.Login ?? "", 4),
            new("Host", 12, false, r => r.Session.Host ?? "", 11),
            new("Program", 16, false, r => r.Session.Program ?? "", 12),
            new("Database", 12, false, r => r.Session.Database ?? "", 8),
            new("Status", 9, false, r => r.Session.Status, 1),
            new("Command", 12, false, r => r.Session.Command ?? "", 3),
            new("Wait", 16, false, Wait, 5),
            new("Blk", 5, true, r => r.Session.BlockedBy > 0 ? r.Session.BlockedBy.ToString(CultureInfo.InvariantCulture) : "", 2),
            new("CPU", 7, true, r => Duration(r.Session.CpuMs), 9),
            new("Reads", 10, true, r => r.Session.Reads.ToString("N0", CultureInfo.InvariantCulture), 10),
            new("Time", 8, true, r => Duration(r.Session.ElapsedMs), 6),
            new("Tran", 4, true, r => r.Session.OpenTransactions > 0 ? r.Session.OpenTransactions.ToString(CultureInfo.InvariantCulture) : "", 7),
        };
        const int MinStatement = 20;
        var kept = new HashSet<string>();
        var used = 0;
        foreach (var c in all.OrderBy(c => c.Keep))
        {
            if (used + c.Width + 1 + MinStatement > width && c.Keep > 0) continue;
            kept.Add(c.Title);
            used += c.Width + 1;
        }
        var chosen = all.Where(c => kept.Contains(c.Title)).ToList();
        var left = width - used;
        if (left >= 12) chosen.Add(new Column("Statement", left, false, r => Collapse(r.Session.Statement ?? ""), 99));
        return chosen;
    }

    private static string Spid(ActivityRow r)
    {
        var indent = r.Depth == 0 ? "" : new string(' ', 2 * (r.Depth - 1)) + "└ ";
        return indent + r.Spid.ToString(CultureInfo.InvariantCulture) + (r.Session.IsUserProcess ? "" : "·");
    }

    private static string Wait(ActivityRow r) =>
        r.Session.WaitType is { Length: > 0 } type ? type + (r.Session.WaitMs > 0 ? " " + Duration(r.Session.WaitMs) : "") : "";

    // One line of the list, or the titles when `row` is null.
    private static string Line(IReadOnlyList<Column> columns, ActivityRow? row)
    {
        var sb = new StringBuilder();
        foreach (var c in columns)
        {
            var text = Fit(row is null ? c.Title : c.Cell(row), c.Width);
            sb.Append(c.Right ? text.PadLeft(c.Width) : text.PadRight(c.Width)).Append(' ');
        }
        return " " + sb.ToString().TrimEnd();
    }

    private static string Fit(string text, int width) => text.Length <= width ? text : width <= 1 ? text[..width] : text[..(width - 1)] + "…";

    // ── Summary, message, keys ───────────────────────────────────────────────

    private static string Summary(ActivityOverlay a, IReadOnlyList<ActivityRow> rows)
    {
        if (a.Snapshot is not { Permitted: true } snapshot) return a.Loading ? " reading…" : " activity";
        var heads = rows.Count(r => r.IsHeadBlocker);
        var blocked = rows.Count(r => r.IsBlocked);
        var shown = rows.Count == snapshot.Sessions.Count ? $"{rows.Count}" : $"{rows.Count} of {snapshot.Sessions.Count}";
        var text = $" {shown} {(snapshot.Sessions.Count == 1 ? "session" : "sessions")} · {heads} head {(heads == 1 ? "blocker" : "blockers")} · {blocked} blocked";
        text += $" · sleeping {(a.Filter.HideSleeping ? "hidden" : "shown")} · system {(a.Filter.ShowSystem ? "shown" : "hidden")}";
        if (a.LoadedAt is { } at) text += " · " + at.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture);
        return text + (a.Loading ? " · refreshing…" : "");
    }

    private static IWidget MessageLine(ActivityOverlay a)
    {
        if (a.Message is { } message) return new TextBlock(" " + message, a.MessageIsError ? Theming.Error : Theming.Success) { Wrap = false };
        if (a.Error is { } error) return new TextBlock(" Could not read the sessions: " + Collapse(error), Theming.Error) { Wrap = false };
        if (a.Killing) return new TextBlock(" killing…", Theming.Muted) { Wrap = false };
        return new TextBlock("", Theming.Muted) { Wrap = false };
    }

    private static string Keys(KilnModel m, ActivityOverlay a) =>
        a.Detail is not null ? m.KeyLine(KeySurface.Activity, (null, "↑/↓ scroll"), (KeyCommands.ActivityKill, "kill"), (KeyCommands.ActivityRefresh, "refresh"), (null, "esc back to the list"))
        : m.KeyLine(KeySurface.Activity, (null, "↑/↓ move"), (null, "enter details"), (KeyCommands.ActivityKill, "kill"), (KeyCommands.ActivityRefresh, "refresh"),
            (KeyCommands.ActivitySleeping, "sleeping"), (KeyCommands.ActivitySystem, "system"), (null, "esc close"));

    /// <summary>What the dialog says instead of the list to a login that may not look at other sessions.</summary>
    public const string NoPermission =
        " This login cannot see other sessions: it needs the VIEW SERVER STATE permission\n" +
        " (VIEW SERVER PERFORMANCE STATE is enough on SQL Server 2022 and later;\n" +
        " VIEW DATABASE STATE on Azure SQL Database). An administrator can run:\n\n" +
        "     GRANT VIEW SERVER STATE TO [your login];";

    private static IEnumerable<IWidget> ConfirmBody(ActivitySession s)
    {
        yield return new TextBlock($"Kill session {s.Spid}?", Theming.Warning.Bold()) { Wrap = false };
        yield return new TextBlock($" login {s.Login ?? "?"} on {(string.IsNullOrEmpty(s.Host) ? "?" : s.Host)}{(string.IsNullOrEmpty(s.Program) ? "" : " · " + s.Program)}", Style.Default) { Wrap = false };
        yield return new TextBlock(s.Statement is { Length: > 0 } t ? " " + Fit(Collapse(t), 200) : " (no statement)", Theming.Muted) { Height = SizeConstraint.Fixed(2) };
        yield return new TextBlock(s.OpenTransactions > 0 ? $" Its {s.OpenTransactions} open transaction(s) will be rolled back." : " It has no open transaction.", Theming.Muted) { Wrap = false };
        yield return new TextBlock("[y] kill   [n] cancel", Theming.Muted) { Wrap = false };
    }

    // ── The details ──────────────────────────────────────────────────────────

    private static IWidget Details(ActivityOverlay a, ActivityRow row, ActivityGeometry g)
    {
        var lines = DetailLines(a, row, g.InnerWidth);
        var first = Math.Clamp(a.Detail!.Scroll, 0, Math.Max(0, lines.Count - g.DetailRows));
        var shown = lines.Skip(first).Take(g.DetailRows).ToList();
        var spans = new List<StyledSpan>();
        for (var i = 0; i < shown.Count; i++)
        {
            spans.AddRange(shown[i].Spans);
            if (i < shown.Count - 1) spans.Add(new StyledSpan("\n", Style.Default));
        }
        return new TextBlock(new StyledText(spans)) { Wrap = false, Height = SizeConstraint.Fixed(g.DetailRows) };
    }

    /// <summary>The lines of the details of <paramref name="row"/>, text wrapped to <paramref name="width"/> columns.</summary>
    public static IReadOnlyList<StyledText> DetailLines(ActivityOverlay a, ActivityRow row, int width)
    {
        var s = row.Session;
        var lines = new List<StyledText>();
        void Field(string label, string? value)
        {
            if (string.IsNullOrEmpty(value)) return;
            lines.Add(new StyledText([new StyledSpan($" {label,-13}", Theming.Muted), new StyledSpan(value, Style.Default)]));
        }

        var role = row.IsHeadBlocker ? $"head blocker, {row.Blocking} waiting"
            : row.InCycle ? "in a ring of sessions that wait for each other"
            : row.IsBlocked ? $"blocked by {s.BlockedBy}" + (row.Blocking > 0 ? $", blocking {row.Blocking}" : "")
            : "";
        lines.Add(new StyledText([new StyledSpan($" Session {s.Spid}", Theming.Accent), new StyledSpan(role.Length > 0 ? "  " + role : "", row.IsHeadBlocker || row.InCycle ? Theming.Error : Theming.Warning)]));
        lines.Add(new StyledText([new StyledSpan("", Style.Default)]));
        Field("Login", s.Login);
        Field("Host", s.Host);
        Field("Program", s.Program);
        Field("Database", s.Database);
        Field("Status", s.Status + (s.Command is { Length: > 0 } c ? " · " + c : ""));
        Field("Waiting on", s.WaitType is { Length: > 0 } w ? w + (s.WaitMs > 0 ? " for " + Duration(s.WaitMs) : "") + (s.WaitResource is { Length: > 0 } res ? " · " + res : "") : null);
        Field("Blocked by", s.BlockedBy > 0 ? s.BlockedBy.ToString(CultureInfo.InvariantCulture) : null);
        Field("Blocking", row.Blocking > 0 ? $"{row.Blocking} {(row.Blocking == 1 ? "session" : "sessions")}" : null);
        Field("CPU", Duration(s.CpuMs));
        Field("Reads", s.Reads.ToString("N0", CultureInfo.InvariantCulture));
        Field(s.IsSleeping ? "Idle for" : "Running for", Duration(s.ElapsedMs));
        Field("Open trans.", s.OpenTransactions.ToString(CultureInfo.InvariantCulture));
        Field("Kiln's own", a.OwnSpids.Contains(s.Spid) ? "yes: Kiln will not kill it" : null);

        Section(lines, s.IsSleeping ? "Last statement" : "Statement", s.Statement, width);
        var input = a.Detail?.InputState is { } state ? $"({state})" : a.Detail?.InputBuffer;
        Section(lines, "Input buffer", string.IsNullOrWhiteSpace(input) ? "(none)" : input, width);
        return lines;
    }

    private static void Section(List<StyledText> lines, string title, string? text, int width)
    {
        lines.Add(new StyledText([new StyledSpan("", Style.Default)]));
        lines.Add(new StyledText([new StyledSpan(" " + title, Theming.Muted)]));
        foreach (var line in Wrap(text ?? "(none)", Math.Max(10, width - 2)))
            lines.Add(new StyledText([new StyledSpan("  " + line, Style.Default)]));
    }

    // The text with its own line breaks kept, and lines longer than `width` broken at a space when there is one.
    private static IEnumerable<string> Wrap(string text, int width)
    {
        foreach (var raw in text.ReplaceLineEndings("\n").Replace("\t", "    ").Split('\n'))
        {
            var line = raw.TrimEnd();
            while (line.Length > width)
            {
                var cut = line.LastIndexOf(' ', width);
                if (cut <= 0) cut = width;
                yield return line[..cut].TrimEnd();
                line = line[cut..].TrimStart();
            }
            yield return line;
        }
    }

    // ── Text ─────────────────────────────────────────────────────────────────

    /// <summary>The text on one line: every run of white space (a statement's own layout) is a single space.</summary>
    public static string Collapse(string text)
    {
        var sb = new StringBuilder(Math.Min(text.Length, 400));
        var space = false;
        foreach (var ch in text)
        {
            if (char.IsWhiteSpace(ch) || char.IsControl(ch)) { space = sb.Length > 0; continue; }
            if (space) { sb.Append(' '); space = false; }
            sb.Append(ch);
            // Only what the dialog could show; a 20 000 character statement is not scanned to its end for a row of 80 columns.
            if (sb.Length >= 2000) break;
        }
        return sb.ToString();
    }

    /// <summary>A time in few characters: <c>45 ms</c>, <c>3.4 s</c>, <c>2m05s</c>, <c>1h02m</c>, <c>3d4h</c>.</summary>
    public static string Duration(long ms)
    {
        if (ms < 1000) return $"{ms} ms";
        if (ms < 60_000) return (ms / 1000.0).ToString("0.0", CultureInfo.InvariantCulture) + " s";
        var t = TimeSpan.FromMilliseconds(ms);
        if (t.TotalHours < 1) return $"{(int)t.TotalMinutes}m{t.Seconds:00}s";
        if (t.TotalDays < 1) return $"{(int)t.TotalHours}h{t.Minutes:00}m";
        return $"{(int)t.TotalDays}d{t.Hours}h";
    }
}
