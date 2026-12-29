using ConsoleForge.Core;

using Kiln.Connection;
using Kiln.Data.Execution;
using Kiln.Editor;
using Kiln.Keys;
using Kiln.Results;
using Kiln.Settings;

namespace Kiln;

internal sealed partial record KilnModel
{
    /// <inheritdoc/>
    public override Step Update(IMsg msg)
    {
        // A notice lives until the next key, so it is read once and does not need its own timer.
        var model = msg is KeyMsg && Notice is not null && NoticeCanGo ? this with { Notice = null, NoticeIsError = false } : this;
        // The hover box closes with the next key; Esc only closes it (it would otherwise cancel a query).
        if (msg is KeyMsg hoverKey && Hover is not null)
        {
            model = model with { Hover = null };
            if (hoverKey is { Key: ConsoleKey.Escape, Shift: false, Alt: false, Ctrl: false } && ActiveHover is not null) return (model, null);
        }
        return SessionScheduled(model.WithExplorerRoots(model.WithSchemaLoad(model.WithAssist(model.SnippetTracked(model.WithPrefixSettled(msg, model.WithLastPane().Route(msg)))), model.SchemaTouchedBy(msg))));
    }

    private Step Route(IMsg msg)
    {
        if (Retargeted(msg) is { } elsewhere) return elsewhere;

        switch (msg)
        {
            case WindowResizeMsg r:
                {
                    var (resized, started) = (this with { Width = r.Width, Height = r.Height }).Relayout().StartedExplorer();
                    return (resized, started);
                }
            case ConnectedMsg or ConnectFailedMsg:
                {
                    var (model, cmd) = OnConnectResult(msg);
                    var (connected, started) = ((KilnModel)model).StartedExplorer();
                    return (connected, Cmd.Batch(cmd, started));
                }

            // Colouring starts at launch, while the connect screen is still up, so the file is
            // already highlighted when the editor appears.
            case HighlightDueMsg:
                return (this, Highlighting.Run(Editor, ActiveId, SettingsPath, HoldsSettings(Editor)));
            case HighlightedMsg h when h.Language == Editor.Language:
                return this with { Editor = Editor.WithHighlight(h.Version, h.Lines) };
            case DiagnosticsMsg d when d.Version == Editor.Version && d.Language == Editor.Language:
                return this with { Editor = Editor.WithErrors(d.Errors) };
            case OneSettingsBufferMsg one:
                return OneSettingsBuffer(one.Keep);
            case SettingsLinkMsg link when link.Path == Editor.Path:
                {
                    var (known, recolour) = (this with { Editor = Editor with { IsSettingsFile = true } }).LanguageChanged();
                    // Now that it is known to be the settings, another buffer may turn out to have them already.
                    return (known, Cmd.Batch(recolour, Cmd.Msg(new OneSettingsBufferMsg())));
                }
        }

        // Changing a buffer's connection borrows the connect screen's form; the rest of the window carries on
        // meanwhile (a background run's rows, a late save), so only the keys are the form's.
        if (Screen == Screen.Connect && Connect.ReturnTo is not null && msg is not (KeyMsg or PasteMsg or MouseMsg)) return UpdateMain(msg);
        return Screen == Screen.Connect ? UpdateConnect(msg) : UpdateMain(msg);
    }

