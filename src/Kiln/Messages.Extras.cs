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
