using System.Collections.Immutable;

using ConsoleForge.Core;

using Kiln.Buffers;
using Kiln.Connection;
using Kiln.Data.Connections;
using Kiln.Editor;
using Kiln.Keys;
using Kiln.Results;
using Kiln.Running;

namespace Kiln;

// Several scripts at once, like SSMS query tabs. The model's Editor, Results, Run, Last, Session, Info,
// Find and PendingRun are the *active* buffer's, so everything that edits, runs or shows "the buffer"
// is written once. Buffers holds the others (and a stale copy of the active one, refreshed by
// Synced); switching is a swap of those properties. A message about a buffer that is not active
// (a background run's rows, a late save) is handled by swapping that buffer in, running the ordinary
// handler, and swapping back: InBuffer.
internal sealed partial record KilnModel
{
    /// <summary>
    /// The buffers in tab order. The active buffer's slot is only as fresh as the last <see cref="Synced"/>;
    /// read the live list through <see cref="AllBuffers"/>.
    /// </summary>
    public ImmutableList<ScriptBuffer> Buffers { get; init; } = [new ScriptBuffer { Id = 1 }];

    /// <summary>Position of the active buffer in <see cref="Buffers"/>.</summary>
    public int ActiveIndex { get; init; }

    /// <summary>Id for the next buffer opened; ids are never reused.</summary>
    public int NextBufferId { get; init; } = 2;

    /// <summary>
    /// Number for the next buffer that has neither a file nor a title ("[Query 3]"). Not the buffer's id: opening a file takes one of
    /// those, which would leave gaps. A closed buffer's number is not given out again.
    /// </summary>
    public int NextQueryNumber { get; init; } = 2;

    /// <summary>The first number above those <paramref name="editors"/> go by.</summary>
    private static int QueryNumberAfter(IEnumerable<EditorState> editors) =>
        editors.Where(e => e.IsNumbered).Select(e => e.QueryNumber).DefaultIfEmpty(0).Max() + 1;

    /// <summary>The buffer that was active before this one, for <c>:b#</c>.</summary>
    public int? AlternateId { get; init; }

    /// <summary>
    /// Opens sessions to the active buffer's server, with its credential; null before connecting. Each buffer has
    /// its own, since a buffer can be pointed at another server (see <see cref="ChangeConnection"/>).
    /// </summary>
    public Connection.SessionOpener? Opener { get; init; }

    /// <summary>A change of the active buffer's connection in flight, or null.</summary>
    public ConnectionSwitch? Switching { get; init; }

    /// <summary>Where the active buffer was connected in the last session, until its first run opens a connection (see <see cref="ScriptBuffer.Deferred"/>).</summary>
    public ConnectionTarget? Deferred { get; init; }

    /// <summary>
    /// A change of a buffer's connection that is being opened: <paramref name="Token"/> tells its reply from one
    /// the user has since abandoned, <paramref name="Name"/> is what the status bar says it is connecting to.
    /// </summary>
    internal sealed record ConnectionSwitch(int Token, string Name);

    /// <summary>A run of the active buffer waiting for its session to open.</summary>
    public RunRequest? PendingRun { get; init; }

    /// <summary>Id of the active buffer.</summary>
    public int ActiveId => Buffers[ActiveIndex].Id;

    /// <summary>The active buffer as the model's properties hold it now.</summary>
    internal ScriptBuffer Capture() => new()
    {
        Id = ActiveId,
        Editor = Editor,
        Results = Results,
        Run = Run,
        Last = Last,
        Session = Session,
        Info = Info,
        Find = Find,
        PendingRun = PendingRun,
        Opener = Opener,
        Catalog = Catalog,
        Switching = Switching,
        Deferred = Deferred,
        OpenTransactions = OpenTransactions,
        Debugger = Debugger,
    };

    /// <summary>Every buffer, the active one as it is now.</summary>
    internal ImmutableList<ScriptBuffer> AllBuffers => Buffers.SetItem(ActiveIndex, Capture());