    private Step UpdateMain(IMsg msg)
    {
        if (Overlay is not null && msg is KeyMsg or PasteMsg) return UpdateAssistOverlay(msg) ?? UpdateExtraOverlay(msg) ?? UpdateDebugOverlay(msg) ?? UpdateOverlay(msg);

        // The key after Ctrl+W is the prefix's, whatever else it means.
        if (WindowPrefix && msg is KeyMsg windowKey) return WindowKey(windowKey);

        if (UpdateDebug(msg) is { } debug) return debug;
        if (UpdateExtras(msg) is { } extra) return extra;
        if (UpdateAssist(msg) is { } assist) return assist;
        if (UpdateReferences(msg) is { } references) return references;
        if (UpdateWorkflow(msg) is { } workflow) return workflow;
        if (UpdateLimits(msg) is { } limits) return limits;
        if (UpdateSnippets(msg) is { } snippets) return snippets;
        if (UpdateDiagnostics(msg) is { } diagnostics) return diagnostics;
        if (UpdateHighlights(msg) is { } highlights) return highlights;
        if (UpdateSettings(msg) is { } settings) return settings;

        if (Find is { } find && Focus == Pane.Editor && msg is KeyMsg or PasteMsg && FindInput(find, msg) is { } handled)
            return handled;

        if (Focus == Pane.Explorer && Explorer.Filtering && msg is KeyMsg or PasteMsg && ExplorerFilterInput(msg) is { } filtered)
            return filtered;

        // An open completion list takes the keys that move, take or close it before the keymap sees them: Esc
        // would cancel a query, Enter and Tab would type.
        if (msg is KeyMsg snippetKey && SnippetKey(snippetKey) is { } snippeting) return snippeting;
        if (msg is KeyMsg listKey && CompletionInput(listKey) is { } completing) return completing;

        // With the list closed, Esc closes the signature help for this call (Vim's Esc leaves Insert mode, which hides it anyway).
        if (msg is KeyMsg { Key: ConsoleKey.Escape, Shift: false, Alt: false, Ctrl: false } && Run is null && Editor.Vim is null && ActiveSignature is { } shown)
            return this with { Signature = shown with { Dismissed = true } };

        switch (msg)
        {
            case KeyMsg key:
                if (IsWindowPrefix(key)) return BeginWindowPrefix();
                if (CommandFor(key) is { } action) return (this with { PanePending = default }).Route(action);
                if (IsTakenAway(key)) return this;
                return Focus switch { Pane.Editor => EditorKey(key), _ => PaneKey(key) };
            case PasteMsg paste when Focus == Pane.Editor:
                return Editor.Vim is null ? Edited(Editor.Insert(paste.Text, out var pasted), pasted) : VimPaste(paste.Text);

            case RunScriptMsg:
                return RunScript();
            case RunStatementMsg:
                return RunStatement();
            case EstimatedPlanMsg:
                return EstimatedPlan(statement: false);
            case EstimatedStatementPlanMsg:
                return EstimatedPlan(statement: true);
            case ToggleActualPlanMsg:
                return ToggleActualPlan();
            case ShowPlanMsg:
                return ShowPlan();
            case CopyPlanXmlMsg:
                return CopyPlanXml();
            case SavePlanMsg:
                return SavePlan();
            case PlanSavedMsg saved:
                return Say("Saved plan to " + saved.Path);
            case PlanSaveFailedMsg failed:
                return Say("Could not save the plan: " + failed.Error, error: true);
            case ScrollPlanDetailsMsg scroll:
                return OnReferences ? ScrollReferenceCode(scroll.Direction) : ScrollPlanDetails(scroll.Direction);
            case MissingIndexMsg:
                return MissingIndexScript();
            case RegionChangedMsg { FocusKey: Views.PlanView.TreeKey } region:
                return this with { Results = Results with { Plan = Results.Plan.WithViewport(region.Region.Height) } };
            case FocusRequestedMsg { Key: Views.PlanView.TreeKey } when Overlay is null:
                return (this with { Focus = Pane.Results }).Relayout();
            case CancelRunMsg:
                return Cancel();
            case RunStartedMsg s when Run?.Id == s.RunId:
                return this with { Run = Run with { Started = s.At, Now = s.At } };
            case ClockMsg c:
                return Ticked(c.Now);
            case BufferConnectedMsg ok:
                return OnBufferConnected(ok);
            case BufferConnectFailedMsg bad:
                return OnBufferConnectFailed(bad);
            case BufferSwitchedMsg switched:
                return OnBufferSwitched(switched);
            case BufferSwitchFailedMsg failed:
                return OnBufferSwitchFailed(failed);
            case ConnectBufferMsg to:
                return ConnectBuffer(to.Target);
            case QueryEventMsg e when Run?.Id == e.RunId:
                return OnQueryEvent(e.Event);
            case RunFailedMsg f when Run?.Id == f.RunId:
                return OnRunFailed(f.Error);
            case RunFinishedMsg done when Run?.Id == done.RunId:
                return WithHistory(done, this with
                {
                    Run = null,
                    OpenTransactions = done.TranCount ?? OpenTransactions,
                    Editor = Editor with { RunLines = null },
                    Info = Info is null ? null : Info with { Database = done.Database },
                    Explorer = Explorer.WithCurrent(done.Database),
                });

            case FormatMsg:
                return Format(selection: true);
            case FormatDocumentMsg:
                return Format(selection: false);
            case FormattedMsg done:
                return OnFormatted(done);

            case SaveMsg:
                return Save();
            case SavedMsg saved:
                return OnSaved(saved);
            case SaveExistsMsg exists:
                return OnSaveExists(exists);
            case SaveFailedMsg failed:
                return (this with { AfterSave = null }).Say("Save failed: " + failed.Error, error: true);

            // The editor's room, from layout: with the find bar open it is what the bar leaves. In Vim mode
            // it is the height Ctrl+D, H and zz work from.
            case RegionChangedMsg { FocusKey: Views.KilnView.EditorKey } region:
                return this with { Editor = Editor.WithViewport(region.Region.Height) };
            case FocusRequestedMsg { Key: Views.KilnView.EditorKey } when Overlay is null:
                return (this with { Focus = Pane.Editor }).Relayout();
            // The grid's room, from layout: its region less the header row (done in ResultsState).
            case RegionChangedMsg { FocusKey: Views.ResultGrid.Key } region:
                return this with { Results = Results.WithGridViewport(region.Region.Height - 1, region.Region.Width) };
            // A click on the grid. Kiln keeps its own focus (F6), so the framework's Tab order is not used.
            case FocusRequestedMsg { Key: Views.ResultGrid.Key } when Overlay is null:
                return (this with { Focus = Pane.Results }).Relayout();
            case SwitchFocusMsg:
                return CycleFocus();
            case MoveFocusMsg move:
                return MoveFocus(move.Direction);
            case ListKeysMsg:
                return ListKeys();
            case FocusPaneMsg to:
                return (this with { Focus = to.Pane, Maximized = null }).Relayout();

            case ToggleExplorerMsg:
                return ToggleExplorer();
            case ResizeExplorerMsg r:
                return ResizeExplorer(r.Columns);
            case ExplorerSelectMsg s:
                return ExplorerSelect(s.Run);
            case ExplorerScriptMsg:
                return ExplorerScript();
            case ExplorerInsertNameMsg:
                return ExplorerInsertName();
            case ExplorerUseMsg:
                return ExplorerUse();
            case ExplorerNewQueryMsg:
                return ExplorerNewQuery();
            case ExplorerRefreshMsg:
                return ExplorerRefresh();
            case ClearExplorerFilterMsg:
                return this with { Explorer = Explorer.ClearFilter() };
            case ExplorerFilterMsg:
                return this with { Explorer = Explorer.BeginFilter(), Focus = Pane.Explorer };
            case ExplorerLoadedMsg loaded:
                return Stepped(Explorer.Loaded(loaded.NodeId, loaded.Children));
            case ExplorerLoadFailedMsg failed:
                return (this with { Explorer = Explorer.Failed(failed.NodeId) }).Say("Explorer: " + failed.Error, error: true);
            case ScriptReadyMsg ready:
                return OnScriptReady(ready);
            case ScriptFailedMsg failed:
                return Say("Could not read the definition: " + failed.Error, error: true);
            case DatabaseChangedMsg changed:
                return OnDatabaseChanged(changed.Database);
            case UseFailedMsg failed:
                return Say("Could not change database: " + failed.Error, error: true);
            // The tree's room, from layout: its region less the border is the rows a page key moves.
            case RegionChangedMsg { FocusKey: Views.KilnView.ExplorerKey } region:
                return this with { Explorer = Explorer.WithViewport(region.Region.Height) };
            case FocusRequestedMsg { Key: Views.KilnView.ExplorerKey } when Overlay is null && ExplorerShown:
                return (this with { Focus = Pane.Explorer }).Relayout();
            case ToggleMaximizeMsg when Focus != Pane.Explorer:
                return (this with { Maximized = Maximized is null ? Focus : null }).Relayout();
            case ResizeSplitMsg r:
                // Resizing a maximized pane shows the split first: there is no divider to move otherwise.
                var split = PaneLayout.Compute(Height, null, SplitEditorRows, Boxed).EditorRows;
                return (this with
                {
                    Maximized = null,
                    SplitEditorRows = PaneLayout.ClampEditorRows(PaneLayout.FreeRows(Height), split + r.Rows, Boxed),
                }).Relayout();
            case ResetSplitMsg:
                return (this with { Maximized = null, SplitEditorRows = null }).Relayout();
            case ToggleResultsTabMsg:
                return this with { Results = Results.WithTab(NextTab()) };
            case MoveResultSetMsg m:
                return this with { Results = Results.MoveSet(m.Delta).WithTab(ResultsTab.Results) };
            case OpenPaletteMsg:
                return this with { Overlay = new PaletteOverlay(CommandPaletteState.From(KilnKeys.For(KeyContext, KeysInUse))) };
            case QuitRequestedMsg:
                return QuitRequested();
            case OpenFileMsg:
                return OpenPrompt();
            case SaveConnectionMsg:
                return SaveConnectionPrompt();
            case ProfilesSavedMsg:
                return this;
            case ToggleVimMsg:
                return SetVim(Editor.Vim is null);
            case ToggleVimClipboardMsg:
                return SetVimClipboard(!Editor.VimClipboard);
            case ProfilesSaveFailedMsg bad:
                return Say("Could not save connections: " + bad.Error, error: true);
            case NewBufferMsg:
                return NewBuffer(notice: "New buffer");
            case CloseBufferMsg:
                return CloseRequested();
            case MoveBufferMsg m:
                return MoveBuffer(m.Delta);
            case SwitchBufferMsg to:
                return to.Index >= Buffers.Count ? Say($"No buffer {to.Index + 1}.") : SwitchTo(to.Index);
            case BuffersMsg:
                return this with { Overlay = new BuffersOverlay(new ListState(Buffers.Count, ActiveIndex, 0, Math.Min(Buffers.Count, BuffersOverlay.Rows))) };
            case DirectoryListedMsg listed:
                return OnDirectoryListed(listed);
            case FileReadMsg read:
                return OnFileRead(read);
            case FileReadFailedMsg failed:
                return OnFileReadFailed(failed);
            case CopyMsg:
                return Copy();
            case CutMsg:
                {
                    var (text, cmd) = Editor.Text.Cut();
                    var next = Editor.With(text, out var changed);
                    return Edited(next, changed, cmd);
                }
            case SelectAllMsg:
                return this with { Editor = Editor.With(Editor.Text.SelectAll(), out _) };
            case UndoMsg:
                return Edited(Editor.Undo(out var undone), undone);
            case RedoMsg:
                return Edited(Editor.Redo(out var redone), redone);
            case FindMsg:
                return OpenFind(replacing: false);
            case ReplaceMsg:
                return OpenFind(replacing: true);
            case FindNextMsg:
                return Find is null ? OpenFind(replacing: false, step: true) : FindStep(forward: true);
            case FindPreviousMsg:
                return Find is null ? OpenFind(replacing: false, step: true, forward: false) : FindStep(forward: false);
            case ToggleMatchCaseMsg when Find is { } f:
                return Researched(f with { Options = f.Options with { MatchCase = !f.Options.MatchCase } });
            case ToggleWholeWordMsg when Find is { } f:
                return Researched(f with { Options = f.Options with { WholeWord = !f.Options.WholeWord } });
            case ReplaceOneMsg when Find is not null:
                return ReplaceOne();
            case ReplaceAllMsg when Find is not null:
                return ReplaceAll();
            case CloseFindMsg when Find is not null:
                return CloseFind();
            case GoToLineMsg g:
                return this with { Editor = Editor.GoToLine(g.Line), Focus = Pane.Editor };

            case CompleteMsg:
                return Complete();
            case RefreshSchemaMsg:
                return RefreshSchema();
            case ToggleAutocompleteMsg:
                return ToggleAutocomplete();
            // The cache is the window's, not a buffer's: a reply is kept whichever buffer is in front, see SchemaLoadedMsg.
            case SchemaLoadedMsg loaded:
                return OnSchemaLoaded(loaded);
            case SchemaLoadFailedMsg failed:
                return OnSchemaLoadFailed(failed);
            case RemoteLoadedMsg remote:
                return OnRemoteLoaded(remote);
            case RemoteLoadFailedMsg remoteFailed:
                return OnRemoteLoadFailed(remoteFailed);
        }
        return this;
    }

