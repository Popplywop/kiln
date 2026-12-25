using System.Globalization;

using ConsoleForge.Core;
using ConsoleForge.Layout;
using ConsoleForge.Widgets;

using Kiln.Debugging;
using Kiln.Keys;

namespace Kiln.Views;

/// <summary>The popup with a watch's rows: how many there are and where the session is, the grid, and the keys.</summary>
internal static class WatchRowsView
{
    /// <summary>The grid's <c>FocusKey</c>, apart from the results pane's, which is still drawn behind it.</summary>
    public const string Key = "watch-rows";

    /// <summary>The dialog for <paramref name="o"/>, sized to the window.</summary>
    public static IWidget Render(KilnModel m, WatchRowsOverlay o)
    {
        var (width, height, rows, columns) = WatchRowsOverlay.Layout(m.Width, m.Height);
        var set = o.Set.WithViewport(rows, columns);
        var filtered = set.View.Filter is null ? "" : $" · {set.ViewCount.ToString("N0", CultureInfo.InvariantCulture)} match the filter";
        var at = m.Run is not null ? " · running…" : m.Debugger.Session?.State.CurrentSpan is { } next ? $" · paused at line {next.StartLine}" : "";
        var about = o.Error is { } error
            ? new TextBlock(" Not read after the last step: " + error.ReplaceLineEndings(" "), Theming.Error) { Wrap = false }
            : new TextBlock(" " + Size(set.Rows.Count, set.Columns.Count, o.More) + filtered + at, Theming.Accent) { Wrap = false };
        IWidget keys = set.FilterInput is { } input
            ? KilnView.GridFilterLine(input)
            : new TextBlock(" " + (o.Note ?? m.KeyLine(KeySurface.WatchRows, (KeyCommands.StepOver, "step"), (KeyCommands.Continue, "continue"), (KeyCommands.Sort, "sort"), (KeyCommands.FilterRows, "filter"),
                (KeyCommands.CopyCell, "copy cell"), (KeyCommands.ViewCell, "view cell"), (null, "esc close"))), Theming.Muted) { Wrap = false };

        var body = new Container(Axis.Vertical, [about, ResultGrid.Build(set, focused: true, Key), keys]);
        return OverlayView.Dialog(m, "Watch · " + Title(o.Expression, width - 14), body, width, height);
    }

    /// <summary>How big a table is, for the Watch tab and the popup: <c>(12 rows × 4 columns)</c>, with a + when there was more.</summary>
    public static string Size(int rows, int columns, bool more) =>
        $"({rows.ToString("N0", CultureInfo.InvariantCulture)}{(more ? "+" : "")} {(rows == 1 && !more ? "row" : "rows")} × {columns} {(columns == 1 ? "column" : "columns")})";

    private static string Title(string expression, int width)
    {
        var text = expression.ReplaceLineEndings(" ");
        return text.Length > Math.Max(8, width) ? text[..(Math.Max(8, width) - 1)] + "…" : text;
    }
}
