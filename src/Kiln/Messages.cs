using ConsoleForge.Core;
using ConsoleForge.Styling;

using Kiln.Data.Execution;
using Kiln.Data.Scripting;

namespace Kiln;

// ── Connecting ───────────────────────────────────────────────────────────────

/// <summary>What the connect command learned about a new session, read where I/O is allowed.</summary>
internal sealed record SessionInfo(string Server, string Database, int Spid);

/// <summary>A connection attempt succeeded; <paramref name="Catalog"/> reads the server's catalog for the explorer, on connections of its own, and <paramref name="Opener"/> opens the sessions the other buffers get.</summary>
internal sealed record ConnectedMsg(int Attempt, SqlSession Session, SessionInfo Info, Data.Catalog.CatalogClient? Catalog = null, Connection.SessionOpener? Opener = null) : IMsg;

/// <summary>A connection attempt failed; <paramref name="Error"/> is the server's or driver's message.</summary>
internal sealed record ConnectFailedMsg(int Attempt, string Error) : IMsg;

/// <summary>The saved connections were written to disk.</summary>
internal sealed record ProfilesSavedMsg : IMsg;

/// <summary>Writing the saved connections failed.</summary>
internal sealed record ProfilesSaveFailedMsg(string Error) : IMsg;

/// <summary>Ask for a name and save the connection in use as a profile.</summary>
internal sealed record SaveConnectionMsg : IMsg;

// ── Editing and highlighting ─────────────────────────────────────────────────

/// <summary>Typing paused: tokenize and parse the buffer as it was at <paramref name="Version"/>.</summary>
internal sealed record HighlightDueMsg(int Version, int BufferId = 0) : IMsg;

/// <summary>Styled lines for the buffer at <paramref name="Version"/>, read as <paramref name="Language"/>: the buffer may have been saved under another extension since.</summary>
internal sealed record HighlightedMsg(int Version, IReadOnlyList<StyledText> Lines, int BufferId = 0, Editor.EditorLanguage Language = Editor.EditorLanguage.Sql) : IMsg;

/// <summary>Parse errors of the buffer at <paramref name="Version"/>, read as <paramref name="Language"/>.</summary>
internal sealed record DiagnosticsMsg(int Version, IReadOnlyList<ScriptError> Errors, int BufferId = 0, Editor.EditorLanguage Language = Editor.EditorLanguage.Sql) : IMsg;

/// <summary>The buffer's file, <paramref name="Path"/>, turned out to be the settings file under another name (a symbolic link); it is to be read as such.</summary>
internal sealed record SettingsLinkMsg(string Path, int BufferId = 0) : IMsg;

/// <summary>Format the selection when there is one, the whole buffer otherwise.</summary>
internal sealed record FormatMsg : IMsg;

/// <summary>Format the whole buffer, selection or not.</summary>
internal sealed record FormatDocumentMsg : IMsg;

/// <summary>
/// The formatter's answer for the buffer as it was at <paramref name="Version"/>, over the text from
/// <paramref name="Start"/> to <paramref name="End"/> (the whole buffer, or the statements a selection
/// touched). <paramref name="Problem"/> is set instead of <paramref name="Result"/> when there was
/// nothing to format.
/// </summary>
internal sealed record FormattedMsg(int Version, int Start, int End, int StartLine, int StartColumn, FormatResult? Result, string? Problem = null, int BufferId = 0) : IMsg;

// ── Running ──────────────────────────────────────────────────────────────────

/// <summary>Run the selection, or the whole script when nothing is selected.</summary>
internal sealed record RunScriptMsg : IMsg;

/// <summary>Run the statement under the cursor.</summary>
internal sealed record RunStatementMsg : IMsg;

/// <summary>Show the estimated plan of the selection, or of the whole script, without running it.</summary>
internal sealed record EstimatedPlanMsg : IMsg;

/// <summary>Show the estimated plan of the statement under the cursor.</summary>
internal sealed record EstimatedStatementPlanMsg : IMsg;

/// <summary>Include the actual plan with every run, or stop doing so.</summary>
internal sealed record ToggleActualPlanMsg : IMsg;

/// <summary>Bring up the Plan tab.</summary>
internal sealed record ShowPlanMsg : IMsg;

