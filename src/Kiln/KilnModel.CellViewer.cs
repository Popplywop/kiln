using System.Globalization;

using ConsoleForge.Core;

using Kiln.Keys;
using Kiln.Results;

namespace Kiln;

// The cell viewer: the grid's current cell in a large dialog.
internal sealed partial record KilnModel
{
    private Step OpenCellViewer()
    {
        if (Results.Tab != ResultsTab.Results || Results.CurrentSet is not { ViewCount: > 0 } set)
            return Say("Nothing in the grid to view.");
        if (set.Grid.SelectedColumn < 1)
            return Say("Move to a data column to view its cell.");
        return CellViewer(set, null) is { } viewer ? this with { Overlay = viewer } : this;
    }

    // The viewer on the cursor's cell of `set`, or null on the row number or with no rows.
    private CellViewerOverlay? CellViewer(ResultSetState set, Overlay? back)
    {
        if (set.ViewCount == 0 || set.Grid.SelectedColumn < 1) return null;
        var row = Math.Clamp(set.Grid.SelectedIndex, 0, set.ViewCount - 1);
        var column = Math.Clamp(set.Grid.SelectedColumn - 1, 0, set.Columns.Count - 1);
        var values = set.Visible[row];
        var content = CellContent.Of(column < values.Length ? values[column] : null, set.Columns[column]);
        var (_, _, rows, columns) = CellViewerOverlay.Layout(Width, Height);
        // Text wraps; indented XML and JSON and the hex dump lose their shape when wrapped, so they scroll sideways.
        var viewer = TextViewerState.Of(content.Text, rows, columns, wrap: content.Kind == CellKind.Text);
        return new CellViewerOverlay(set.Columns[column].DisplayName, row + 1, content, viewer, Back: back);
    }

    private Step UpdateCellViewer(CellViewerOverlay o, IMsg msg)
    {
        if (msg is not KeyMsg key) return this;
        var (_, _, rows, columns) = CellViewerOverlay.Layout(Width, Height);
        var viewer = o.Viewer.WithViewport(rows, columns);

        var command = On(KeySurface.CellViewer, key);
        if (command == KeyCommands.CellClose || (command is null && (key.Key == ConsoleKey.Escape || key is { Key: ConsoleKey.Enter, Ctrl: false, Alt: false })))
            return this with { Overlay = o.Back };
        if (command == KeyCommands.CellWrap)
            return this with { Overlay = o with { Viewer = viewer.ToggleWrap() } };

        // What copying takes is what is shown, indented; the raw copy is the value as the server sent it. Bytes copy as 0x hex either way
        // (a dump is for reading).
        if (command == KeyCommands.CellCopy)
            return CopiedValue(o, o.Content.Kind == CellKind.Binary ? o.Content.Raw : o.Content.Text, "value");
        if (command == KeyCommands.CellCopyRaw)
            return CopiedValue(o, o.Content.Raw, "raw value");

        // Any other key takes the note away, as the status bar's notice goes at the next key.
        var next = viewer.HandleKey(key);
        return ReferenceEquals(next, o.Viewer) && o.Note is null ? this : this with { Overlay = o with { Viewer = next, Note = null } };
    }

    // Copies and stays open (the point of reading a value is often to copy part of it after another look), and says so in the
    // dialog's own key line, since the status bar is behind it.
    private Step CopiedValue(CellViewerOverlay o, string text, string what)
    {
        if (text.Length > ClipboardLimit)
            return this with { Overlay = o with { Note = $"Too much for the clipboard ({text.Length.ToString("N0", CultureInfo.InvariantCulture)} characters); export the column to a file with {Press(KeyCommands.Export)}.", NoteIsError = true } };
        return (this with { Overlay = o with { Note = $"Copied {what} of {o.Column}, row {o.Row.ToString(CultureInfo.InvariantCulture)}", NoteIsError = false } }, Cmd.SetClipboard(text));
    }
}