    /// <summary>The model with a one-line note for the status bar.</summary>
    internal KilnModel Say(string text, bool error = false) => this with { Notice = text, NoticeIsError = error };

    // ── Editing ──────────────────────────────────────────────────────────────

    private Step EditorKey(KeyMsg key)
    {
        var self = WithSnippetUndoGroup();
        return self.TypedKey(key, self.Editor.Version, self.ActiveCompletion is not null, self.ActiveCompletion?.StartCol ?? -1, self.Editor.Vim?.Mode, self.EditorKeyEdited(key));
    }

    private Step EditorKeyEdited(KeyMsg key)
    {
        if (Editor.Vim is not null) return VimKey(key);
        var next = Editor.HandleKey(key, out var changed);
        return Edited(next, changed);
    }

    private Step Edited(EditorState next, bool changed, ICmd? also = null) => EditedWith(next, changed, also);

    private (KilnModel Model, ICmd? Cmd) EditedWith(EditorState next, bool changed, ICmd? also = null)
    {
        // The debugger's statements point at lines of the text it compiled, so the text stays as it is until the session ends.
        if (changed && Debugging) return (Say(ReadOnlyWhileDebugging), null);
        var model = changed ? this with { Editor = next, Debugger = Debugger.Shifted(Editor.Text, next.Text) } : this with { Editor = next };
        // Colours and parse errors are recomputed once typing pauses, not per keystroke; until then
        // the editor draws the lines that changed plain. Matches are found again at once: they
        // would otherwise point at text that is no longer there.
        return (model.Refound(), changed ? Cmd.Batch(also, Highlighting.Schedule(next.Version, ActiveId)) : also);
    }