    private KilnModel Synced() => this with { Buffers = AllBuffers };

    // Makes buffer `index` of an already synced model the one the properties show.
    private KilnModel Loaded(ScriptBuffer b, int index) => this with
    {
        ActiveIndex = index,
        Editor = b.Editor,
        Results = b.Results,
        Run = b.Run,
        Last = b.Last,
        Session = b.Session,
        Info = b.Info,
        Find = b.Find,
        PendingRun = b.PendingRun,
        Opener = b.Opener,
        Catalog = b.Catalog,
        Switching = b.Switching,
        Deferred = b.Deferred,
        OpenTransactions = b.OpenTransactions,
        Debugger = b.Debugger,
    };

    private KilnModel Entered(int index)
    {
        var synced = Synced();
        return synced.Loaded(synced.Buffers[index], index);
    }

    // The panes' sizes are reported by layout when they change, not when a buffer is swapped in, so the
    // buffer coming in takes the size the one going out had.
    private ScriptBuffer Adopted(ScriptBuffer b) => b with
    {
        Editor = b.Editor.WithViewport(Editor.Viewport),
        Results = b.Results.WithGridViewport(Results.Viewport, Results.ViewportWidth),
    };

    /// <summary>Position of the buffer with id <paramref name="id"/>, or -1.</summary>
    internal int IndexOfBuffer(int id) => id == ActiveId ? ActiveIndex : Buffers.FindIndex(b => b.Id == id);

    /// <summary>Position of the buffer running <paramref name="runId"/>, or -1.</summary>
    internal int IndexOfRun(int runId)
    {
        if (Run?.Id == runId) return ActiveIndex;
        for (var i = 0; i < Buffers.Count; i++)
            if (i != ActiveIndex && Buffers[i].Run?.Id == runId) return i;
        return -1;
    }

    /// <summary>Position of the buffer holding <paramref name="path"/>, or -1.</summary>
    internal int IndexOfPath(string path)
    {
        var full = Path.GetFullPath(path);
        // Kiln's settings are one file under whatever name it was opened.
        var settings = Settings.SettingsDisk.SamePath(full, SettingsPath);
        var all = AllBuffers;
        for (var i = 0; i < all.Count; i++)
            if (all[i].Editor.Path is { } p && (Settings.SettingsDisk.SamePath(p, full) || (settings && HoldsSettings(all[i].Editor)))) return i;
        return -1;
    }

    /// <summary>The buffers as the tab strip and the picker list them.</summary>
    internal IReadOnlyList<BufferTab> Tabs
    {
        get
        {
            var all = AllBuffers;
            return [.. all.Select((b, i) => new BufferTab(i + 1, b.Editor.DisplayName, b.Editor.IsDirty, b.IsBusy, i == ActiveIndex, b.Info?.Database,
                b.Opener?.Environment ?? ConnectionEnvironment.None, b.OpenTransactions))];
        }
    }

    // ── Switching ────────────────────────────────────────────────────────────

    /// <summary>The model with the buffer at <paramref name="index"/> active.</summary>
    internal KilnModel SwitchTo(int index)
    {
        if (index == ActiveIndex || index < 0 || index >= Buffers.Count) return this;
        var leaving = ActiveId;
        var synced = Synced();
        var target = Adopted(synced.Buffers[index]);
        var next = synced.Loaded(target, index) with { AlternateId = leaving };
        // The explorer marks the database the editor's session is in.
        if (target.Info is { } info) next = next with { Explorer = next.Explorer.WithCurrent(info.Database) };
        return next.Relayout();
    }

    private Step MoveBuffer(int delta) =>
        Buffers.Count < 2 ? this : SwitchTo(((ActiveIndex + delta) % Buffers.Count + Buffers.Count) % Buffers.Count);

    // ── Messages for a buffer that may not be the active one ─────────────────

