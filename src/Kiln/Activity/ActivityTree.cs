using Kiln.Data.Activity;

namespace Kiln.Activity;

/// <summary>Which sessions the activity monitor lists besides those in a blocking chain, which it always lists.</summary>
/// <param name="HideSleeping">Leave out sessions with no request running.</param>
/// <param name="ShowSystem">List the server's own sessions too.</param>
internal sealed record ActivityFilter(bool HideSleeping = false, bool ShowSystem = false);

/// <summary>A line of the activity list.</summary>
/// <param name="Session">The session.</param>
/// <param name="Depth">0 for a session that is not blocked (or the root of a cycle), 1 for one it blocks directly, and so on.</param>
/// <param name="IsHeadBlocker">It blocks others and nothing blocks it: where the chain has to be broken.</param>
/// <param name="IsBlocked">It waits for another session.</param>
/// <param name="Blocking">How many sessions wait for it, directly or through others.</param>
/// <param name="InCycle">It is the root picked for a ring of sessions that all wait for each other, so there is no head.</param>
internal sealed record ActivityRow(ActivitySession Session, int Depth, bool IsHeadBlocker, bool IsBlocked, int Blocking, bool InCycle)
{
    /// <summary>The session id.</summary>
    public int Spid => Session.Spid;
}

/// <summary>
/// Orders the sessions for the list: blocking chains first, head blockers at the top of each with the sessions they block
/// indented beneath, then everything else by session id. Pure, so the cases that matter (several levels, a cycle, a session
/// blocked by one that is not there) are tested without a server.
/// </summary>
internal static class ActivityTree
{
    /// <summary>The rows to list for <paramref name="sessions"/> under <paramref name="filter"/>.</summary>
    public static IReadOnlyList<ActivityRow> Build(IReadOnlyList<ActivitySession> sessions, ActivityFilter filter)
    {
        // One row per session id, the first if the server somehow lists one twice.
        var byId = new Dictionary<int, ActivitySession>();
        foreach (var s in sessions) byId.TryAdd(s.Spid, s);

        // An edge is a session that waits for another which is in the list; waiting for oneself, for nobody or for a
        // session that is not listed makes none (the last still counts as blocked: it waits).
        var blockedBy = byId.Values.Where(s => s.BlockedBy > 0 && s.BlockedBy != s.Spid && byId.ContainsKey(s.BlockedBy)).ToDictionary(s => s.Spid, s => s.BlockedBy);
        var children = blockedBy.GroupBy(e => e.Value).ToDictionary(g => g.Key, g => g.Select(e => e.Key).Order().ToList());

        // A session in a chain is listed whatever the filter says: leaving the sleeping head of a chain out would show
        // sessions waiting for nothing.
        bool InChain(int spid) => blockedBy.ContainsKey(spid) || children.ContainsKey(spid);
        bool Visible(ActivitySession s) => InChain(s.Spid) || ((s.IsUserProcess || filter.ShowSystem) && !(filter.HideSleeping && s.IsSleeping));

        var rows = new List<ActivityRow>();
        var placed = new HashSet<int>();

        int Descendants(int spid, HashSet<int> seen) =>
            children.TryGetValue(spid, out var kids) ? kids.Where(seen.Add).Sum(k => 1 + Descendants(k, seen)) : 0;

        void Add(int spid, int depth, bool head, bool cycle)
        {
            if (!placed.Add(spid)) return;
            var s = byId[spid];
            rows.Add(new ActivityRow(s, depth, head, s.BlockedBy > 0 && s.BlockedBy != s.Spid, Descendants(spid, [spid]), cycle));
            if (children.TryGetValue(spid, out var kids))
                foreach (var kid in kids) Add(kid, depth + 1, head: false, cycle: false);
        }

        foreach (var spid in byId.Keys.Order().Where(id => children.ContainsKey(id) && !blockedBy.ContainsKey(id))) Add(spid, 0, head: true, cycle: false);
        // What is left of the chains is a ring: each waits for another that waits for it. It has no head, so the lowest id stands in for one.
        foreach (var spid in byId.Keys.Order().Where(id => InChain(id) && !placed.Contains(id))) Add(spid, 0, head: false, cycle: true);
        foreach (var s in byId.Values.OrderBy(s => s.Spid).Where(s => !placed.Contains(s.Spid) && Visible(s))) Add(s.Spid, 0, head: false, cycle: false);
        return rows;
    }
}