    // ── Results pane ─────────────────────────────────────────────────────────

    private Step ResultsKey(KeyMsg key)
    {
        if (Results.Tab is ResultsTab.Locals or ResultsTab.Watch or ResultsTab.CallStack) return DebugTabKey(key);

        if (Results.Tab == ResultsTab.Plan)
        {
            var plan = Results.Plan.HandleKey(key);
            return ReferenceEquals(plan, Results.Plan) ? this : this with { Results = Results with { Plan = plan } };
        }

        if (OnReferences) return WithReferences(Results.References.HandleKey(key));

        if (Results.Tab == ResultsTab.Messages)
            return this with { Results = Results with { LogScroll = Results.LogScroll.HandleKey(key) } };

        if (Results.Tab == ResultsTab.Stats)
            return this with { Results = Results with { Stats = Results.Stats.HandleKey(key) } };

        if (Results.CurrentSet is not { } set) return this;
        var next = Views.ResultGrid.HandleKey(set, key);
        return ReferenceEquals(next, set) ? this : this with { Results = Results.WithCurrent(next) };
    }

    private Step Copy()
    {
        if (Focus == Pane.Editor)
        {
            var (text, cmd) = Editor.Text.Copy();
            return (this with { Editor = Editor with { Text = text } }, cmd);
        }
        if (Results.Tab == ResultsTab.Plan)
        {
            if (Results.Plan.Selected is not { } node) return this;
            var text = string.Join('\n', Plans.PlanDetails.Lines(node, MissingIndexHint).Select(l => l.PlainText));
            return (this.Say("Copied details"), Cmd.SetClipboard(Plans.PlanDetails.Title(node) + "\n" + text));
        }
        if (OnReferences) return Results.References.Selected?.Found is { } found ? (Say("Copied " + found.Reference.Object.DisplayName), Cmd.SetClipboard(found.Reference.Object.DisplayName)) : this;
        if (Results.CurrentSet is not { } set || set.ViewCount == 0) return this;
        return CopyFromGrid(GridPart.Row);
    }

