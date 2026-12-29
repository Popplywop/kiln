using System.Collections.Immutable;

using ConsoleForge.Core;

using Kiln.Assist;
using Kiln.Completion;
using Kiln.Data.Catalog;
using Kiln.Data.Completion;
using Kiln.Editor;
using Kiln.Explorer;
using Kiln.Keys;

namespace Kiln;

// The editor assists that read the script the way completion does: go to definition and peek, expanding *, hover and signature help.
// What they know comes from the same schema cache and the same name resolution (Kiln.Data.Completion), so the only state here is
// what has to outlive a message: an assist waiting for another database's schema, the hover box, the signature help, the parameter
// defaults read from routines' text, and which definition request is the one the user is waiting for.
internal sealed partial record KilnModel
{
    /// <summary>The hover box, or null; see <see cref="ActiveHover"/> for whether it still is open.</summary>
    public HoverState? Hover { get; init; }

    /// <summary>The signature help last worked out; see <see cref="ActiveSignature"/>.</summary>
    public SignatureState? Signature { get; init; }

    /// <summary>The assist that is waiting for a schema or a linked server's answer, or null.</summary>
    public AssistPending? AssistWaiting { get; init; }

    /// <summary>
    /// What was read from routines' text to show their parameters' defaults (the catalog keeps them only for CLR routines), by
    /// <see cref="DefaultsKey"/>. An entry is there once asked for, so it is asked for once; empty when the text had none or could not be read.
    /// </summary>
    public ImmutableDictionary<string, IReadOnlyDictionary<string, string>?> RoutineDefaults { get; init; } = ImmutableDictionary<string, IReadOnlyDictionary<string, string>?>.Empty;

    /// <summary>The definition request the user is waiting for; an older reply is dropped.</summary>
    public int AssistRequestId { get; init; }

    private string? CurrentDatabase => Session?.Database ?? Info?.Database;

    private static string DefaultsKey(string server, string database, string schema, string name) => $"{server}\n{database}\n{schema}.{name}";

    private AssistOptions AssistOptionsNow() => new()
    {
        Remote = ServerKey is { } server ? new RemoteView(server, Schemas, Remotes) : null,
        Defaults = routine => ServerKey is { } server && CurrentDatabase is { } current
            && RoutineDefaults.TryGetValue(DefaultsKey(server, routine.Database ?? current, routine.Schema, routine.Name), out var defaults) ? defaults : null,
        DefinitionKey = () => Press(KeyCommands.GoToDefinition),
    };

    // ── Messages ─────────────────────────────────────────────────────────────

    private Step? UpdateAssist(IMsg msg) => msg switch
    {
        GoToDefinitionMsg => RunAssist(AssistAction.Define),
        PeekDefinitionMsg => RunAssist(AssistAction.Peek),
        ExpandStarMsg => RunAssist(AssistAction.Expand),
        HoverMsg => RunAssist(AssistAction.Hover),
        ExplorerModifyMsg => ExplorerModify(),
        DefinitionReadMsg read => OnDefinitionRead(read),
        DefinitionFailedMsg failed => OnDefinitionFailed(failed),
        DefaultsReadMsg defaults => OnDefaultsRead(defaults),
        _ => (Step?)null,
    };

    // ── Running an assist at the cursor ──────────────────────────────────────

    private Step RunAssist(AssistAction action, bool retry = false)
    {
        if (NotAScript() is { } refused) return refused;
        if (Catalog is null || Info is null) return Say("Not connected.", error: true);
        var model = this with { AssistWaiting = null };
        var text = Editor.FullText;
        var offset = Editor.CursorOffset;
        var options = AssistOptionsNow();
        if (action == AssistAction.Expand) return model.ExpandHere(text, offset, options, retry);

        var found = SqlInspector.Resolve(text, offset, CurrentSchema, options);
        if (found.Status is RemoteStatus.Loading or RemoteStatus.Missing)
            return model.Waiting(action, found.Needs, retry ? null : "Reading what that name refers to…");
        if (found.Status == RemoteStatus.Failed) return model.Say(found.Error ?? "Could not read what that name refers to.", error: true);
        if (found.Target is not { } target) return model.Say(found.Message ?? "No name to look up here.");
        return model.Assisted(action, target);
    }

