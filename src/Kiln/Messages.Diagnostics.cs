using ConsoleForge.Core;

namespace Kiln;

// Messages of the diagnostics features: statistics and the activity monitor.

/// <summary>Include STATISTICS IO and TIME with every run, or stop doing so.</summary>
internal sealed record ToggleStatisticsMsg : IMsg;

/// <summary>Bring up the Stats tab.</summary>
internal sealed record ShowStatsMsg : IMsg;

// ── Activity monitor ─────────────────────────────────────────────────────────
//
// Replies carry the server's key and not a BufferId: the monitor belongs to the window (it is a dialog, and the buffers
// cannot change under it), and a reply for a server other than the one it shows is dropped.

/// <summary>Open the activity monitor for the active buffer's server.</summary>
internal sealed record ActivityMsg : IMsg;

/// <summary>Clock of the monitor's auto-refresh; <paramref name="Now"/> is the loop's time.</summary>
internal sealed record ActivityTickMsg(DateTimeOffset Now) : IMsg;

/// <summary>The sessions of server <paramref name="Key"/>, read at <paramref name="At"/>.</summary>
internal sealed record ActivityLoadedMsg(string Key, Data.Activity.ActivitySnapshot Snapshot, DateTimeOffset At) : IMsg;

/// <summary>Reading the sessions of server <paramref name="Key"/> failed.</summary>
internal sealed record ActivityFailedMsg(string Key, string Error) : IMsg;

/// <summary>What session <paramref name="Spid"/> last sent, or why that could not be read.</summary>
internal sealed record ActivityInputMsg(string Key, int Spid, string? Text, string? Error) : IMsg;

/// <summary>Session <paramref name="Spid"/> was killed.</summary>
internal sealed record ActivityKilledMsg(string Key, int Spid) : IMsg;

/// <summary>The server refused to kill <paramref name="Spid"/>, with <paramref name="Error"/> as its reason.</summary>
internal sealed record ActivityKillFailedMsg(string Key, int Spid, string Error) : IMsg;