    // ── Running ──────────────────────────────────────────────────────────────

    /// <summary>What a run would execute: the text, and the script lines it covers.</summary>
    /// <remarks><paramref name="Debug"/> marks a request to debug rather than run; <paramref name="StartColumn"/> is where a selection starts on its first line.
    /// <paramref name="Rollback"/> says whether to debug in a transaction that can be rolled back at the end; null when nobody chose, which is no, but asks on a prod connection.</remarks>
    internal readonly record struct RunRequest(string Script, int StartLine, int LastLine, PlanMode? Plan = null, bool? Statistics = null, bool Debug = false, int StartColumn = 0, bool? Rollback = null);

    /// <summary>The selection, or the whole script when nothing is selected.</summary>
    internal RunRequest PlanScript()
    {
        var t = Editor.Text;
        if (!t.HasSelection) return new RunRequest(Editor.FullText, 1, t.Lines.Count);
        var (from, to) = (t.SelectionStart, t.SelectionEnd);
        return new RunRequest(t.SelectedText, from.Row + 1, to.Row + 1);
    }

    /// <summary>The statement under the cursor, or null when there is none.</summary>
    internal RunRequest? PlanStatement()
    {
        var text = Editor.FullText;
        if (Data.Scripting.StatementLocator.Find(text, Editor.CursorOffset) is not { } span) return null;
        var script = span.Text(text);
        return new RunRequest(script, span.StartLine, span.StartLine + script.Count(c => c == '\n'));
    }

