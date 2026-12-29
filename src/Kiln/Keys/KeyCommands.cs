using ConsoleForge.Core;

using Kiln.Data.Debugging;
using Kiln.Debugging;
using Kiln.Explorer;

namespace Kiln.Keys;

/// <summary>
/// Every command that can have a key, by the name it has in <c>settings.json</c>, with when it is offered and when its keys
/// work. A new command goes here and nowhere else: the key map, the palette, the conflicts, <c>kiln --keys</c> and the test
/// that checks <c>docs/keys.md</c> are all made from this list.
/// </summary>
internal static class KeyCommands
{
    /// <summary>
    /// The commands in the order the palette lists them. The order also decides which of two that share a key has it (Ctrl+C
    /// cancels before it copies), so what is particular comes before what is general.
    /// </summary>
    public static IReadOnlyList<KeyCommand> All { get; } =
    [
        // The debugger's come first: F5 and Shift+F5 have another meaning further down (run).
        new("debug.continue", KilnKeys.Continue, new DebugGoMsg(DebugMode.Continue)) { KeysIn = c => c.Debugging, AlwaysLabelled = true, Elsewhere = InWatchRows(debugging: true) },
        new("debug.stop", KilnKeys.StopDebugging, new StopDebugMsg()) { Offered = c => c.Debugging, Elsewhere = InWatchRows(debugging: true) },
        new("debug.start", KilnKeys.StartDebugging, new StartDebugMsg()) { Offered = c => !c.Debugging },
        new("debug.startWithRollback", KilnKeys.StartDebuggingWithRollback, new StartDebugMsg(Rollback: true)) { Offered = c => !c.Debugging },
        new("debug.stepOver", KilnKeys.StepOver, new DebugGoMsg(DebugMode.StepOver)) { Elsewhere = InWatchRows() },
        new("debug.stepInto", KilnKeys.StepInto, new DebugGoMsg(DebugMode.StepInto)) { Elsewhere = InWatchRows() },
        new("debug.stepOut", KilnKeys.StepOut, new DebugGoMsg(DebugMode.StepOut)) { Offered = c => c.Debugging, Elsewhere = InWatchRows(debugging: true) },
        // The line it marks is the editor's, so elsewhere it has no key; the palette still has the command.
        new("debug.toggleBreakpoint", KilnKeys.ToggleBreakpoint, new ToggleBreakpointMsg()) { KeysIn = c => c.Focus == Pane.Editor, AlwaysLabelled = true },
        new("debug.addWatch", KilnKeys.AddWatch, new AddWatchMsg()) { LettersIn = OnWatches },
        new("debug.clearBreakpoints", KilnKeys.ClearBreakpoints, new ClearBreakpointsMsg()),
        new("debug.showCallStack", KilnKeys.ShowCallStack, new ShowCallStackMsg()) { Offered = c => c.Debugging },
        new("debug.clearWatches", KilnKeys.ClearWatches, new RemoveWatchMsg(null)),

        // Cancel is not offered when idle, so Ctrl+C then reaches copy.
        new("run.cancel", KilnKeys.Cancel, new CancelRunMsg()) { Offered = c => c.Running || (c.Searching && OnReferences(c)) },
        new("run.script", KilnKeys.Run, new RunScriptMsg()),
        new("run.statement", KilnKeys.RunStatement, new RunStatementMsg()),
        new("plan.estimate", KilnKeys.EstimatedPlan, new EstimatedPlanMsg()) { Offered = c => !c.Running },
        new("plan.estimateStatement", KilnKeys.EstimatedStatementPlan, new EstimatedStatementPlanMsg()) { Offered = c => !c.Running },
        new("run.toggleActualPlan", KilnKeys.ToggleActualPlan(false), new ToggleActualPlanMsg())
        {
            About = "include the actual plan with every run, or stop",
            Words = c => KilnKeys.ToggleActualPlan(c.ActualPlan).HelpDescription,
        },
        new("plan.show", KilnKeys.ShowPlan, new ShowPlanMsg()) { Offered = c => c.HasPlan },
        new("plan.copyXml", KilnKeys.CopyPlanXml, new CopyPlanXmlMsg()) { Offered = c => c.HasPlan },
        new("plan.save", KilnKeys.SavePlan, new SavePlanMsg()) { Offered = c => c.HasPlan },
        new("plan.scrollDown", KilnKeys.PlanDetailsDown, new ScrollPlanDetailsMsg(1)) { Offered = OnDetails },
        new("plan.scrollUp", KilnKeys.PlanDetailsUp, new ScrollPlanDetailsMsg(-1)) { Offered = OnDetails },
        new("plan.scriptMissingIndex", KilnKeys.MissingIndexScript, new MissingIndexMsg()) { Offered = c => c.MissingIndex, KeysIn = OnPlan },
        // Ahead of find: that one is Ctrl+F with Alt a wildcard, which F4 and Shift+Alt+F are not, but with the formatter
        // first no later pattern can shadow it.
        new("edit.format", KilnKeys.Format, new FormatMsg())
        {
            About = "format the selection, or the whole script",
            Offered = Editing,
            Words = c => c.HasSelection ? "format selection" : "format document",
        },
        new("edit.formatDocument", KilnKeys.FormatDocument, new FormatDocumentMsg()) { About = "format the whole script, also with a selection", Offered = c => Editing(c) && c.HasSelection },
        new("file.save", KilnKeys.Save, new SaveMsg()),
        new("connection.save", KilnKeys.SaveConnection, new SaveConnectionMsg()),
        new("file.open", KilnKeys.OpenFile, new OpenFileMsg()),
        new("buffer.new", KilnKeys.NewBuffer, new NewBufferMsg()),
        new("buffer.close", KilnKeys.CloseBuffer, new CloseBufferMsg()),
        new("buffer.next", KilnKeys.NextBuffer, new MoveBufferMsg(1)),
        new("buffer.previous", KilnKeys.PreviousBuffer, new MoveBufferMsg(-1)),
        new("buffer.list", KilnKeys.Buffers, new BuffersMsg()) { About = "list the buffers" },
        new("pane.next", KilnKeys.SwitchFocus, new SwitchFocusMsg()),
        // With a key also where there is nothing on that side: Alt+Up is Up to the editor, which would move the cursor.
        new("pane.focusLeft", KilnKeys.FocusLeft, new MoveFocusMsg(Direction.Left)),
        new("pane.focusRight", KilnKeys.FocusRight, new MoveFocusMsg(Direction.Right)),
        new("pane.focusUp", KilnKeys.FocusUp, new MoveFocusMsg(Direction.Up)),
        new("pane.focusDown", KilnKeys.FocusDown, new MoveFocusMsg(Direction.Down)),
        new("explorer.toggle", KilnKeys.ToggleExplorer, new ToggleExplorerMsg()) { Hinted = new KeyChord(ConsoleKey.F2) },
        new("explorer.narrow", KilnKeys.NarrowExplorer, new ResizeExplorerMsg(-KilnKeys.ExplorerResizeStep)) { Offered = c => c.Focus == Pane.Explorer },
        new("explorer.widen", KilnKeys.WidenExplorer, new ResizeExplorerMsg(KilnKeys.ExplorerResizeStep)) { Offered = c => c.Focus == Pane.Explorer },
        InExplorer("explorer.selectTop", KilnKeys.ExplorerSelect, new ExplorerSelectMsg(false), c => CanSelect(c.Node)),
        InExplorer("explorer.selectTopAndRun", KilnKeys.ExplorerSelectRun, new ExplorerSelectMsg(true), c => CanSelect(c.Node)),
        InExplorer("explorer.scriptCreate", KilnKeys.ExplorerScript, new ExplorerScriptMsg(), c => CanScript(c.Node)),
        InExplorer("explorer.modify", KilnKeys.ExplorerModify, new ExplorerModifyMsg(), c => CanModify(c.Node)),
        InExplorer("explorer.findReferences", KilnKeys.ExplorerReferences, new ExplorerReferencesMsg(), c => (CanScript(c.Node) || c.Node == ExplorerKind.Column) && !c.NodeOffDatabase),
        InExplorer("explorer.newQuery", KilnKeys.ExplorerNewQuery, new ExplorerNewQueryMsg(), c => c.Node is not null),
        InExplorer("explorer.insertName", KilnKeys.ExplorerInsert, new ExplorerInsertNameMsg(), c => CanName(c.Node)),
        InExplorer("explorer.useDatabase", KilnKeys.ExplorerUse, new ExplorerUseMsg(), CanUse),
        InExplorer("explorer.refresh", KilnKeys.ExplorerRefresh, new ExplorerRefreshMsg(), c => c.Node is not null),
        InExplorer("explorer.filter", KilnKeys.ExplorerFilter, new ExplorerFilterMsg(), _ => true),
        new("pane.toggleMaximize", KilnKeys.Maximize, new ToggleMaximizeMsg()) { About = "maximize the pane, or restore", Offered = c => c.Focus != Pane.Explorer },
        new("pane.growEditor", KilnKeys.GrowEditor, new ResizeSplitMsg(KilnKeys.ResizeStep)),
        new("pane.growResults", KilnKeys.ShrinkEditor, new ResizeSplitMsg(-KilnKeys.ResizeStep)),
        new("pane.resetSizes", KilnKeys.ResetSplit, new ResetSplitMsg()),
        new("results.nextTab", KilnKeys.ToggleTab, new ToggleResultsTabMsg()) { About = "next results tab" },
        new("results.previousSet", KilnKeys.PreviousSet, new MoveResultSetMsg(-1)) { Offered = c => c.Focus != Pane.Explorer, LettersIn = InResults },
        new("results.nextSet", KilnKeys.NextSet, new MoveResultSetMsg(1)) { Offered = c => c.Focus != Pane.Explorer, LettersIn = InResults },
        new("edit.copy", KilnKeys.Copy, new CopyMsg())
        {
            About = "copy the selection, the grid's row, the plan's details or a reference's name",
            Offered = c => c.Focus switch { Pane.Editor => c.HasSelection && !c.Finding, Pane.Results => c.HasRows, _ => false },
            Words = c => c.Focus != Pane.Results ? "copy selection" : c.OnPlan ? "copy details" : c.OnReferences ? "copy name" : "copy row",
            Elsewhere = InWatchRows(),
        },
        new("edit.cut", KilnKeys.Cut, new CutMsg()) { Offered = c => Editing(c) && c.HasSelection },
        // Vim has its own undo (u, Ctrl+R) and no select-all; its keys are the editor's while it is on.
        new("edit.undo", KilnKeys.Undo, new UndoMsg()) { Offered = c => c.Focus == Pane.Editor && c.CanUndo && c.Vim is null },
        new("edit.redo", KilnKeys.Redo, new RedoMsg()) { Offered = c => c.Focus == Pane.Editor && c.CanRedo && c.Vim is null },
        new("edit.selectAll", KilnKeys.SelectAll, new SelectAllMsg()) { Offered = c => Editing(c) && c.Vim is null },
        new("find.open", KilnKeys.Find, new FindMsg()),
        new("find.replace", KilnKeys.Replace, new ReplaceMsg()),
        new("find.next", KilnKeys.FindNext, new FindNextMsg()),
        new("find.previous", KilnKeys.FindPrevious, new FindPreviousMsg()),
        new("find.toggleMatchCase", KilnKeys.MatchCase, new ToggleMatchCaseMsg()) { Offered = c => c.Finding },
        new("find.toggleWholeWord", KilnKeys.WholeWord, new ToggleWholeWordMsg()) { Offered = c => c.Finding },
        new("find.replaceAll", KilnKeys.ReplaceAll, new ReplaceAllMsg()) { Offered = c => c.Finding && c.Replacing },
        new("find.replaceOne", KilnKeys.ReplaceOne, new ReplaceOneMsg()) { Offered = c => c.Finding && c.Replacing },
        new("find.close", KilnKeys.CloseFind, new CloseFindMsg()) { Offered = c => c.Finding },
        // Insert mode only with Vim: elsewhere in Vim these keys are not typing. The input decoder reports Ctrl+Space as
        // Ctrl+2 from a terminal that sends NUL for it.
        new("edit.complete", KilnKeys.Complete, new CompleteMsg())
        {
            Offered = c => Editing(c) && (c.Vim is null || c.Vim == VimMode.Insert),
            Defaults =
            [
                new BoundKey(new KeyChord(ConsoleKey.Spacebar, Ctrl: true), [KeyPattern.WithCtrl(ConsoleKey.Spacebar), KeyPattern.WithCtrl(ConsoleKey.D2)]),
                new BoundKey(new KeyChord(default, '/', Alt: true), [KeyPattern.WithAlt(ConsoleKey.Divide)]),
            ],
        },
        new("connection.refreshSchema", KilnKeys.RefreshSchema, new RefreshSchemaMsg()) { About = "read the names for autocomplete again" },
        new("settings.toggleAutocomplete", KilnKeys.ToggleAutocomplete, new ToggleAutocompleteMsg()),
        new("settings.toggleVim", KilnKeys.ToggleVim, new ToggleVimMsg()),
        new("settings.toggleVimClipboard", KilnKeys.ToggleVimClipboard, new ToggleVimClipboardMsg()),
        new("palette.open", KilnKeys.Palette, new OpenPaletteMsg()) { About = "list every command (the palette)" },
        new("help.listKeys", KilnKeys.ListKeys, new ListKeysMsg()) { About = "list every command and its keys in a new buffer" },
        new("app.quit", KilnKeys.Quit, new QuitRequestedMsg()) { Elsewhere = c => c.Surface is KeySurface.Connections or KeySurface.Connect },

        InGrid("grid.copyCell", KilnKeys.CopyCell, new CopyCellMsg()),
        InGrid("grid.copyRowWithHeaders", KilnKeys.CopyRowWithHeaders, new CopyRowMsg(true)),
        InGrid("grid.copyColumn", KilnKeys.CopyColumn, new CopyColumnMsg(false)),
        InGrid("grid.copyColumnWithHeader", KilnKeys.CopyColumnWithHeader, new CopyColumnMsg(true)),
        InGrid("grid.viewCell", KilnKeys.ViewCell, new ViewCellMsg()),
        InGrid("grid.sort", KilnKeys.SortColumn, new SortGridMsg()),
        InGrid("grid.clearSort", KilnKeys.ClearSort, new ClearSortMsg()) with { Elsewhere = null },
        InGrid("grid.filter", KilnKeys.FilterRows, new FilterGridMsg()),
        // Esc is the running query's first (cancel comes ahead and is offered while one runs).
        InGrid("grid.clearFilter", KilnKeys.ClearFilter, new ClearFilterMsg()) with { Offered = c => c.GridFiltered && c.Focus == Pane.Results && !c.OnPlan, Elsewhere = null },
        new("grid.copyAll", KilnKeys.CopyAll, new ExportChosenMsg(Data.Export.ExportFormat.Tsv, ToFile: false)) { Offered = HasGrid },
        new("history.open", KilnKeys.History, new HistoryMsg()),
        // The find bar reads Alt+C as "match case" while it is open; the palette still offers the command.
        new("connection.change", KilnKeys.ChangeConnection, new ConnectionsMsg()) { DefaultsIn = c => !c.Finding },
        new("connection.switchDatabase", KilnKeys.SwitchDatabase, new DatabasesMsg()) { DefaultsIn = c => !OnDetails(c) },
        new("results.export", KilnKeys.Export, new ExportMsg()) { Offered = HasGrid },
        new("transaction.commit", KilnKeys.Commit, new CommitMsg()),
        new("transaction.rollback", KilnKeys.Rollback, new RollbackMsg()),
        new("connection.tag", KilnKeys.TagConnection, new EnvironmentMsg()) { About = "tag the connection dev, test or prod" },
        new("settings.cycleConfirmDangerous", KilnKeys.CycleDangerGuard, new CycleDangerGuardMsg()) { About = "when to confirm dangerous statements: prod, always, never" },

        // Enter only goes to an error while the Messages tab has the keys and its cursor is on one; the palette entry (no
        // keys) is there whenever the run left an error to go to.
        new("error.goTo", KilnKeys.JumpToError, new JumpToErrorMsg()) { Offered = c => c.Errors, KeysIn = c => c.ErrorSelected },
        new("error.next", KilnKeys.NextError, new StepErrorMsg(1)) { Offered = c => c.Errors && !c.Finding },
        new("error.previous", KilnKeys.PreviousError, new StepErrorMsg(-1)) { Offered = c => c.Errors && !c.Finding },
        new("settings.toggleRestoreSession", KilnKeys.ToggleRestoreSession, new ToggleRestoreSessionMsg()),
        new("run.setTimeout", KilnKeys.SetQueryTimeout, new PromptTimeoutMsg()),
        new("run.setMaxRows", KilnKeys.SetMaxRows, new PromptMaxRowsMsg()),
        new("edit.insertSnippet", KilnKeys.InsertSnippet, new OpenSnippetsMsg()) { Offered = Editing },
        new("run.toggleStatistics", KilnKeys.ToggleStatistics(false), new ToggleStatisticsMsg())
        {
            About = "include statistics IO/TIME with every run, or stop",
            Words = c => KilnKeys.ToggleStatistics(c.Statistics).HelpDescription,
        },
        new("activity.open", KilnKeys.Activity, new ActivityMsg()),
        new("stats.show", KilnKeys.ShowStats, new ShowStatsMsg()) { Offered = c => c.HasStats },
        new("edit.goToDefinition", KilnKeys.GoToDefinition, new GoToDefinitionMsg()) { Offered = Editing },
        new("edit.peekDefinition", KilnKeys.PeekDefinition, new PeekDefinitionMsg()) { Offered = Editing },
        new("edit.findReferences", KilnKeys.FindReferences, new FindReferencesMsg()) { Offered = Editing },
        new("edit.expandStar", KilnKeys.ExpandStar, new ExpandStarMsg()) { Offered = Editing },
        new("edit.showHover", KilnKeys.Hover, new HoverMsg()) { About = "what is the name under the cursor?", Offered = Editing },
        new("settings.toggleCursorLine", KilnKeys.ToggleCursorLine, new ToggleCursorLineMsg()),
        new("settings.open", KilnKeys.OpenSettings, new OpenSettingsMsg()),

        // From here on nothing is in the palette: nine entries for the buffers would fill it, and the rest are keys of one place.
        .. Enumerable.Range(1, 9).Select(GoToBuffer),
        // Tab is the way back to the editor; in the editor it indents.
        new("pane.focusEditor", KilnKeys.FocusEditor, new FocusPaneMsg(Pane.Editor)) { InPalette = false, Offered = c => c.Focus is Pane.Results or Pane.Explorer },
        new("explorer.clearFilter", KilnKeys.ExplorerClearFilter, new ClearExplorerFilterMsg()) { InPalette = false, Offered = c => c.Focus == Pane.Explorer && c.ExplorerFiltered },
        new("references.open", KilnKeys.OpenReference, new OpenReferenceMsg()) { InPalette = false, Offered = c => OnReferences(c) && c.ReferenceSelected },
        new("debug.removeWatch", KilnKeys.RemoveWatch, new RemoveSelectedWatchMsg()) { InPalette = false, Offered = OnWatches },
        new("debug.showWatchRows", KilnKeys.ShowWatchRows, new ShowWatchRowsMsg()) { InPalette = false, Offered = OnWatches },
        new("debug.showFrame", KilnKeys.ShowFrame, new ShowSelectedFrameMsg()) { InPalette = false, Offered = c => c.Focus == Pane.Results && c.OnCallStack },
        In(KeySurface.CellViewer, "cellViewer.toggleWrap", KilnKeys.CellWrap),
        In(KeySurface.CellViewer, "cellViewer.copy", KilnKeys.CellCopy),
        In(KeySurface.CellViewer, "cellViewer.copyRaw", KilnKeys.CellCopyRaw),
        In(KeySurface.CellViewer, "cellViewer.close", KilnKeys.CellClose) with { Fixed = [new KeyChord(ConsoleKey.Escape), new KeyChord(ConsoleKey.Enter)] },
        In(KeySurface.Activity, "activity.refresh", KilnKeys.ActivityRefresh, 'r'),
        In(KeySurface.Activity, "activity.kill", KilnKeys.ActivityKill, 'k'),
        In(KeySurface.Activity, "activity.toggleSleeping", KilnKeys.ActivitySleeping, 's'),
        In(KeySurface.Activity, "activity.toggleSystem", KilnKeys.ActivitySystem, 'x'),
        In(KeySurface.Activity, "activity.back", KilnKeys.ActivityBack) with { Fixed = [new KeyChord(ConsoleKey.Escape)] },
        In(KeySurface.History, "history.insert", KilnKeys.HistoryInsert),
        In(KeySurface.Connections, "connection.new", KilnKeys.ConnectionNew, 'n'),
        In(KeySurface.Connections, "connection.edit", KilnKeys.ConnectionEdit, 'e'),
        In(KeySurface.Connections, "connection.delete", KilnKeys.ConnectionDelete, 'd'),
    ];

