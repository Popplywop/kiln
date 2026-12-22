using ConsoleForge.Core;

namespace Kiln;

// Messages of the features added after the first release; the model handles them in KilnModel.Extras.cs.

// ── History ──────────────────────────────────────────────────────────────────

/// <summary>Open the query history picker.</summary>
internal sealed record HistoryMsg : IMsg;

// ── Export ───────────────────────────────────────────────────────────────────

/// <summary>Open the export picker for the result set in view.</summary>
internal sealed record ExportMsg : IMsg;

/// <summary>An export format and destination was chosen in the picker.</summary>
internal sealed record ExportChosenMsg(Data.Export.ExportFormat Format, bool ToFile) : IMsg;

/// <summary>The export wrote <paramref name="Rows"/> rows to <paramref name="Path"/>.</summary>
internal sealed record ExportDoneMsg(string Path, long Rows, bool Truncated = false) : IMsg;

/// <summary>The export file already exists; nothing was written.</summary>
internal sealed record ExportExistsMsg(string Path) : IMsg;

/// <summary>The export could not be written.</summary>
internal sealed record ExportFailedMsg(string Error) : IMsg;

// ── Copying from the grid ────────────────────────────────────────────────────

/// <summary>Copy the grid's current cell.</summary>
internal sealed record CopyCellMsg : IMsg;

/// <summary>Copy the grid's current row, with the column names above it when <paramref name="WithHeaders"/>.</summary>
internal sealed record CopyRowMsg(bool WithHeaders) : IMsg;

/// <summary>Copy the grid's current column, with its name first when <paramref name="WithHeader"/>.</summary>
internal sealed record CopyColumnMsg(bool WithHeader) : IMsg;

// ── Databases ────────────────────────────────────────────────────────────────

/// <summary>Open the database switcher.</summary>
internal sealed record DatabasesMsg : IMsg;

/// <summary>The server's databases, read for buffer <paramref name="BufferId"/>'s switcher.</summary>
internal sealed record DatabasesListedMsg(int BufferId, IReadOnlyList<Data.Catalog.CatalogDatabase> Databases, string? Error) : IMsg;

/// <summary>Switch the active buffer to <paramref name="Database"/>.</summary>
internal sealed record UseDatabaseMsg(string Database) : IMsg;

// ── Connections ──────────────────────────────────────────────────────────────

/// <summary>Open the list of connections to point the active buffer at.</summary>
internal sealed record ConnectionsMsg : IMsg;

/// <summary>
/// Point the active buffer at <paramref name="Target"/>. A SQL login without a password is asked for it first.
/// The target's string can hold a password; the record never prints it.
/// </summary>
internal sealed record ConnectBufferMsg(Connection.ConnectionTarget Target) : IMsg;

/// <summary>Add a connection in the connect form and point the active buffer at it.</summary>
internal sealed record NewConnectionMsg : IMsg;

/// <summary>
/// Buffer <paramref name="BufferId"/>'s new connection is open. <paramref name="Token"/> is the one the buffer's
/// <see cref="KilnModel.ConnectionSwitch"/> carries, so a reply to a switch the user gave up on is told apart.
/// </summary>
internal sealed record BufferSwitchedMsg(int BufferId, int Token, Data.Execution.SqlSession Session, SessionInfo Info, Connection.SessionOpener Opener, Data.Catalog.CatalogClient Catalog) : IMsg;

/// <summary>Buffer <paramref name="BufferId"/>'s new connection could not be opened.</summary>
internal sealed record BufferSwitchFailedMsg(int BufferId, int Token, string Error) : IMsg;