    private Step Assisted(AssistAction action, NameTarget target) => action switch
    {
        AssistAction.Hover => ShowHover(target),
        AssistAction.References => References(target),
        _ => Definition(target, action == AssistAction.Peek ? DefinitionMode.Peek : DefinitionMode.Open),
    };

    // Remembers what is wanted and where; the answer arriving (any cache changing) tries again, and the cursor moving or an edit forgets it.
    private Step Waiting(AssistAction action, IReadOnlyList<RemoteKey> needs, string? notice)
    {
        var pending = new AssistPending(action, ActiveId, Editor.Version, Editor.Text.CursorRow, Editor.Text.CursorCol, Schemas, Remotes, needs);
        var model = this with { AssistWaiting = pending };
        return notice is null ? model : model.Say(notice);
    }

    private bool PendingCurrent(AssistPending p) =>
        p.BufferId == ActiveId && p.Version == Editor.Version && p.Row == Editor.Text.CursorRow && p.Col == Editor.Text.CursorCol && Overlay is null && Focus == Pane.Editor;

    // ── Go to definition and peek ────────────────────────────────────────────

    private Step Definition(NameTarget target, DefinitionMode mode)
    {
        if (target.Kind == TargetKind.Linked)
            return Say($"{target.Text} is on a linked server; definitions of linked servers' objects are not supported.");
        if (target.Kind == TargetKind.Alias)
            return Say($"{target.Text} is made by the query itself (a CTE, derived table or temp table): there is no definition to open.");

        string? schema;
        string name;
        if (target.Kind == TargetKind.Column)
        {
            // A column's definition is its table's.
            if (target.Object is not { } owner) return Say($"{target.Text} is a column of something the query makes up: there is no definition to open.");
            (schema, name) = (owner.Schema, owner.Name);
        }
        else
        {
            schema = target.Schema ?? target.Routine?.Schema ?? target.Object?.Schema;
            name = target.Name;
        }
        if (name.Length == 0) return Say("No name to look up here.");
        return RequestDefinition(target.Database ?? CurrentDatabase, schema, name, ServerKey, ActiveId, mode, target.Kind == TargetKind.Column ? (schema is { Length: > 0 } ? schema + "." + name : name) : target.Text);
    }

    private Step RequestDefinition(string? database, string? schema, string name, string? serverKey, int bufferId, DefinitionMode mode, string title)
    {
        if (CatalogFor(serverKey) is not { } catalog || database is null) return Say("Not connected.", error: true);
        return RequestDefinition(ct => catalog.FindDefinitionAsync(database, schema, name, ct), serverKey, bufferId, mode, title);
    }

    private Step RequestDefinition(Func<CancellationToken, Task<ObjectDefinition>> read, string? serverKey, int bufferId, DefinitionMode mode, string title, DefinitionPlace? place = null)
    {
        var id = AssistRequestId + 1;
        var model = this with { AssistRequestId = id };
        var cmd = Cmd.Run(async ct =>
        {
            try
            {
                var definition = await read(ct).ConfigureAwait(false);
                // Coloured here, off the loop: a procedure can be thousands of lines.
                var lines = mode == DefinitionMode.Peek ? Highlighting.Compute(definition.Text.Replace("\t", "    ").ReplaceLineEndings("\n")) : null;
                return (IMsg)new DefinitionReadMsg(id, mode, serverKey, bufferId, definition, lines) { Place = place };
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                return new DefinitionFailedMsg(id, mode, e.Message);
            }
        });
        return mode == DefinitionMode.Peek
            ? (model with { Overlay = new PeekOverlay(id, title, serverKey, bufferId) }, cmd)
            : (model.Say($"Reading {title}…"), cmd);
    }

    private Step OnDefinitionRead(DefinitionReadMsg read)
    {
        if (read.RequestId != AssistRequestId) return this;
        if (read.Mode == DefinitionMode.Open) return OpenDefinition(read.Definition, read.ServerKey, read.BufferId, read.Place);
        if (Overlay is not PeekOverlay peek || peek.RequestId != read.RequestId) return this;
        var lines = read.Lines ?? [];
        return this with { Overlay = peek with { Definition = read.Definition, Lines = lines, Scroll = new ListState(lines.Count, 0, 0, PeekOverlay.Rows) } };
    }

