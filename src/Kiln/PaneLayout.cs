using Kiln.Keys;

namespace Kiln;

/// <summary>How many rows each pane gets. Pure arithmetic over the window height, so the model knows its viewports.</summary>
/// <param name="EditorRows">Rows of the whole editor pane, including its border when <paramref name="Boxed"/>.</param>
/// <param name="ResultsRows">Rows of the whole results pane, including its border and tab bar.</param>
/// <param name="Boxed">Whether each pane is drawn in a border box. The border takes two rows and two columns from a pane.</param>
internal readonly record struct PaneLayout(int EditorRows, int ResultsRows, bool Boxed = false)
{
    /// <summary>The narrowest window that still draws borders; below it the panes use every column.</summary>
    public const int MinBoxedWidth = 60;

    /// <summary>The shortest window that still draws borders; below it the panes use every row.</summary>
    public const int MinBoxedHeight = 16;

    /// <summary>Rows a border takes from a boxed pane: top and bottom edge.</summary>
    public const int BorderRows = 2;

    /// <summary>Whether a window of this size has room for the borders. Small windows keep the plain layout, where text is the priority.</summary>
    public static bool FitsBorders(int width, int height) => width >= MinBoxedWidth && height >= MinBoxedHeight;

    /// <summary>Rows the border takes from each pane: <see cref="BorderRows"/> when boxed, else none.</summary>
    public int Chrome => Boxed ? BorderRows : 0;

    /// <summary>Rows inside the editor's border: what the text and the find bar share.</summary>
    public int EditorInnerRows => Math.Max(0, EditorRows - Chrome);

    /// <summary>Rows taken by the status bar and the help bar.</summary>
    public const int BottomRows = 2;

    /// <summary>Rows of the results pane taken by its tab bar.</summary>
    public const int TabBarRows = 1;

    /// <summary>Share of the free rows the editor gets when neither pane is maximized, in percent.</summary>
    public const int EditorPercent = 55;

    /// <summary>The fewest rows either pane keeps when the split is resized: room for a few lines of script, or the results' tab bar and a row or two.</summary>
    public const int MinPaneRows = 3;

    /// <summary>
    /// Rows of the Messages log. Only the log needs this: the grid is a keyed <c>Table</c>, so its size
    /// comes back from layout as a <c>RegionChangedMsg</c> rather than from arithmetic here.
    /// </summary>
    public int LogRows => Math.Max(0, ResultsRows - Chrome - TabBarRows);

    /// <summary>
    /// The split for a window <paramref name="height"/> rows tall. <paramref name="editorRows"/> is the
    /// editor's share the user asked for, or null for the default; it is fitted to the window, so one
    /// chosen in a tall window still gives a legal split after the window shrinks.
    /// </summary>
    public static PaneLayout Compute(int height, Pane? maximized, int? editorRows = null, bool boxed = false)
    {
        var free = Math.Max(2, height - BottomRows);
        return maximized switch
        {
            Pane.Editor => new PaneLayout(free, 0, boxed),
            Pane.Results => new PaneLayout(0, free, boxed),
            _ => Split(free, editorRows ?? free * EditorPercent / 100, boxed),
        };
    }

    /// <summary>
    /// <paramref name="editor"/> rows limited so each pane keeps <see cref="MinPaneRows"/>; a window too
    /// short for that keeps at least one row each.
    /// </summary>
    public static int ClampEditorRows(int free, int editor, bool boxed = false)
    {
        // A box keeps the same room inside it, so its border rows come on top of the minimum.
        var min = MinPaneRows + (boxed ? BorderRows : 0);
        return free >= 2 * min ? Math.Clamp(editor, min, free - min) : Math.Clamp(editor, 1, Math.Max(1, free - 1));
    }

    private static PaneLayout Split(int free, int wanted, bool boxed)
    {
        var editor = ClampEditorRows(free, wanted, boxed);
        return new PaneLayout(editor, free - editor, boxed);
    }

    /// <summary>Rows the window gives both panes together: everything but the status and help bars.</summary>
    public static int FreeRows(int height) => Math.Max(2, height - BottomRows);
}
