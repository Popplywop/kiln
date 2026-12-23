using Kiln.Results;

namespace Kiln.Debugging;

/// <summary>The rows of a watch, in a grid of its own over the window.</summary>
/// <param name="BufferId">The buffer being debugged.</param>
/// <param name="Index">Which of its watches.</param>
/// <param name="Expression">The watch as typed.</param>
/// <param name="Set">The rows, with the grid's cursor, sort and filter.</param>
/// <param name="More">The query had more rows than were kept.</param>
/// <param name="Error">Why the rows could not be read again after the last step; the ones shown are older.</param>
/// <param name="Note">What the last key did, shown in place of the key hints until the next one.</param>
internal sealed record WatchRowsOverlay(int BufferId, int Index, string Expression, ResultSetState Set, bool More, string? Error = null, string? Note = null) : Overlay
{
    /// <summary>
    /// The dialog and the grid's rows and width inside it for a window of this size: one place, so the model (which scrolls by
    /// what is on screen) and the view agree. Two thirds of the height, so some of the script stays in view.
    /// </summary>
    public static (int DialogWidth, int DialogHeight, int Rows, int Columns) Layout(int windowWidth, int windowHeight)
    {
        var width = Math.Max(20, windowWidth - 4);
        var height = Math.Max(7, Math.Min(windowHeight - 2, Math.Max(16, windowHeight * 2 / 3)));
        // Less the box, the description above, the key line below, and the grid's header.
        return (width, height, Math.Max(1, height - 5), Math.Max(1, width - 2));
    }
}