/// <summary>Copy the XML of the plan the cursor is in.</summary>
internal sealed record CopyPlanXmlMsg : IMsg;

/// <summary>Save the plan the cursor is in as a <c>.sqlplan</c> file.</summary>
internal sealed record SavePlanMsg : IMsg;

/// <summary>The plan was written to <paramref name="Path"/>.</summary>
internal sealed record PlanSavedMsg(string Path, int BufferId = 0) : IMsg;

/// <summary>Writing the plan failed.</summary>
internal sealed record PlanSaveFailedMsg(string Error, int BufferId = 0) : IMsg;

/// <summary>Put the missing index suggestion of the plan's statement in a new buffer.</summary>
internal sealed record MissingIndexMsg : IMsg;

/// <summary>Scroll the Plan tab's details by half a page; <paramref name="Direction"/> is 1 for down, -1 for up.</summary>
internal sealed record ScrollPlanDetailsMsg(int Direction) : IMsg;

/// <summary>Cancel the running query.</summary>
internal sealed record CancelRunMsg : IMsg;

/// <summary>The run's subscription began; <paramref name="At"/> is its clock.</summary>
internal sealed record RunStartedMsg(int RunId, DateTimeOffset At) : IMsg;

/// <summary>One event of a run, tagged with the run so a late one from an earlier run is ignored.</summary>
internal sealed record QueryEventMsg(int RunId, QueryEvent Event) : IMsg;

/// <summary>What a save does when the file is already there.</summary>
internal enum ExistingFile
{
    /// <summary>Write over it: it is the buffer's own file, or the user said so.</summary>
    Replace,

    /// <summary>Leave it and ask, in the prompt the path was typed in.</summary>
    Ask,

    /// <summary>Leave it and say so, as Vim's <c>:w</c> does.</summary>
    Refuse,
}

/// <summary>Nothing was written: <paramref name="Path"/> exists, and replacing it was not asked for.</summary>
/// <param name="Path">The file.</param>
/// <param name="BufferId">The buffer that was to be saved.</param>
/// <param name="Ask">Ask whether to replace it; otherwise only say that it exists.</param>
internal sealed record SaveExistsMsg(string Path, int BufferId = 0, bool Ask = true) : IMsg;

/// <summary>
/// The run's event stream ended; <paramref name="Database"/> is the session's database after it (a <c>USE</c> may have changed it)
/// and <paramref name="TranCount"/> its <c>internal sealed record SaveFailedMsg(TRANCOUNT</c>, or null when that could not be read (the count then stays as it was).
/// </summary>
internal sealed record RunFinishedMsg(int RunId, string Database, int? TranCount = null) : IMsg;

/// <summary>The run could not start at all (for example the session was busy).</summary>
internal sealed record RunFailedMsg(int RunId, string Error) : IMsg;

/// <summary>Clock tick while a query runs, so elapsed time moves.</summary>
internal sealed record ClockMsg(DateTimeOffset Now) : IMsg;

// ── Files ────────────────────────────────────────────────────────────────────

/// <summary>Save the buffer.</summary>
internal sealed record SaveMsg : IMsg;

/// <summary>The buffer as it was at <paramref name="Version"/> is on disk at <paramref name="Path"/>.</summary>
/// <remarks><paramref name="Settings"/> is there when that is the settings file: what is then to be applied.</remarks>
internal sealed record SavedMsg(string Path, int Version, int BufferId = 0, SettingsEditedMsg? Settings = null) : IMsg;

/// <summary>Writing failed.</summary>
internal sealed record SaveFailedMsg(string Error, int BufferId = 0) : IMsg;

/// <summary>Open the open-file prompt.</summary>
internal sealed record OpenFileMsg : IMsg;

/// <summary>Open a new, empty buffer and switch to it.</summary>
internal sealed record NewBufferMsg : IMsg;

/// <summary>What a directory holds, read for the open-file prompt; <paramref name="Error"/> says why it could not be listed.</summary>
internal sealed record DirectoryListedMsg(string Directory, IReadOnlyList<Files.DirEntry> Entries, string? Error) : IMsg;

