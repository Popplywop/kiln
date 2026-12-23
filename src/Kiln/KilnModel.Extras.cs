using ConsoleForge.Core;

using Kiln.Results;

using Kiln.History;

namespace Kiln;

// The entry point for the messages of the features added after the first release (history, export, the
// database picker, the mouse). One place, so a merge with other work on Update has one line to settle.
internal sealed partial record KilnModel
{
    /// <summary>The model's answer to <paramref name="msg"/> when it is one of this file's, or null.</summary>
    private Step? UpdateExtras(IMsg msg)
    {
        if (UpdateSafety(msg) is { } safety) return safety;
        switch (msg)
        {
            // The grid's filter line takes the keys before the keymap's letters do.
            case KeyMsg or PasteMsg when GridFilterEditing:
                return GridFilterInput(msg);
            case ViewCellMsg:
                return OpenCellViewer();
            case SortGridMsg:
                return SortGrid();
            case ClearSortMsg:
                return ClearSort();
            case FilterGridMsg filter:
                return OpenGridFilter(filter.Text);
            case ClearFilterMsg:
                return ClearGridFilter();
            case HistoryMsg:
                return OpenHistory();
            case HistoryLoadedMsg loaded:
                return OnHistoryLoaded(loaded);
            case HistoryWriteFailedMsg failed:
                return Say("Could not write history: " + failed.Error, error: true);
            case CopyCellMsg:
                return CopyFromGrid(GridPart.Cell);
            case CopyRowMsg row:
                return CopyFromGrid(row.WithHeaders ? GridPart.RowWithHeaders : GridPart.Row);
            case CopyColumnMsg column:
                return CopyFromGrid(column.WithHeader ? GridPart.ColumnWithHeader : GridPart.Column);
            case RegionChangedMsg { FocusKey: Views.KilnView.EditorKey } region when Regions.Editor != region.Region:
                return (this with { Regions = Regions with { Editor = region.Region } }).UpdateMain(msg);
            case RegionChangedMsg { FocusKey: Views.ResultGrid.Key } region when Regions.Grid != region.Region:
                return (this with { Regions = Regions with { Grid = region.Region } }).UpdateMain(msg);
            case MouseMsg mouse:
                return OnMouse(mouse);
            case DatabasesMsg:
                return OpenDatabases();
            case DatabasesListedMsg listed:
                return OnDatabasesListed(listed);
            case UseDatabaseMsg use:
                return UseDatabase(use.Database);
            case ConnectionsMsg:
                return OpenConnections();
            case NewConnectionMsg:
                return NewConnection();
            case ExportMsg:
                return OpenExport();
            case ExportChosenMsg chosen:
                return OnExportChosen(chosen);
            case ExportDoneMsg done:
                return OnExportDone(done);
            case ExportExistsMsg exists:
                return OnExportExists(exists);
            case ExportFailedMsg failed:
                return OnExportFailed(failed);
        }
        return null;
    }

    private Step? UpdateExtraOverlay(IMsg msg)
    {
        if (UpdateSafetyOverlay(msg) is { } safety) return safety;
        switch (Overlay)
        {
            case HistoryOverlay h:
                return UpdateHistory(h, msg);
            case PickerOverlay p:
                return UpdatePicker(p, msg);
            case ConnectPasswordOverlay pw:
                return UpdateConnectPassword(pw, msg);
            case ExportPathOverlay e:
                return UpdateExportPath(e, msg);
            case CellViewerOverlay v:
                return UpdateCellViewer(v, msg);
            case LimitOverlay l:
                return UpdateLimitPrompt(l, msg);
            case Activity.ActivityOverlay activity:
                return UpdateActivity(activity, msg);
        }
        return null;
    }
}