    private static readonly Dictionary<string, KeyCommand> ByName = All.ToDictionary(c => c.Name, StringComparer.Ordinal);

    /// <summary>The command called <paramref name="name"/>, or null.</summary>
    public static KeyCommand? Find(string name) => ByName.GetValueOrDefault(name);

    // Those the rest of Kiln asks for by hand: to read a dialog's key, or to say in a sentence which key does something.
    private static KeyCommand Get(string name) => ByName[name];
    public static readonly KeyCommand Cancel = Get("run.cancel"), Run = Get("run.script"), RunStatement = Get("run.statement"), EstimatedPlan = Get("plan.estimate"),
        ToggleActualPlan = Get("run.toggleActualPlan"), ToggleStatistics = Get("run.toggleStatistics"), Export = Get("results.export"), Commands = Get("palette.open"), Quit = Get("app.quit");
    public static readonly KeyCommand StartDebugging = Get("debug.start"), Continue = Get("debug.continue"), StopDebugging = Get("debug.stop"), StepOver = Get("debug.stepOver"),
        StepInto = Get("debug.stepInto"), StepOut = Get("debug.stepOut"), ToggleBreakpoint = Get("debug.toggleBreakpoint"), AddWatch = Get("debug.addWatch"),
        RemoveWatch = Get("debug.removeWatch"), ShowWatchRows = Get("debug.showWatchRows"), ShowFrame = Get("debug.showFrame");
    public static readonly KeyCommand Copy = Get("edit.copy"), Cut = Get("edit.cut"), Undo = Get("edit.undo"), Save = Get("file.save"), NextPane = Get("pane.next"), Maximize = Get("pane.toggleMaximize"),
        NextTab = Get("results.nextTab"), PreviousSet = Get("results.previousSet"), NextSet = Get("results.nextSet"), ToggleExplorer = Get("explorer.toggle"),
        OpenReference = Get("references.open"), MissingIndex = Get("plan.scriptMissingIndex"), GoToError = Get("error.goTo"), NextError = Get("error.next"), GoToDefinition = Get("edit.goToDefinition"), ExplorerNewQuery = Get("explorer.newQuery");
    public static readonly KeyCommand MatchCase = Get("find.toggleMatchCase"), WholeWord = Get("find.toggleWholeWord"), ReplaceAll = Get("find.replaceAll"), CloseFind = Get("find.close");
    public static readonly KeyCommand ViewCell = Get("grid.viewCell"), Sort = Get("grid.sort"), FilterRows = Get("grid.filter"), CopyCell = Get("grid.copyCell"),
        CopyRowWithHeaders = Get("grid.copyRowWithHeaders"), CopyColumn = Get("grid.copyColumn"), CopyColumnWithHeader = Get("grid.copyColumnWithHeader");
    public static readonly KeyCommand CellWrap = Get("cellViewer.toggleWrap"), CellCopy = Get("cellViewer.copy"), CellCopyRaw = Get("cellViewer.copyRaw"), CellClose = Get("cellViewer.close");
    public static readonly KeyCommand ActivityRefresh = Get("activity.refresh"), ActivityKill = Get("activity.kill"), ActivitySleeping = Get("activity.toggleSleeping"),
        ActivitySystem = Get("activity.toggleSystem"), ActivityBack = Get("activity.back"), HistoryInsert = Get("history.insert");
    public static readonly KeyCommand ConnectionNew = Get("connection.new"), ConnectionEdit = Get("connection.edit"), ConnectionDelete = Get("connection.delete");

