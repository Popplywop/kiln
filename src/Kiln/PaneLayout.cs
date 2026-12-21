using Kiln.Keys;

namespace Kiln;

/// <summary>How many rows each pane gets. Pure arithmetic over the window height, so the model knows its viewports.</summary>
/// <param name="EditorRows">Rows of editor text (the editor has no chrome).</param>
/// <param name="ResultsRows">Rows of the whole results pane, including its tab bar.</param>
internal readonly record struct PaneLayout(int EditorRows, int ResultsRows)
{
    /// <summary>Rows taken by the status bar and the help bar.</summary>
    public const int BottomRows = 2;

    /// <summary>Tab bar, result set strip and table header: rows of the results pane that are not data.</summary>
    public const int GridChrome = 3;

    /// <summary>Share of the free rows the editor gets when neither pane is maximized, in percent.</summary>
    public const int EditorPercent = 55;

    /// <summary>Rows of grid data in the results pane.</summary>
    public int GridRows => Math.Max(0, ResultsRows - GridChrome);

    /// <summary>The split for a window <paramref name="height"/> rows tall.</summary>
    public static PaneLayout Compute(int height, Pane? maximized)
    {
        var free = Math.Max(2, height - BottomRows);
        return maximized switch
        {
            Pane.Editor => new PaneLayout(free, 0),
            Pane.Results => new PaneLayout(0, free),
            _ => Split(free),
        };
    }

    private static PaneLayout Split(int free)
    {
        var editor = Math.Clamp(free * EditorPercent / 100, 1, free - 1);
        return new PaneLayout(editor, free - editor);
    }
}
