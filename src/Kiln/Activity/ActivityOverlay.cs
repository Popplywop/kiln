using ConsoleForge.Core;

using Kiln.Data.Activity;

namespace Kiln.Activity;

/// <summary>The question before a session is killed: who it is and what it is doing, so there is no killing the wrong one by its number.</summary>
/// <param name="Session">The session as it was listed when the question was asked.</param>
internal sealed record KillConfirm(ActivitySession Session);

/// <summary>What the details of one session show beyond the list.</summary>
/// <param name="Spid">Which session.</param>
/// <param name="InputBuffer">What it last sent to the server, once read; null before then or when it has none.</param>
/// <param name="InputState">Loading, loaded, or failed (with the reason).</param>
/// <param name="Scroll">First line shown.</param>
internal sealed record ActivityDetail(int Spid, string? InputBuffer = null, string? InputState = "loading…", int Scroll = 0);

/// <summary>
/// The activity monitor: who is on the active buffer's server and what they wait for. The snapshot is read by a
/// command (over a connection of its own, so a query running in the buffer does not hold it up) and replaces itself every
/// <see cref="Kiln.KilnModel.ActivityInterval"/> while the monitor is open. What is selected is a session id, not a row, so the cursor stays on the
/// same session when the rows move under it.
/// </summary>
/// <param name="Server">What the title says.</param>
/// <param name="Client">Reads the server; a handle to the outside world, like a buffer's catalog.</param>
/// <param name="Key">Identifies the server (<c>SessionOpener.KeyOf</c>), so a late reply for another does not land here.</param>
/// <param name="OwnSpids">Sessions of Kiln itself (every buffer's): they are marked, and refused for killing.</param>
internal sealed record ActivityOverlay(string Server, ActivityClient Client, string Key, IReadOnlySet<int> OwnSpids) : Overlay
{
    /// <summary>The server's sessions as of the last refresh; null before the first.</summary>
    public ActivitySnapshot? Snapshot { get; init; }

    /// <summary>When the snapshot was taken.</summary>
    public DateTimeOffset? LoadedAt { get; init; }

    /// <summary>A refresh is in flight.</summary>
    public bool Loading { get; init; } = true;

    /// <summary>Why the last refresh failed, shown until the next succeeds.</summary>
    public string? Error { get; init; }

    /// <summary>Which sessions beside the blocking chains are listed.</summary>
    public ActivityFilter Filter { get; init; } = new();

    /// <summary>The highlighted session.</summary>
    public int? SelectedSpid { get; init; }

    /// <summary>First row shown.</summary>
    public int Scroll { get; init; }

    /// <summary>Rows the list shows at once, from the window's size.</summary>
    public int ViewRows { get; init; } = 10;

    /// <summary>The details of a session, while they are open instead of the list.</summary>
    public ActivityDetail? Detail { get; init; }

    /// <summary>The kill question, while it is up.</summary>
    public KillConfirm? Confirm { get; init; }

    /// <summary>The KILL has been sent and not answered.</summary>
    public bool Killing { get; init; }

    /// <summary>The last thing worth saying (a kill's result), until the next key.</summary>
    public string? Message { get; init; }

    /// <summary>Whether <see cref="Message"/> is a problem.</summary>
    public bool MessageIsError { get; init; }

    /// <summary>The rows, in blocking-tree order, under the filter.</summary>
    public IReadOnlyList<ActivityRow> Rows => Snapshot is null ? [] : ActivityTree.Build(Snapshot.Sessions, Filter);

    /// <summary>The session the cursor is on, if it is still there.</summary>
    public ActivityRow? Selected => SelectedSpid is { } spid ? Rows.FirstOrDefault(r => r.Spid == spid) : null;

    /// <summary>Whether the cursor can be left to the next refresh to place (nothing selected yet).</summary>
    private static int IndexOf(IReadOnlyList<ActivityRow> rows, int? spid) => spid is { } s ? rows.ToList().FindIndex(r => r.Spid == s) : -1;

    /// <summary>The list's scroll state for the current rows, as the widget draws it.</summary>
    public ListState List(IReadOnlyList<ActivityRow>? rows = null)
    {
        rows ??= Rows;
        var index = Math.Max(0, IndexOf(rows, SelectedSpid));
        return new ListState(rows.Count, Math.Min(index, Math.Max(0, rows.Count - 1)), Scroll, ViewRows);
    }

    /// <summary>The overlay with a key of the list applied (movement); the same overlay when nothing moves.</summary>
    public ActivityOverlay Moved(KeyMsg key)
    {
        var rows = Rows;
        if (rows.Count == 0) return this;
        var state = List(rows).HandleKey(key);
        return this with { SelectedSpid = rows[state.SelectedIndex].Spid, Scroll = state.ScrollOffset };
    }

    /// <summary>
    /// The overlay with <paramref name="snapshot"/> in place of the last, the cursor on the same session or, when it has gone,
    /// on the row that is now where it was.
    /// </summary>
    public ActivityOverlay Refreshed(ActivitySnapshot snapshot, DateTimeOffset at)
    {
        var before = Rows;
        var previous = Math.Max(0, IndexOf(before, SelectedSpid));
        var next = this with { Snapshot = snapshot, LoadedAt = at, Loading = false, Error = null };
        var rows = next.Rows;
        if (rows.Count == 0) return next with { SelectedSpid = null, Scroll = 0 };
        var spid = SelectedSpid is { } s && rows.Any(r => r.Spid == s) ? s : rows[Math.Min(previous, rows.Count - 1)].Spid;
        var state = new ListState(rows.Count, rows.ToList().FindIndex(r => r.Spid == spid), Scroll, ViewRows);
        return next with { SelectedSpid = spid, Scroll = state.ScrollOffset };
    }

    /// <summary>The overlay with the filter changed, the cursor kept on its session if that is still listed.</summary>
    public ActivityOverlay Filtered(ActivityFilter filter)
    {
        var next = this with { Filter = filter };
        var rows = next.Rows;
        if (rows.Count == 0) return next with { SelectedSpid = null, Scroll = 0 };
        var spid = SelectedSpid is { } s && rows.Any(r => r.Spid == s) ? s : rows[0].Spid;
        var state = new ListState(rows.Count, rows.ToList().FindIndex(r => r.Spid == spid), 0, ViewRows);
        return next with { SelectedSpid = spid, Scroll = state.ScrollOffset };
    }

    /// <summary>The overlay sized for <paramref name="rows"/> list rows.</summary>
    public ActivityOverlay WithViewRows(int rows)
    {
        rows = Math.Max(1, rows);
        if (rows == ViewRows) return this;
        var resized = this with { ViewRows = rows };
        var list = resized.Rows;
        return list.Count == 0 ? resized : resized with { Scroll = resized.List(list).ScrollOffset };
    }
}