/// <summary>The file asked for is read; <paramref name="Path"/> is absolute.</summary>
internal sealed record FileReadMsg(string Path, string Text) : IMsg;

/// <summary>The file asked for cannot be opened.</summary>
internal sealed record FileReadFailedMsg(string Path, string Error) : IMsg;

// ── Buffers ──────────────────────────────────────────────────────────────────
//
// Replies to asynchronous work started from a buffer (highlighting, saving, formatting, switching
// database, connecting) carry the buffer's BufferId, so one that arrives after the user has moved to
// another buffer still lands in the right one; 0 means whichever is active. A run's messages are
// found by their RunId, which is unique across buffers.

/// <summary>Close the active buffer, asking first when it has unsaved changes or a running query.</summary>
internal sealed record CloseBufferMsg : IMsg;

/// <summary>Switch to the next buffer, wrapping round; <paramref name="Delta"/> -1 goes to the previous.</summary>
internal sealed record MoveBufferMsg(int Delta) : IMsg;

/// <summary>Switch to the buffer at <paramref name="Index"/> (0-based, in tab order).</summary>
internal sealed record SwitchBufferMsg(int Index) : IMsg;

/// <summary>Open the list of buffers.</summary>
internal sealed record BuffersMsg : IMsg;

/// <summary>Buffer <paramref name="BufferId"/>'s own session is open (opened on its first run).</summary>
internal sealed record BufferConnectedMsg(int BufferId, SqlSession Session, SessionInfo Info) : IMsg;

/// <summary>Buffer <paramref name="BufferId"/>'s session could not be opened.</summary>
internal sealed record BufferConnectFailedMsg(int BufferId, string Error) : IMsg;

// ── Find and replace ─────────────────────────────────────────────────────────

/// <summary>Open the find bar.</summary>
internal sealed record FindMsg : IMsg;

/// <summary>Open the find bar with its replace row.</summary>
internal sealed record ReplaceMsg : IMsg;

/// <summary>Go to the next match (or open the bar on the last search).</summary>
internal sealed record FindNextMsg : IMsg;

/// <summary>Go to the previous match.</summary>
internal sealed record FindPreviousMsg : IMsg;

/// <summary>Switch case-sensitive search on or off.</summary>
internal sealed record ToggleMatchCaseMsg : IMsg;

/// <summary>Switch whole-word search on or off.</summary>
internal sealed record ToggleWholeWordMsg : IMsg;

/// <summary>Replace the current match and move to the next.</summary>
internal sealed record ReplaceOneMsg : IMsg;

/// <summary>Replace every match, as one undo step.</summary>
internal sealed record ReplaceAllMsg : IMsg;

/// <summary>Close the find bar, leaving the editor on the current match.</summary>
internal sealed record CloseFindMsg : IMsg;

// ── Settings and Vim mode ────────────────────────────────────────────────────

/// <summary>Turn Vim mode on if it is off and off if it is on, and remember the choice.</summary>
internal sealed record ToggleVimMsg : IMsg;

/// <summary>Vim's yanks and deletes going to the system clipboard, or not: flip it and remember it.</summary>
internal sealed record ToggleVimClipboardMsg : IMsg;

// ── Interface ────────────────────────────────────────────────────────────────

/// <summary>Move focus between the editor and the results.</summary>
internal sealed record SwitchFocusMsg : IMsg;

/// <summary>Which way the focus moves.</summary>
internal enum Direction
{
    /// <summary>To the explorer.</summary>
    Left,

    /// <summary>From the explorer to the editor or the results.</summary>
    Right,

    /// <summary>To the editor.</summary>
    Up,

    /// <summary>To the results.</summary>
    Down,
}

/// <summary>Move the focus to the pane on that side, if there is one, restoring the split if it was hidden by maximizing.</summary>
internal sealed record MoveFocusMsg(Direction Direction) : IMsg;

/// <summary>Focus <paramref name="Pane"/>, restoring the split if it was hidden by maximizing.</summary>
internal sealed record FocusPaneMsg(Keys.Pane Pane) : IMsg;

/// <summary>Maximize the focused pane, or restore the split.</summary>
internal sealed record ToggleMaximizeMsg : IMsg;