    private Step RunScript()
    {
        var p = PlanScript();
        return StartRun(p.Script, p.StartLine, p.LastLine);
    }

    private Step RunStatement() =>
        NotAScript() ?? (PlanStatement() is { } p ? StartRun(p.Script, p.StartLine, p.LastLine) : Say("No statement under the cursor."));

    private Step StartRun(string script, int startLine, int lastLine, PlanMode? plan = null, bool? statistics = null, bool confirmed = false)
    {
        if (NotAScript() is { } refused) return refused;
        // Resolved here, once, so a run waiting for its session to open keeps what was asked when it was.
        var mode = plan ?? (IncludeActualPlan ? PlanMode.Actual : PlanMode.None);
        // An estimated plan executes nothing, so there is nothing to count.
        var counting = mode != PlanMode.Estimated && (statistics ?? IncludeStatistics);
        if (Debugging) return Say($"Debugging: {Press(KeyCommands.Continue)} continues, {Press(KeyCommands.StopDebugging)} stops.");
        if (Session is null && Opener is null && Deferred is { } restored) return RunOnDeferred(restored, new RunRequest(script, startLine, lastLine, mode, counting));
        if (Session is null && Opener is null) return Say("Not connected.", error: true);
        if (Run is not null) return Say("A query is already running.", error: true);
        if (Switching is not null) return Say("Still connecting to " + Switching.Name + ".", error: true);
        if (string.IsNullOrWhiteSpace(script)) return Say("Nothing to run.");
        // Before anything is sent (and before a first run opens its session): what would destroy data is asked about once.
        if (!confirmed && DangerousIn(script, startLine, mode) is { Count: > 0 } risky)
            return this with { Overlay = new ConfirmDangerousOverlay(new RunRequest(script, startLine, lastLine, mode, counting), risky) };
        // Every buffer after the first connects on its first run, not when it is opened.
        if (Session is null) return ConnectThenRun(new RunRequest(script, startLine, lastLine, mode, counting));
        // The handle is a fresh cancellation source: allocation, not I/O. Nothing runs until the
        // subscription it keys is started by the loop.
        var run = new Running.RunState
        {
            Id = NextRunId,
            Handle = new Running.RunHandle(),
            Script = script,
            StartLine = startLine,
            Plan = mode,
            TimeoutSeconds = EffectiveTimeout().Seconds,
            MaxRows = EffectiveMaxRows().Rows,
            Statistics = counting,
        };
        return this with
        {
            Run = run,
            NextRunId = NextRunId + 1,
            Results = Results.ForNewRun(),
            Editor = Editor with { RunLines = (startLine, lastLine), RunErrorLines = [] },
        };
    }

    private Step Cancel()
    {
        // With the tab in front it is the search that is meant, also while a query runs.
        if (Focus == Pane.Results && OnReferences && Results.References.Searching) return StopReferences();
        // Connecting to another server: the reply, when it comes, is dropped and its session closed.
        if (Run is null && PendingRun is null && Switching is not null) return (this with { Switching = null }).Say("Cancelled.");
        if (Run is null && PendingRun is not null) return (this with { PendingRun = null }).Say("Cancelled.");
        if (Run is not { Cancelling: false } run) return this;
        return (this with { Run = run with { Cancelling = true } }, Commands.CancelRun(run.Handle));
    }

    private Step OnQueryEvent(QueryEvent e)
    {
        var results = Results.Apply(e, Run!.Started);
        var marked = e is QueryError error ? WithRunErrorMark(error) : this;
        var last = e switch
        {
            QueryCompleted c => new Running.RunSummary(c.Elapsed, results.TotalRows, results.ErrorCount, false),
            QueryCancelled c => new Running.RunSummary(c.Elapsed, results.TotalRows, results.ErrorCount, true),
            _ => Last,
        };
        return marked with { Results = results, Last = last };
    }

    private Step OnRunFailed(string error)
    {
        var results = Results.Apply(new QueryError { BatchIndex = -1, Message = error, Severity = 16 });
        return this with
        {
            Results = results.WithTab(ResultsTab.Messages),
            Last = new Running.RunSummary(TimeSpan.Zero, 0, 1, false, error),
        };
    }