    private Step OnDefinitionFailed(DefinitionFailedMsg failed)
    {
        if (failed.RequestId != AssistRequestId) return this;
        if (failed.Mode == DefinitionMode.Peek)
            return Overlay is PeekOverlay peek && peek.RequestId == failed.RequestId ? this with { Overlay = peek with { Error = failed.Error } } : this;
        return Say("Could not read the definition: " + failed.Error, error: true);
    }

    // A new buffer on the server of the one that asked and in the object's own database, titled with the object's name. Never the
    // buffer in front: a definition is something to read and change, not to append to the query being written.
    private Step OpenDefinition(ObjectDefinition definition, string? serverKey, int bufferId, DefinitionPlace? place = null)
    {
        var source = AllBuffers.FirstOrDefault(b => b.Id == bufferId) is { Opener: not null } asked ? asked : BufferOn(serverKey);
        if (source is not { Opener: { } opener }) return Say("Not connected to that server.", error: true);
        var title = definition.Schema.Length > 0 ? $"{definition.Schema}.{definition.Name}" : definition.Name;
        var (created, cmd) = NewBuffer(text: definition.Text, notice: $"Opened {definition.Description} {title} (CREATE OR ALTER)", title: title);
        var model = place is null ? (KilnModel)created : ((KilnModel)created).AtPlace(place);
        return (model with
        {
            Opener = opener,
            Catalog = source.Catalog,
            Session = null,
            Info = new SessionInfo(source.Info?.Server ?? opener.Server, definition.Database, 0),
        }, cmd);
    }

    // The explorer's "modify": the same read as F12, for the object under the explorer's cursor.
    private Step ExplorerModify()
    {
        if (Explorer.Selected is not { IsObject: true, Name: not null } node || (node.Database is null && node.Kind != ExplorerKind.Trigger))
            return Say("Select a view, procedure, function or trigger in the explorer first.");
        var source = BufferOn(node.ServerKey);
        if (node.Kind == ExplorerKind.Trigger)
        {
            // By id: a trigger of a database or the server cannot be found by schema and name as the others are.
            if (CatalogFor(node.ServerKey) is not { } catalog) return Say("Not connected.", error: true);
            return RequestDefinition(ct => catalog.TriggerDefinitionAsync(node.Database, node.ObjectId, ct), node.ServerKey, source?.Id ?? 0, DefinitionMode.Open, node.Label);
        }
        return RequestDefinition(node.Database, node.Schema, node.Name, node.ServerKey, source?.Id ?? 0, DefinitionMode.Open, node.Label);
    }

    /// <summary><paramref name="action"/> for the object called <paramref name="name"/> as the user typed it (Vim's <c>:def</c>, <c>:peek</c> and <c>:refs</c>), found as completion would find it.</summary>
    private Step AssistNamed(string name, AssistAction action)
    {
        var typed = name.Trim();
        if (typed.Length == 0) return RunAssist(action);
        if (Catalog is null || Info is null) return Say("Not connected.", error: true);
        var found = SqlInspector.Resolve(typed, typed.Length, CurrentSchema, AssistOptionsNow());
        if (found.Status != RemoteStatus.Ready) return Say(found.Error ?? "That name reaches another database that is still being read; try again in a moment.", found.Error is not null);
        return found.Target is { } target ? Assisted(action, action == AssistAction.References ? AsColumn(target) : target) : Say(found.Message ?? $"Nothing called {typed}.");
    }

    // ── The peek box ─────────────────────────────────────────────────────────

    private Step? UpdateAssistOverlay(IMsg msg)
    {
        if (Overlay is not PeekOverlay peek) return null;
        if (msg is not KeyMsg key) return this;
        if (key.Key == ConsoleKey.Escape) return this with { Overlay = null };
        if (key.Key == ConsoleKey.Enter && !key.Shift && !key.Alt)
            return peek.Definition is { } definition ? (this with { Overlay = null }).OpenDefinition(definition, peek.ServerKey, peek.BufferId) : this;
        return peek.Scroll is { } scroll && !key.Alt ? this with { Overlay = peek with { Scroll = scroll.HandleKey(key) } } : this;
    }

    // ── Expanding * ──────────────────────────────────────────────────────────