/// <summary>Move the divider between editor and results by <paramref name="Rows"/>: positive gives the editor more.</summary>
internal sealed record ResizeSplitMsg(int Rows) : IMsg;

/// <summary>Go back to the default editor/results proportion.</summary>
internal sealed record ResetSplitMsg : IMsg;

/// <summary>Swap the Results and Messages tabs.</summary>
internal sealed record ToggleResultsTabMsg : IMsg;

/// <summary>Show the previous or next result set.</summary>
internal sealed record MoveResultSetMsg(int Delta) : IMsg;

/// <summary>Open the command palette.</summary>
internal sealed record OpenPaletteMsg : IMsg;

/// <summary>Quit, asking first if the buffer has unsaved changes.</summary>
internal sealed record QuitRequestedMsg : IMsg;

/// <summary>Copy the selection (editor) or the current row (results).</summary>
internal sealed record CopyMsg : IMsg;

/// <summary>Cut the selection.</summary>
internal sealed record CutMsg : IMsg;

/// <summary>Select the whole buffer.</summary>
internal sealed record SelectAllMsg : IMsg;

/// <summary>Undo the editor's last edit.</summary>
internal sealed record UndoMsg : IMsg;

/// <summary>Redo the edit the editor last undid.</summary>
internal sealed record RedoMsg : IMsg;

/// <summary>Jump the editor cursor to the error on <paramref name="Line"/> (1-based).</summary>
internal sealed record GoToLineMsg(int Line) : IMsg;

// ── Object explorer ──────────────────────────────────────────────────────────

/// <summary>Show or hide the object explorer.</summary>
internal sealed record ToggleExplorerMsg : IMsg;

/// <summary>Make the explorer <paramref name="Columns"/> columns wider (narrower when negative).</summary>
internal sealed record ResizeExplorerMsg(int Columns) : IMsg;

/// <summary>Put <c>SELECT TOP 1000 *</c> for the selected table or view in the editor, and run it when <paramref name="Run"/>.</summary>
internal sealed record ExplorerSelectMsg(bool Run) : IMsg;

/// <summary>Put a <c>CREATE</c> script for the selected object in the editor.</summary>
internal sealed record ExplorerScriptMsg : IMsg;

/// <summary>Put the selected node's quoted name at the editor's cursor.</summary>
internal sealed record ExplorerInsertNameMsg : IMsg;

/// <summary>Make the selected node's database the editor session's current one.</summary>
internal sealed record ExplorerUseMsg : IMsg;

/// <summary>Open a new buffer connected to the selected node's server and database.</summary>
internal sealed record ExplorerNewQueryMsg : IMsg;

/// <summary>Read the selected node's part of the tree from the server again.</summary>
internal sealed record ExplorerRefreshMsg : IMsg;

/// <summary>Start typing a filter for the tree.</summary>
internal sealed record ExplorerFilterMsg : IMsg;

/// <summary>Open the list of every command and its keys in a new buffer.</summary>
internal sealed record ListKeysMsg : IMsg;

/// <summary>Show the whole tree again.</summary>
internal sealed record ClearExplorerFilterMsg : IMsg;

/// <summary>The children of node <paramref name="NodeId"/> were read.</summary>
internal sealed record ExplorerLoadedMsg(string NodeId, IReadOnlyList<Explorer.ExplorerNodeInfo> Children) : IMsg;

/// <summary>Reading the children of node <paramref name="NodeId"/> failed; <paramref name="Error"/> is the server's or driver's message.</summary>
internal sealed record ExplorerLoadFailedMsg(string NodeId, string Error) : IMsg;

/// <summary>The definition asked for by <see cref="ExplorerScriptMsg"/> was read.</summary>
internal sealed record ScriptReadyMsg(Explorer.ExplorerNodeInfo Node, string Definition) : IMsg;

/// <summary>The definition could not be read.</summary>
internal sealed record ScriptFailedMsg(string Error) : IMsg;

/// <summary>The session's database is now <paramref name="Database"/>.</summary>
internal sealed record DatabaseChangedMsg(string Database, int BufferId = 0) : IMsg;

/// <summary>Switching database failed.</summary>
internal sealed record UseFailedMsg(string Error, int BufferId = 0) : IMsg;