    // ── Quitting ─────────────────────────────────────────────────────────────

    private Step QuitRequested()
    {
        var dirty = AllBuffers.Where(b => b.Editor.IsDirty).Select(b => b.Id).ToList();
        // With the session kept, what is unsaved is kept with it and comes back on the next launch: nothing to ask.
        if (dirty.Count == 0 || KeepsSession) return Perform(new QuitAction());
        // One unsaved buffer, the one in front, is asked about as a file is; more are listed in one question.
        return this with { Overlay = new ConfirmUnsavedOverlay(new QuitAction(), dirty is [var only] && only == ActiveId ? null : dirty) };
    }

    /// <summary>
    /// Saves the buffers with unsaved changes one after another, each switched to as its turn comes (a buffer
    /// with no file asks for a path), then does <paramref name="then"/>. Each save's reply carries on with the next.
    /// </summary>
    private Step SaveAll(PendingAction? then)
    {
        var all = AllBuffers;
        var i = all.FindIndex(b => b.Editor.IsDirty);
        if (i < 0) return then is null ? (this with { Overlay = null }).Say("All buffers are saved.") : Perform(then);

        var model = (this with { Overlay = null }).SwitchTo(i);
        var next = new SaveAllAction(then);
        if (model.Editor.Path is null) return model.SavePrompt(next);
        return (model with { AfterSave = next }).SaveTo(model.Editor.Path);
    }

    // ── Files ────────────────────────────────────────────────────────────────

    private Step Save()
    {
        if (ShowingModule) return Say(ModuleNotSaved, error: true);
        if (Editor.Path is null) return SavePrompt();
        return SaveTo(Editor.Path);
    }

    private Step OnSaved(SavedMsg saved)
    {
        var next = (this with { Editor = Editor.MarkSaved(saved.Path, saved.Version) with { IsSettingsFile = saved.Settings is not null }, AfterSave = null, SettingsFileOrder = Math.Max(SettingsFileOrder, saved.Settings?.File.Order ?? 0) }).Say("Saved " + Path.GetFileName(saved.Path));
        ICmd? recolour = null;
        if (next.Editor.Language != Editor.Language)
        {
            var (changed, cmd) = next.LanguageChanged();
            (next, recolour) = ((KilnModel)changed, cmd);
        }
        // Applied in a turn of its own: this one may be about a buffer that is not in front, and settings are the window's.
        var also = Cmd.Batch(recolour, saved.Settings is { } settings ? Cmd.Msg(settings) : null, saved.Settings is null ? null : Cmd.Msg(new OneSettingsBufferMsg(ActiveId)));
        if (AfterSave is not { } then) return (next, also);
        var (done, more) = next.Perform(then);
        return (done, Cmd.Batch(also, more));
    }

    /// <summary>Writes the buffer to <paramref name="path"/>.</summary>
    private Step SaveTo(string path, ExistingFile existing = ExistingFile.Replace)
    {
        if (!HoldsSettings(Editor) && SettingsDisk.SamePath(path, SettingsPath) && AllBuffers.Exists(b => b.Id != ActiveId && HoldsSettings(b.Editor)))
            return (this with { AfterSave = null }).Say("settings.json is open in another buffer; change it there.", error: true);
        var editor = Editor;
        IReadOnlyList<string> kept = [];
        // The settings file saved as itself: with what Kiln changed while its text could not be read.
        if (HoldsSettings(editor) && SettingsDisk.SamePath(path, editor.Path!)) editor = editor.WithUngiven(out kept); // it holds a file, so it has a path
        return (this with { Editor = editor }, Cmd.Batch(
            Commands.Save(path, editor.FileText, editor.Version, ActiveId, existing, new(SettingsPath, SettingsWriter, LastSettingChange, kept)),
            kept.Count > 0 ? Highlighting.Schedule(editor.Version, ActiveId) : null));
    }