    private Step ExpandHere(string text, int offset, AssistOptions options, bool retry)
    {
        var result = SqlInspector.ExpandStar(text, offset, CurrentSchema, options);
        switch (result.Outcome)
        {
            case ExpandOutcome.Expanded:
                {
                    var (startRow, startCol) = PositionOf(result.Start);
                    var (endRow, endCol) = PositionOf(result.End);
                    // One Insert over a selection, so Ctrl+Z gives the * back. The cursor goes first: an anchor equal to the cursor is no selection.
                    var area = Editor.Text with { CursorRow = endRow, CursorCol = endCol, SelectionAnchor = (startRow, startCol) };
                    var (edited, cmd) = EditedWith(Editor.With(area.Insert(result.Text), out var changed), changed);
                    var count = result.Columns;
                    return ((edited with { Completion = null }).Say($"Expanded to {count} {(count == 1 ? "column" : "columns")}"), cmd);
                }
            case ExpandOutcome.Loading or ExpandOutcome.Unknown when result.NeedsSchema || result.Needs.Count > 0:
                {
                    var known = CompletionKey is { } key && Schemas.TryGetValue(key, out var entry) && (entry.Snapshot is not null || entry.Loading || entry.Error is not null);
                    if (CompletionKey is { } failedKey && Schemas.TryGetValue(failedKey, out var failed) && failed is { Snapshot: null, Error: { } why })
                        return Say($"Could not read the schema: {why}", error: true);
                    var (asked, load) = known ? (this, null) : SchemaRequested(force: true, announce: false);
                    var (waiting, cmd) = asked.Waiting(AssistAction.Expand, result.Needs, retry ? null : "Loading columns…");
                    return (waiting, Cmd.Batch(cmd, load));
                }
            default:
                return Say(result.Message ?? "Nothing to expand here.", result.Outcome == ExpandOutcome.Failed);
        }
    }

    // ── Hover ────────────────────────────────────────────────────────────────

    private Step ShowHover(NameTarget target)
    {
        var (row, col) = (Editor.Text.CursorRow, Editor.Text.CursorCol);
        var model = this with { Hover = new HoverState(ActiveId, Editor.Version, row, col, target) };
        var info = SqlInspector.Hover(target, AssistOptionsNow());
        var (asked, cmd) = model.DefaultsRequested(info.WantsDefaults);
        return (asked, cmd);
    }

    /// <summary>The hover box, when it still is open: it was made for this buffer, text and cursor, with nothing in front of the editor.</summary>
    internal HoverState? ActiveHover =>
        Hover is { } h && Screen == Screen.Main && h.BufferId == ActiveId && h.Version == Editor.Version
            && h.Row == Editor.Text.CursorRow && h.Col == Editor.Text.CursorCol && Overlay is null && Focus == Pane.Editor ? h : null;

    /// <summary>What the hover box says now (it reads the defaults cache, so it fills in when they arrive).</summary>
    internal HoverInfo? HoverText => ActiveHover is { } h ? SqlInspector.Hover(h.Target, AssistOptionsNow()) : null;

    // ── Parameter defaults ───────────────────────────────────────────────────

    // Asks once for the text of a routine to read the defaults from; a routine already asked for is not asked again.
    private (KilnModel Model, ICmd? Cmd) DefaultsRequested(RoutineRef? routine)
    {
        if (routine is null || Catalog is not { } catalog || ServerKey is not { } server || CurrentDatabase is not { } current) return (this, null);
        var database = routine.Database ?? current;
        var key = DefaultsKey(server, database, routine.Schema, routine.Name);
        if (RoutineDefaults.ContainsKey(key)) return (this, null);
        var bufferId = ActiveId;
        var cmd = Cmd.Run(async ct =>
        {
            try
            {
                var defaults = await catalog.ReadParameterDefaultsAsync(database, routine.Schema, routine.Name, ct).ConfigureAwait(false);
                return new DefaultsReadMsg(server, database, routine, defaults, bufferId);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                return new DefaultsReadMsg(server, database, routine, null, bufferId);
            }
        });
        return (this with { RoutineDefaults = RoutineDefaults.SetItem(key, null) }, cmd);
    }

    private Step OnDefaultsRead(DefaultsReadMsg read)
    {
        var key = DefaultsKey(read.Server, read.Database, read.Routine.Schema, read.Routine.Name);
        return this with { RoutineDefaults = RoutineDefaults.SetItem(key, read.Defaults ?? new Dictionary<string, string>()) };
    }

