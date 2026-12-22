using Kiln.Keys;

namespace Kiln;

/// <summary>How many rows each pane gets. Pure arithmetic over the window height, so the model knows its viewports.</summary>
/// <param name="EditorRows">Rows of editor text (the editor has no chrome).</param>
/// <param name="ResultsRows">Rows of the whole results pane, including its tab bar.</param>
internal readonly record struct PaneLayout(int EditorRows, int ResultsRows)
{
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
    public int LogRows => Math.Max(0, ResultsRows - TabBarRows);

    /// <summary>
    /// The split for a window <paramref name="height"/> rows tall. <paramref name="editorRows"/> is the
    /// editor's share the user asked for, or null for the default; it is fitted to the window, so one
    /// chosen in a tall window still gives a legal split after the window shrinks.
    /// </summary>
    public static PaneLayout Compute(int height, Pane? maximized, int? editorRows = null)
    {
        var free = Math.Max(2, height - BottomRows);
        return maximized switch
        {
            Pane.Editor => new PaneLayout(free, 0),
            Pane.Results => new PaneLayout(0, free),
            _ => Split(free, editorRows ?? free * EditorPercent / 100),
        };
    }

    /// <summary>
    /// <paramref name="editor"/> rows limited so each pane keeps <see cref="MinPaneRows"/>; a window too
    /// short for that keeps at least one row each.
    /// </summary>
    public static int ClampEditorRows(int free, int editor) =>
        free >= 2 * MinPaneRows ? Math.Clamp(editor, MinPaneRows, free - MinPaneRows) : Math.Clamp(editor, 1, Math.Max(1, free - 1));

    private static PaneLayout Split(int free, int wanted)
    {
        var editor = ClampEditorRows(free, wanted);
        return new PaneLayout(editor, free - editor);
    }

    /// <summary>Rows the window gives both panes together: everything but the status and help bars.</summary>
    public static int FreeRows(int height) => Math.Max(2, height - BottomRows);
}