    /// <summary>
    /// Handles <paramref name="msg"/> in the buffer it is about when that is not the active one, or drops it
    /// when that buffer is gone; null when it is for the active buffer (or for none), which the ordinary
    /// handlers take.
    /// </summary>
    private Step? Retargeted(IMsg msg)
    {
        int index;
        switch (msg)
        {
            case RunStartedMsg m: index = IndexOfRun(m.RunId); break;
            case QueryEventMsg m: index = IndexOfRun(m.RunId); break;
            case RunFailedMsg m: index = IndexOfRun(m.RunId); break;
            case RunFinishedMsg m: index = IndexOfRun(m.RunId); break;
            case Debugging.DebugStepDoneMsg m: index = IndexOfRun(m.RunId); break;
            case Debugging.WatchesEvaluatedMsg m: index = IndexOfRun(m.RunId); break;
            case Debugging.DebugEndedMsg m: index = IndexOfBuffer(m.BufferId); break;
            case HighlightDueMsg { BufferId: > 0 } m: index = IndexOfBuffer(m.BufferId); break;
            case SettingsLinkMsg { BufferId: > 0 } m: index = IndexOfBuffer(m.BufferId); break;
            case HighlightedMsg { BufferId: > 0 } m: index = IndexOfBuffer(m.BufferId); break;
            case DiagnosticsMsg { BufferId: > 0 } m: index = IndexOfBuffer(m.BufferId); break;
            case FormattedMsg { BufferId: > 0 } m: index = IndexOfBuffer(m.BufferId); break;
            case SavedMsg { BufferId: > 0 } m: index = IndexOfBuffer(m.BufferId); break;
            case SaveExistsMsg { BufferId: > 0 } m: index = IndexOfBuffer(m.BufferId); break;
            case SaveFailedMsg { BufferId: > 0 } m: index = IndexOfBuffer(m.BufferId); break;
            case PlanSavedMsg { BufferId: > 0 } m: index = IndexOfBuffer(m.BufferId); break;
            case PlanSaveFailedMsg { BufferId: > 0 } m: index = IndexOfBuffer(m.BufferId); break;
            case DatabaseChangedMsg { BufferId: > 0 } m: index = IndexOfBuffer(m.BufferId); break;
            case UseFailedMsg { BufferId: > 0 } m: index = IndexOfBuffer(m.BufferId); break;
            // The tab comes up in the buffer that asked, and the keyboard stays where it is.
            case ReferenceTargetMsg m:
                index = IndexOfBuffer(m.BufferId);
                if (index >= 0 && index != ActiveIndex) return InBuffer(index, inner => inner.OnReferenceTarget(m, inFront: false));
                break;
            case ReferenceTargetFailedMsg m: index = IndexOfBuffer(m.BufferId); break;
            case ReferencesFoundMsg m: index = IndexOfBuffer(m.BufferId); break;
            case ReferencesReachedMsg m: index = IndexOfBuffer(m.BufferId); break;
            case ReferencesEndedMsg m: index = IndexOfBuffer(m.BufferId); break;
            case BufferConnectedMsg m:
                index = IndexOfBuffer(m.BufferId);
                // Closed while it connected: nobody wants the session.
                if (index < 0) return (this, Commands.Discard(m.Session));
                break;
            case BufferConnectFailedMsg m: index = IndexOfBuffer(m.BufferId); break;
            case BufferSwitchedMsg m:
                index = IndexOfBuffer(m.BufferId);
                if (index < 0) return (this, Commands.Discard(m.Session));
                break;
            case BufferSwitchFailedMsg m: index = IndexOfBuffer(m.BufferId); break;
            default: return null;
        }
        if (index == ActiveIndex) return null;
        return index < 0 ? this : InBuffer(index, inner => inner.Route(msg));
    }

