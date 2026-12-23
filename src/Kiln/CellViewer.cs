using Kiln.Results;

namespace Kiln;

/// <summary>
/// One cell's whole value in a large dialog over the grid: scrollable, wrapped or not, indented when it is XML or JSON.
/// </summary>
/// <param name="Column">The column's name.</param>
/// <param name="Row">The row, 1-based, as the grid counts it.</param>
/// <param name="Content">The value laid out; the viewer shows <see cref="CellContent.Text"/>.</param>
/// <param name="Viewer">Which part of it is in view.</param>
/// <param name="Note">What the last copy did, shown in place of the key hints until the next key.</param>
/// <param name="NoteIsError"><paramref name="Note"/> says why nothing was copied.</param>
/// <param name="Back">The dialog it was opened from, which closing it returns to.</param>
internal sealed record CellViewerOverlay(string Column, int Row, CellContent Content, TextViewerState Viewer, string? Note = null, bool NoteIsError = false, Overlay? Back = null) : Overlay
{
    /// <summary>
    /// The dialog and the text region inside it for a window of this size. One place, so the model (which scrolls by what is
    /// on screen) and the view (which draws it) agree.
    /// </summary>
    public static (int DialogWidth, int DialogHeight, int Rows, int Columns) Layout(int windowWidth, int windowHeight)
    {
        var width = Math.Max(20, windowWidth - 2);
        var height = Math.Max(6, windowHeight - 2);
        // Less the box, a column of margin either side, and the description line above and the key line below the text.
        return (width, height, Math.Max(1, height - 4), Math.Max(1, width - 4));
    }
}