    /// <summary>Carries out what was waiting for the buffer to be saved or given up.</summary>
    private Step Perform(PendingAction action, bool force = false)
    {
        var next = this with { Overlay = null, AfterSave = null };
        // Whatever the unsaved changes decided, a transaction left open is asked about too (force: it has been, or `!` says no questions).
        if (!force && next.TransactionsLeftBy(action) is { Count: > 0 } left)
            return next with { Overlay = new ConfirmTransactionOverlay(action, left) };
        switch (action)
        {
            case QuitAction:
                return (next, Commands.Shutdown(next.AllBuffers, next.KeepsSession ? next.SessionFiles : null, next.KeepsSession ? next.SessionNow() : null));
            case CloseBufferAction close:
                return next.CloseBuffer(close.BufferId);
            case SaveAllAction all:
                return next.SaveAll(all.Then);
            case SwitchConnectionAction to:
                return next.ConnectBuffer(to.Target, force: true);
            case OpenFileAction open:
                return next.Replaced(open.Path, open.Text, "Opened " + Path.GetFileName(open.Path));
        }
        return next;
    }

    /// <summary>
    /// The model with another file's text in the editor: no undo history, saved state, highlighting
    /// or parse errors of the old one. Results, the connection and the pane layout stay.
    /// </summary>
    private Step Replaced(string? path, string text, string notice)
    {
        if (Debugging) return Say($"Stop debugging first ({Press(KeyCommands.StopDebugging)}).", error: true);
        var editor = WithUnsavedSettings(Editor.Replaced(path, text));
        // The find bar's matches belong to the old text, so it closes.
        // Breakpoints belong to the old text's lines.
        var next = (this with { Editor = editor, Focus = Pane.Editor, Find = null, Debugger = Debugger with { Breakpoints = [] } }).Relayout().Say(notice);
        return (next, text.Length > 0 ? Cmd.Msg(new HighlightDueMsg(editor.Version, ActiveId)) : null);
    }

    // ── Overlays ─────────────────────────────────────────────────────────────

    private Step UpdateOverlay(IMsg msg)
    {
        switch (Overlay)
        {
            case PaletteOverlay p when msg is KeyMsg k:
                var (state, cmd) = p.State.Handle(k);
                return (this with { Overlay = state is null ? null : p with { State = state } }, cmd);

            case ConfirmUnsavedOverlay confirm when msg is KeyMsg k:
                switch (k.Character?.ToString().ToLowerInvariant())
                {
                    case "s" or "y":
                        // With several buffers to save each is switched to in turn, so one without a file can ask for a path.
                        if (confirm.Dirty is not null) return SaveAll(confirm.Then);
                        if (Editor.Path is null) return SavePrompt(confirm.Then);
                        return (this with { Overlay = null, AfterSave = confirm.Then }).SaveTo(Editor.Path);
                    case "d" or "n":
                        return Perform(confirm.Then);
                    case "c":
                        return this with { Overlay = null };
                }
                return k.Key == ConsoleKey.Escape ? this with { Overlay = null } : this;

            case ConfirmRunningOverlay running when msg is KeyMsg k:
                if (k.Character?.ToString().ToLowerInvariant() is "y" or "c") return (this with { Overlay = null }).CloseUnlessDirty();
                return k.Key == ConsoleKey.Escape || k.Character?.ToString().ToLowerInvariant() is "n" ? this with { Overlay = null } : this;

            case BuffersOverlay list when msg is KeyMsg k:
                // The keys buffers were given go to them as they do from the window.
                if (KeysInUse.FindGiven(k, KeyContext with { Surface = KeySurface.Buffers }, typing: false)?.Message(k) is SwitchBufferMsg buffer)
                    return buffer.Index < Buffers.Count ? (this with { Overlay = null }).SwitchTo(buffer.Index) : this;
                switch (k.Key)
                {
                    case ConsoleKey.Escape:
                        return this with { Overlay = null };
                    case ConsoleKey.Enter:
                        return (this with { Overlay = null }).SwitchTo(list.Selection.SelectedIndex);
                }
                // A digit goes straight to that buffer with any modifier, but Alt+1 only while that is still its key.
                if (!IsTakenAway(k, KeySurface.Buffers) && k.Character is { } digit and >= '1' and <= '9' && digit - '1' < Buffers.Count)
                    return (this with { Overlay = null }).SwitchTo(digit - '1');
                return this with { Overlay = list with { Selection = list.Selection.HandleKey(k) } };

            case SaveAsOverlay save:
                return UpdateSavePrompt(save, msg);

            case OpenFileOverlay open:
                return UpdateOpenPrompt(open, msg);

            case SaveProfileOverlay profile:
                return UpdateSaveProfile(profile, msg);
        }
        return this;
    }
}