    // ── Where commands work ──────────────────────────────────────────────────

    private static bool Editing(KeyContext c) => c.Focus == Pane.Editor && !c.Finding;

    private static bool InResults(KeyContext c) => c.Focus == Pane.Results;

    private static bool OnPlan(KeyContext c) => c is { Focus: Pane.Results, OnPlan: true };

    private static bool OnReferences(KeyContext c) => c is { Focus: Pane.Results, OnReferences: true };

    // The tabs with a tree and something to read beside it.
    private static bool OnDetails(KeyContext c) => OnPlan(c) || OnReferences(c);

    private static bool OnWatches(KeyContext c) => c is { Focus: Pane.Results, OnWatch: true };

    private static bool HasGrid(KeyContext c) => c.HasRows && !c.OnPlan && !c.OnReferences;

    private static Func<KeyContext, bool> InWatchRows(bool debugging = false) =>
        c => c.Surface == KeySurface.WatchRows && (!debugging || c.Debugging);

    // An explorer action: in the palette whenever the explorer is on screen and the node allows it, and with a key (a
    // letter, by default) only while the explorer has the focus.
    private static KeyCommand InExplorer(string name, KeyBinding binding, IMsg message, Func<KeyContext, bool> allowed) =>
        new(name, binding, message) { Offered = c => c.ExplorerShown && allowed(c), KeysIn = c => c.Focus == Pane.Explorer && !c.ExplorerFiltering };

