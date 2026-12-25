using ConsoleForge.Core;
using ConsoleForge.Layout;
using ConsoleForge.Styling;
using ConsoleForge.Widgets;

using Kiln.Keys;

namespace Kiln.Views;

/// <summary>The cell viewer dialog: what the value is, the part of it in view, and the keys.</summary>
internal static class CellViewerView
{
    /// <summary>The dialog for <paramref name="o"/>, sized to the window.</summary>
    public static IWidget Render(KilnModel m, CellViewerOverlay o)
    {
        var (width, height, rows, columns) = CellViewerOverlay.Layout(m.Width, m.Height);
        var viewer = o.Viewer.WithViewport(rows, columns);
        var window = viewer.Window();
        var isNull = o.Content.Kind == Results.CellKind.Null;
        // Only the rows in view are handed to the widget, so the value's size does not matter to the frame.
        IWidget text = new TextBlock(string.Join('\n', window), isNull ? Theming.Muted : Style.Default)
        {
            Wrap = false,
            Height = SizeConstraint.Fixed(rows),
        };

        var (first, last) = viewer.VisibleLines;
        var overflows = viewer.Lines.Length > rows || viewer.LongestLine > columns;
        var position = !overflows ? "" : $"line {first:N0}-{last:N0} of {viewer.Lines.Length:N0} · ";
        var keys = o.Note is { } note
            ? new TextBlock(" " + note, o.NoteIsError ? Theming.Error : Theming.Success) { Wrap = false }
            : new TextBlock($" {position}{(viewer.Wrap ? "wrap" : "no wrap")} · ↑↓ PgUp PgDn Home End{(viewer.Wrap ? "" : " ←→")} · {m.KeyLine(KeySurface.CellViewer, (KeyCommands.CellWrap, "wrap"), (KeyCommands.CellCopy, "copy"), (KeyCommands.CellCopyRaw, "copy raw"), (null, "esc close"))}", Theming.Muted) { Wrap = false };

        var body = new Container(Axis.Vertical,
        [
            new TextBlock($" {o.Column} · {o.Content.Description}", Theming.Accent) { Wrap = false },
            text,
            keys,
        ]);
        return OverlayView.Dialog(m, $"Cell · row {o.Row:N0}", body, width, height);
    }
}