    // Runs `handle` with the buffer at `index` swapped in, then swaps the active one back. What belongs
    // to the window and not the buffer (the explorer's marked database) is put back as it was.
    private Step InBuffer(int index, Func<KilnModel, Step> handle)
    {
        var home = ActiveIndex;
        var explorer = Explorer;
        var (result, cmd) = handle(Entered(index));
        var model = (KilnModel)result;
        // A handler that moved to another buffer itself (save all) meant it.
        if (model.ActiveIndex != index) return (model, cmd);
        return (model.Entered(home) with { Explorer = explorer }, cmd);
    }

    // ── Running in each buffer ───────────────────────────────────────────────

    // The clock moves every running buffer's elapsed time, the active one's and the others'.
    private KilnModel Ticked(DateTimeOffset now)
    {
        var buffers = Buffers;
        var changed = false;
        for (var i = 0; i < buffers.Count; i++)
        {
            if (i == ActiveIndex || buffers[i].Run is not { } run) continue;
            buffers = buffers.SetItem(i, buffers[i] with { Run = run with { Now = now } });
            changed = true;
        }
        if (Run is null && !changed) return this;
        return this with { Buffers = buffers, Run = Run is null ? null : Run with { Now = now } };
    }

    // The first run of a buffer that has no session yet: open one (in the database the buffer is set to),
    // then run what was asked.
    private Step ConnectThenRun(RunRequest request)
    {
        if (PendingRun is not null) return Say("Still connecting.");
        return ((this with { PendingRun = request }).Say("Connecting this buffer…"),
            Commands.OpenBufferSession(Opener!, ActiveId, Info?.Database));
    }

    private Step OnBufferConnected(BufferConnectedMsg ok)
    {
        // A session already there means a second connect raced the first: keep the one in use.
        if (Session is not null) return (this, Commands.Discard(ok.Session));
        var model = this with { Session = ok.Session, Info = ok.Info };
        if (model.PendingRun is not { } pending) return model;
        if (pending.Debug) return (model with { PendingRun = null, Notice = null }).StartDebug(pending, confirmed: true);
        return (model with { PendingRun = null, Notice = null }).StartRun(pending.Script, pending.StartLine, pending.LastLine, pending.Plan, pending.Statistics, confirmed: true);
    }

    private Step OnBufferConnectFailed(BufferConnectFailedMsg bad) =>
        (this with { PendingRun = null }).Say("Could not connect this buffer: " + bad.Error, error: true);

    // ── Opening and closing ──────────────────────────────────────────────────

    /// <summary>
    /// A buffer for <paramref name="text"/> read from <paramref name="path"/>, set up like the active one. Without a path or a
    /// <paramref name="title"/> it takes <see cref="NextQueryNumber"/>: add it with <see cref="Numbered"/>.
    /// </summary>
    private ScriptBuffer Fresh(string? path, string text, string? title = null)
    {
        // Vim keys and the clipboard setting are the window's, so they are the same in every buffer.
        var editor = EditorState.Open(path, text).WithVimClipboard(Editor.VimClipboard).WithVim(Editor.Vim is not null).WithViewport(Editor.Viewport)
            with { Title = title, QueryNumber = path is null && title is null ? NextQueryNumber : 0 };
        return new ScriptBuffer
        {
            Id = NextBufferId,
            Editor = WithUnsavedSettings(editor),
            Results = new ResultsState().WithGridViewport(Results.Viewport, Results.ViewportWidth).WithLogRows(Layout.LogRows),
            // Opens in the database this buffer is in; SPID 0 marks that it has no session yet.
            Info = Info is null ? null : Info with { Database = Session?.Database ?? Info.Database, Spid = 0 },
            // Joins the server this buffer is on, with the same credential: no second password prompt.
            Opener = Opener,
            Catalog = Catalog,
            Deferred = Deferred,
        };
    }

    // The model once `fresh` is one of its buffers: its id and its number, if it has one, are taken.
    private KilnModel Numbered(ScriptBuffer fresh) => this with
    {
        NextBufferId = fresh.Id + 1,
        NextQueryNumber = fresh.Editor.IsNumbered ? fresh.Editor.QueryNumber + 1 : NextQueryNumber,
    };