    // Only with the grid in front: on the Messages tab Enter goes to an error's line, and the letters have nothing to copy.
    private static KeyCommand InGrid(string name, KeyBinding binding, IMsg message) =>
        new(name, binding, message) { Offered = HasGrid, KeysIn = c => c.Focus == Pane.Results && c.OnGrid, Elsewhere = InWatchRows() };

    private static KeyCommand GoToBuffer(int number) =>
        new("buffer.goTo" + number, KilnKeys.GoToBuffer(number), new SwitchBufferMsg(number - 1)) { InPalette = false, Elsewhere = c => c.Surface == KeySurface.Buffers };

    // A key of one dialog, which asks for it (KeyTable.Find) and does it itself. A letter is taken in both cases and with any
    // modifier, since nothing else there is.
    private static KeyCommand In(KeySurface surface, string name, KeyBinding binding, char? letter = null)
    {
        var command = new KeyCommand(name, binding, NothingMsg.Instance) { InPalette = false, Offered = static _ => false, Elsewhere = c => c.Surface == surface };
        return letter is not { } l ? command : command with
        {
            Defaults = [new BoundKey(new KeyChord(default, l), [new KeyPattern(Character: l), new KeyPattern(Character: char.ToUpperInvariant(l))])],
        };
    }

    private sealed record NothingMsg : IMsg { public static readonly NothingMsg Instance = new(); }

    private static bool CanName(ExplorerKind? node) => node is ExplorerKind.Database or ExplorerKind.Table or ExplorerKind.View or ExplorerKind.Procedure
        or ExplorerKind.Function or ExplorerKind.Column or ExplorerKind.Index or ExplorerKind.Parameter or ExplorerKind.Trigger
        or ExplorerKind.LinkedServer or ExplorerKind.LinkedDatabase or ExplorerKind.LinkedTable or ExplorerKind.LinkedView;

    private static bool CanSelect(ExplorerKind? node) => node is ExplorerKind.Table or ExplorerKind.View or ExplorerKind.LinkedTable or ExplorerKind.LinkedView;

    private static bool CanScript(ExplorerKind? node) => node is ExplorerKind.Table || CanModify(node);

    // A table's definition is a CREATE TABLE, which there is no altering with.
    private static bool CanModify(ExplorerKind? node) => node is ExplorerKind.View or ExplorerKind.Procedure or ExplorerKind.Function or ExplorerKind.Trigger;

    // Everything below the databases belongs to one; the server, its folders and what is on a linked server do not.
    private static bool CanUse(KeyContext c) => c.Node is not null and not (ExplorerKind.Server or ExplorerKind.Databases) && !c.NodeOffDatabase;
}
