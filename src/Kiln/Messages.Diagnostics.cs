using ConsoleForge.Core;

namespace Kiln;

// Messages of the diagnostics features: statistics and the activity monitor.

/// <summary>Include STATISTICS IO and TIME with every run, or stop doing so.</summary>
internal sealed record ToggleStatisticsMsg : IMsg;

/// <summary>Bring up the Stats tab.</summary>
internal sealed record ShowStatsMsg : IMsg;