    /// <summary>Adds a buffer at the end and switches to it.</summary>
    private Step NewBuffer(string? path = null, string text = "", string? notice = null, string? title = null)
    {
        var buffer = Fresh(path, text, title);
        var synced = Synced().Numbered(buffer);
        synced = synced with { Buffers = synced.Buffers.Add(buffer) };
        var model = synced.SwitchTo(synced.Buffers.Count - 1);
        model = model with { Focus = Pane.Editor, Maximized = model.Maximized == Pane.Results ? null : model.Maximized, Find = null };
        model = model.Relayout();
        if (notice is not null) model = model.Say(notice);
        return (model, text.Length > 0 ? Cmd.Msg(new HighlightDueMsg(buffer.Editor.Version, buffer.Id)) : null);
    }

    private Step CloseRequested()
    {
        if (Run is not null || PendingRun is not null) return this with { Overlay = new ConfirmRunningOverlay(ActiveId) };
        return CloseUnlessDirty();
    }

    private Step CloseUnlessDirty() =>
        Editor.IsDirty
            ? this with { Overlay = new ConfirmUnsavedOverlay(new CloseBufferAction(ActiveId)) }
            : Perform(new CloseBufferAction(ActiveId));

    /// <summary>Closes the buffer with id <paramref name="id"/>: its run is cancelled and its session closed. The last buffer becomes a new empty one.</summary>
    private Step CloseBuffer(int id)
    {
        var all = AllBuffers;
        var i = all.FindIndex(b => b.Id == id);
        if (i < 0) return this;
        var gone = all[i];

        if (all.Count == 1)
        {
            // Nothing to close into: a fresh buffer on the same connection.
            // The session lives on, so a transaction open on it does too.
            var fresh = Fresh(null, "") with { Session = gone.Session, Info = gone.Info, OpenTransactions = gone.OpenTransactions };
            var cleared = (Synced().Numbered(fresh) with { Buffers = ImmutableList.Create(fresh), AlternateId = null, Overlay = null }).Loaded(fresh, 0);
            return ((cleared with { Focus = Pane.Editor }).Relayout().Say("Closed " + gone.Editor.DisplayName),
                gone.Run is { } run ? Commands.CancelRun(run.Handle) : null);
        }

        var rest = all.RemoveAt(i);
        var active = i == ActiveIndex ? Math.Min(i, rest.Count - 1) : i < ActiveIndex ? ActiveIndex - 1 : ActiveIndex;
        var model = this with
        {
            Buffers = rest,
            AlternateId = AlternateId == id ? null : AlternateId,
            Overlay = null,
            AfterSave = null,
        };
        if (i == ActiveIndex)
        {
            var target = model.Adopted(rest[active]);
            model = model.Loaded(target, active);
            if (target.Info is { } info) model = model with { Explorer = model.Explorer.WithCurrent(info.Database) };
        }
        else
        {
            model = model with { ActiveIndex = active };
        }
        model = model.Relayout().Say("Closed " + gone.Editor.DisplayName);
        return (model, Commands.CloseSession(gone.Session, gone.Run?.Handle));
    }
}

/// <summary>One buffer as the tab strip and picker show it.</summary>
/// <param name="Number">Position from 1, the number Alt+digit and <c>:b</c> use.</param>
/// <param name="Name">File name, title, or <c>[Query 1]</c>.</param>
/// <param name="Dirty">Unsaved changes.</param>
/// <param name="Running">A query is running, or about to be.</param>
/// <param name="Active">The buffer in front.</param>
/// <param name="Database">The database its session is in.</param>
/// <param name="Env">The connection's environment tag.</param>
/// <param name="Transactions">Transactions open on its session.</param>
internal sealed record BufferTab(int Number, string Name, bool Dirty, bool Running, bool Active, string? Database = null,
    ConnectionEnvironment Env = ConnectionEnvironment.None, int Transactions = 0);
