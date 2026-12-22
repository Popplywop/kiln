using ConsoleForge.Core;

namespace Kiln;

// Messages of the result grid's viewer, sort and filter; handled in KilnModel.CellViewer.cs and KilnModel.GridView.cs.

/// <summary>Open the grid's current cell in the cell viewer.</summary>
internal sealed record ViewCellMsg : IMsg;

/// <summary>Sort by the grid's current column: ascending, then descending, then back to the server's order.</summary>
internal sealed record SortGridMsg : IMsg;

/// <summary>Go back to the server's row order.</summary>
internal sealed record ClearSortMsg : IMsg;

/// <summary>
/// Filter the grid's rows. Without <paramref name="Text"/> this opens the filter line over the grid; with it (<c>:filter text</c>)
/// the filter is set at once.
/// </summary>
internal sealed record FilterGridMsg(string? Text = null) : IMsg;

/// <summary>Show all rows again.</summary>
internal sealed record ClearFilterMsg : IMsg;
