using System.Globalization;

using ConsoleForge.Core;

using Kiln.Data.Debugging;
using Kiln.Debugging;
using Kiln.Keys;
using Kiln.Results;

namespace Kiln;

// The rows of a watch that is a query, in a popup grid over the debug session. The steps still work while it is open, so
// a temp table can be watched filling up; it follows the watch's new rows after each one.
internal sealed partial record KilnModel
{
    private Step OpenWatchRows()
    {
        var at = Debugger.WatchList.SelectedIndex;
        if (at < 0 || at >= Debugger.Watches.Count) return this;
        if (Debugger.Session is not { } session) return Say($"The rows are there while debugging; {Press(KeyCommands.StartDebugging)} starts.");
        var expression = Debugger.Watches[at];
        if (at >= session.WatchValues.Count || session.WatchValues[at] is not { } value || value.Expression != expression) return Say("Not evaluated yet.");
        if (value.Error is { } error) return Say(error, error: true);
        if (value.Rows is not { } rows) return Say("A single value. A watch such as SELECT * FROM #t, or just #t, has rows to show.");
        return this with { Overlay = new WatchRowsOverlay(ActiveId, at, expression, ResultSetState.Of(rows.Columns, rows.Rows), rows.More) };
    }

    private Step UpdateWatchRows(WatchRowsOverlay o, IMsg msg)
    {
        var (_, _, rows, columns) = WatchRowsOverlay.Layout(Width, Height);
        var set = o.Set.WithViewport(rows, columns);

        // The debugger's own keys go through; everything else belongs to the grid.
        var command = msg is KeyMsg pressed ? On(KeySurface.WatchRows, pressed) : null;
        if (command is { Area: "debug" } && msg is KeyMsg step)
            return (this with { Overlay = o with { Note = null } }).Route(command.Message(step));

        if (set.FilterInput is { } input && !(msg is KeyMsg given && IsGiven(given, KeySurface.WatchRows)))
        {
            return msg switch
            {
                PasteMsg paste => Shown(GridCommands.FilterEdited(set, input.Insert(paste.Text.ReplaceLineEndings("")))),
                KeyMsg { Key: ConsoleKey.Escape } => Noted(GridCommands.Filter(set, "")),
                KeyMsg { Key: ConsoleKey.Enter } => Noted(GridCommands.Filter(set, input.Value.Trim())),
                KeyMsg k => Shown(GridCommands.FilterEdited(set, input.HandleKey(k))),
                _ => this,
            };
        }

        if (msg is not KeyMsg key) return this;
        if (command == KeyCommands.Copy) return CopiedRows(GridPart.Row);
        if (command == KeyCommands.Sort) return Noted(GridCommands.Sort(set));
        if (command == KeyCommands.FilterRows) return Shown(GridCommands.OpenFilter(set));
        if (command == KeyCommands.CopyCell) return CopiedRows(GridPart.Cell);
        if (command == KeyCommands.CopyRowWithHeaders) return CopiedRows(GridPart.RowWithHeaders);
        if (command == KeyCommands.CopyColumn) return CopiedRows(GridPart.Column);
        if (command == KeyCommands.CopyColumnWithHeader) return CopiedRows(GridPart.ColumnWithHeader);
        // Of the defaults only Enter by itself: with Ctrl or Alt it runs something in the window, and is nothing here.
        if (command == KeyCommands.ViewCell && (key is not { Key: ConsoleKey.Enter } or { Ctrl: false, Alt: false } || IsGiven(key, KeySurface.WatchRows)))
            return CellViewer(set, o with { Set = set, Note = null }) is { } viewer ? this with { Overlay = viewer } : this;
        if (command is null && key.Key == ConsoleKey.Escape) return this with { Overlay = null };
        return Shown(Views.ResultGrid.HandleKey(set, key));

        Step Shown(ResultSetState next) => this with { Overlay = o with { Set = next, Note = null } };
        Step Noted((ResultSetState Set, string Notice) done) => this with { Overlay = o with { Set = done.Set, Note = done.Notice } };
        Step CopiedRows(GridPart part)
        {
            if (GridCommands.Copy(set, part) is not var (text, notice)) return this;
            return text.Length > ClipboardLimit
                ? this with { Overlay = o with { Note = $"Too much for the clipboard ({text.Length.ToString("N0", CultureInfo.InvariantCulture)} characters)." } }
                : (this with { Overlay = o with { Note = notice } }, Cmd.SetClipboard(text));
        }
    }

    // The open popup with its watch's new rows (also when a cell of it is being viewed). A watch that now fails says so over
    // the rows it had.
    private KilnModel WithWatchRowsRefreshed(IReadOnlyList<WatchValue> values) => Overlay switch
    {
        WatchRowsOverlay o => this with { Overlay = Refreshed(o, values) },
        CellViewerOverlay { Back: WatchRowsOverlay o } viewer => this with { Overlay = viewer with { Back = Refreshed(o, values) } },
        _ => this,
    };

    private WatchRowsOverlay Refreshed(WatchRowsOverlay o, IReadOnlyList<WatchValue> values)
    {
        if (o.BufferId != ActiveId || o.Index >= values.Count || values[o.Index] is not { } value || value.Expression != o.Expression) return o;
        if (value.Rows is not { } rows) return o with { Error = value.Error ?? "The watch has no rows any more.", Note = null };
        return o with { Set = o.Set.Refreshed(rows.Columns, rows.Rows), More = rows.More, Error = null };
    }

    // An error that stops the session is in the Messages, which the popup would hide.
    private KilnModel WithoutWatchRows()
    {
        var open = Overlay as WatchRowsOverlay ?? (Overlay as CellViewerOverlay)?.Back as WatchRowsOverlay;
        return open?.BufferId == ActiveId ? this with { Overlay = null } : this;
    }
}