    // ── Signature help ───────────────────────────────────────────────────────

    // Typing is where it helps: the setting that lets the list open by itself governs it, and it needs the schema to know the routine.
    private bool SignatureWanted =>
        Screen == Screen.Main && StoredSettings.Autocomplete && Editor.Language == EditorLanguage.Sql && CurrentSchema is not null && Focus == Pane.Editor && Overlay is null && Find is null
        && (Editor.Vim is null || Editor.Vim.Mode == VimMode.Insert);

    /// <summary>
    /// The signature help to show: the one computed for this buffer, text and cursor, not closed with Esc, and with no completion list
    /// open (the list takes precedence; the help is back when it closes).
    /// </summary>
    internal SignatureState? ActiveSignature =>
        Signature is { Help: not null, Dismissed: false } s && SignatureWanted && s.BufferId == ActiveId && s.Version == Editor.Version
            && s.Row == Editor.Text.CursorRow && s.Col == Editor.Text.CursorCol && ActiveCompletion is null ? s : null;

    private (KilnModel Model, ICmd? Cmd) SignatureRefreshed()
    {
        if (!SignatureWanted) return (Signature is null ? this : this with { Signature = null }, null);
        var row = Editor.Text.CursorRow;
        var col = Editor.Text.CursorCol;
        var previous = Signature;
        if (previous is { } s && s.BufferId == ActiveId && s.Version == Editor.Version && s.Row == row && s.Col == col
            && ReferenceEquals(s.Schemas, Schemas) && ReferenceEquals(s.Remotes, Remotes) && ReferenceEquals(s.Defaults, RoutineDefaults))
            return (this, null);

        var result = SqlInspector.Signature(Editor.FullText, Editor.CursorOffset, CurrentSchema, AssistOptionsNow());
        var help = result.Help;
        // Esc closes it for this call only: while the cursor stays in the same call it stays closed.
        var dismissed = previous is { Dismissed: true, Help: { } old } && previous.BufferId == ActiveId && help is not null && old.CalleeStart == help.CalleeStart;
        var (calleeRow, calleeCol) = help is null ? (row, col) : PositionOf(help.CalleeStart);
        var state = new SignatureState(ActiveId, Editor.Version, row, col, help, calleeRow, calleeCol, dismissed, result.Needs, Schemas, Remotes, RoutineDefaults);
        var (model, cmd) = (this with { Signature = state }).DefaultsRequested(help?.Routine);
        // The defaults map is part of what the state was made from; the request just changed it.
        return (model with { Signature = state with { Defaults = model.RoutineDefaults } }, cmd);
    }

    // ── After every message ──────────────────────────────────────────────────

    // Forgets what no longer holds, tries a waiting assist again when what it waited for may have arrived, and keeps the signature help
    // in step with the cursor. Runs before the schema wrapper so that what these still need is asked for in the same turn.
    private Step WithAssist(Step step)
    {
        var (m, cmd) = step;
        var model = (KilnModel)m;
        if (model.Screen != Screen.Main) return step;
        var commands = new List<ICmd?> { cmd };

        if (model.Hover is not null && model.ActiveHover is null) model = model with { Hover = null };
        if (model.AssistWaiting is { } pending)
        {
            if (!model.PendingCurrent(pending)) model = model with { AssistWaiting = null };
            else if (!ReferenceEquals(pending.Schemas, model.Schemas) || !ReferenceEquals(pending.Remotes, model.Remotes))
            {
                var (again, retry) = model.RunAssist(pending.Action, retry: true);
                model = (KilnModel)again;
                commands.Add(retry);
            }
        }
        var (signed, defaults) = model.SignatureRefreshed();
        commands.Add(defaults);
        return ReferenceEquals(signed, m) && commands.All(c => c is null) ? step : (signed, Cmd.Batch([.. commands]));
    }

    // What an open assist is waiting for from other databases and linked servers, for the schema wrapper to ask for.
    private IEnumerable<RemoteKey> AssistNeeds()
    {
        if (AssistWaiting is { } pending && PendingCurrent(pending)) foreach (var key in pending.Needs) yield return key;
        if (ActiveSignature is { } sig) foreach (var key in sig.Needs) yield return key;
    }
}
