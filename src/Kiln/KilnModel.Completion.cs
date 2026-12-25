using System.Collections.Immutable;
using System.Text.RegularExpressions;

using ConsoleForge.Core;

using Kiln.Completion;
using Kiln.Data.Completion;
using Kiln.Keys;

namespace Kiln;

// Completion of T-SQL while typing. Three pieces of state, none of them in the editor: the window's cache of
// schemas (one per server and database, read by a command), the list that is open, and the setting. The
// engine itself (Kiln.Data.Completion) is pure and cheap enough to run inside Update on each keystroke, so
// the list is computed here and there is no message for "the completions arrived".
internal sealed partial record KilnModel
{
    // A script that changes what the catalog holds: the cached schema is read again once it has run.
    private static readonly Regex Ddl = new(@"\b(create|alter|drop|sp_rename)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    /// <summary>The schemas read so far, by <see cref="SchemaKey"/>. One per server and database, shared by every buffer.</summary>
    public ImmutableDictionary<string, SchemaEntry> Schemas { get; init; } = ImmutableDictionary<string, SchemaEntry>.Empty;

    /// <summary>What linked servers have answered (their databases, tables, columns), by <see cref="RemoteCacheKey"/>. Cleared by "Refresh IntelliSense cache".</summary>
    public ImmutableDictionary<string, RemoteEntry> Remotes { get; init; } = ImmutableDictionary<string, RemoteEntry>.Empty;

    /// <summary>The completion list last opened; see <see cref="ActiveCompletion"/> for whether it still is.</summary>
    public CompletionState? Completion { get; init; }

    /// <summary>The key of a schema in <see cref="Schemas"/>.</summary>
    internal static string SchemaKey(string server, string database) => server + "\n" + database;

    /// <summary>The key of an answer from a linked server in <see cref="Remotes"/>: the server it was asked through, then what was asked.</summary>
    internal static string RemoteCacheKey(string server, RemoteKey key) => server + "\n" + key.Id;

    // Where the active buffer's session is, or will be: what its completions are read from.
    private string? CompletionKey => Info is { } info ? SchemaKey(ServerKey ?? info.Server, Session?.Database ?? info.Database) : null;

    /// <summary>Which server and sign-in the active buffer is on (what the schema cache and the explorer's roots are keyed by), or null before connecting.</summary>
    internal string? ServerKey => Opener?.Key ?? Info?.Server;

    /// <summary>The schema the active buffer completes from, or null while it has not been read.</summary>
    internal Data.Completion.SchemaSnapshot? CurrentSchema => CompletionKey is { } key && Schemas.TryGetValue(key, out var entry) ? entry.Snapshot : null;

    /// <summary>
    /// The completion list, when it is showing: it was made for this buffer, text and cursor, and the editor has
    /// the keys (and, with Vim, is in Insert mode). Anything else means it is closed.
    /// </summary>
    internal CompletionState? ActiveCompletion =>
        Completion is { } c && Screen == Screen.Main && c.BufferId == ActiveId && c.Version == Editor.Version
            && c.Row == Editor.Text.CursorRow && c.CursorCol == Editor.Text.CursorCol
            && Focus == Pane.Editor && Overlay is null && Find is null
            && (Editor.Vim is null || Editor.Vim.Mode == VimMode.Insert)
            ? c : null;

    // ── Reading the schema ───────────────────────────────────────────────────

    // After every message: ask for the schema of the database the active buffer is in when nobody has yet (it
    // is what makes a change of database, a new buffer or a first connection read its schema without each of
    // them having to say so), and mark one stale when a script that has just finished may have changed it.
    private Step WithSchemaLoad(Step step, string? changedKey)
    {
        var (m, cmd) = step;
        var model = (KilnModel)m;
        // A list that is no longer showing is closed for good, so closing a dialog does not bring it back.
        if (model.Completion is not null && model.ActiveCompletion is null) model = model with { Completion = null };
        if (changedKey is not null && model.Schemas.TryGetValue(changedKey, out var old))
            model = model with { Schemas = model.Schemas.SetItem(changedKey, old with { Stale = true }) };
        var (next, load) = model.SchemaRequested(force: false, announce: false);
        // What an open list is waiting for from other databases and linked servers; once each, whoever asks.
        var (asked, remote) = next.RemotesRequested();
        return ReferenceEquals(asked, m) && load is null && remote is null ? step : (asked, Cmd.Batch(cmd, load, remote));
    }

    // Reads what the open list showed "loading…" for and nobody has asked for yet. An entry that is in the cache in any state (reading,
    // read, failed) is never asked for again: a failure stays until the cache is refreshed, so a dead linked server costs one timeout.
    private (KilnModel Model, ICmd? Cmd) RemotesRequested()
    {
        var needs = (ActiveCompletion?.Needs ?? []).Concat(AssistNeeds()).ToList();
        if (needs.Count == 0 || Catalog is not { } catalog || ServerKey is not { } server) return (this, null);
        var model = this;
        var commands = new List<ICmd>();
        foreach (var key in needs)
        {
            if (key.Kind == RemoteKind.Database)
            {
                var schemaKey = SchemaKey(server, key.Database!);
                if (model.Schemas.ContainsKey(schemaKey)) continue;
                model = model with { Schemas = model.Schemas.SetItem(schemaKey, new SchemaEntry(null, Loading: true)) };
                commands.Add(CompletionCommands.LoadSchema(catalog, server, key.Database!, ActiveId, OtherDatabaseTimeoutSeconds));
            }
            else
            {
                var cacheKey = RemoteCacheKey(server, key);
                if (model.Remotes.ContainsKey(cacheKey)) continue;
                model = model with { Remotes = model.Remotes.SetItem(cacheKey, new RemoteEntry(null, Loading: true)) };
                commands.Add(CompletionCommands.LoadRemote(catalog, server, key, ActiveId));
            }
        }
        return commands.Count == 0 ? (this, null) : (model, Cmd.Batch([.. commands]));
    }

    // Another database of the server is read the way the connected one is, but while someone waits at a list: a minute is too long.
    private const int OtherDatabaseTimeoutSeconds = 30;

    private (KilnModel Model, ICmd? Cmd) SchemaRequested(bool force, bool announce)
    {
        if (Screen != Screen.Main || Catalog is not { } catalog || Info is not { } info || CompletionKey is not { } key) return (this, null);
        Schemas.TryGetValue(key, out var entry);
        if (entry is { Loading: true }) return (this, null);
        if (!force)
        {
            // A failed read is not retried by itself; with the setting off nothing is read until someone asks.
            if (entry is { Error: not null, Stale: false }) return (this, null);
            if (entry is not null && !entry.Stale) return (this, null);
            if (entry is null && !StoredSettings.Autocomplete) return (this, null);
        }
        var loading = (entry ?? new SchemaEntry(null)) with { Loading = true, Stale = false, Error = null, Announce = announce || entry is { Announce: true } };
        return (this with { Schemas = Schemas.SetItem(key, loading) }, CompletionCommands.LoadSchema(catalog, ServerKey ?? info.Server, Session?.Database ?? info.Database, ActiveId));
    }

    // The key of the schema a finished run may have changed, or null.
    private string? SchemaTouchedBy(IMsg msg)
    {
        if (msg is not RunFinishedMsg done) return null;
        var i = IndexOfRun(done.RunId);
        if (i < 0) return null;
        var buffer = AllBuffers[i];
        if (buffer.Run?.Script is not { } script || (buffer.Opener?.Key ?? buffer.Info?.Server) is not { } server || !Ddl.IsMatch(script)) return null;
        return SchemaKey(server, done.Database);
    }

    private Step OnSchemaLoaded(SchemaLoadedMsg m)
    {
        var key = SchemaKey(m.Server, m.Database);
        var announce = Schemas.TryGetValue(key, out var entry) && entry.Announce;
        var model = this with { Schemas = Schemas.SetItem(key, new SchemaEntry(m.Snapshot)) };
        if (announce && m.BufferId == ActiveId) model = model.Say("IntelliSense cache refreshed");
        // An open list was made without it, or from the old one, or was waiting for it as another database's.
        if (model.ActiveCompletion is { } open && (model.CompletionKey == key || model.Awaits(open, m.Server, new RemoteKey(RemoteKind.Database, Database: m.Database)))) model = model.Recomputed(open);
        return model;
    }

    // Whether the open list showed a row for <key> asked through <server>: it is worth computing again now that the answer is in.
    private bool Awaits(CompletionState open, string server, RemoteKey key) =>
        ServerKey == server && open.Needs is { } needs && needs.Any(n => n.Id == key.Id);

    private Step OnSchemaLoadFailed(SchemaLoadFailedMsg m)
    {
        var key = SchemaKey(m.Server, m.Database);
        var entry = (Schemas.TryGetValue(key, out var old) ? old : new SchemaEntry(null)) with { Loading = false, Error = m.Error, Stale = false };
        var model = this with { Schemas = Schemas.SetItem(key, entry) };
        // Another database asked for by a list that is open says why in the list; only the connected one is worth a notice, and only to the buffer that asked: the others never saw the attempt.
        if (model.ActiveCompletion is { } open && model.Awaits(open, m.Server, new RemoteKey(RemoteKind.Database, Database: m.Database))) return model.Recomputed(open);
        return m.BufferId == ActiveId && key == CompletionKey ? model.Say($"IntelliSense: could not read the schema of {m.Database}: {m.Error}", error: true) : model;
    }

    private Step OnRemoteLoaded(RemoteLoadedMsg m)
    {
        var model = this with { Remotes = Remotes.SetItem(RemoteCacheKey(m.Server, m.Key), new RemoteEntry(m.Value)) };
        return model.ActiveCompletion is { } open && model.Awaits(open, m.Server, m.Key) ? model.Recomputed(open) : model;
    }

    private Step OnRemoteLoadFailed(RemoteLoadFailedMsg m)
    {
        var model = this with { Remotes = Remotes.SetItem(RemoteCacheKey(m.Server, m.Key), new RemoteEntry(null, Error: m.Error)) };
        return model.ActiveCompletion is { } open && model.Awaits(open, m.Server, m.Key) ? model.Recomputed(open) : model;
    }

    private Step RefreshSchema()
    {
        if (Catalog is null || Info is null) return Say("Not connected.", error: true);
        var (model, cmd) = WithoutOtherSources().SchemaRequested(force: true, announce: true);
        return (model.Say("Reading the schema of " + (Session?.Database ?? Info.Database) + "…"), cmd);
    }

    // "Refresh IntelliSense cache" forgets what was read of the server's other databases and of its linked servers, so each is read again
    // when next wanted (the connected database is read again straight away, keeping what it has until then). A read in flight is left
    // alone, or it would be asked for twice.
    private KilnModel WithoutOtherSources()
    {
        if (ServerKey is not { } server || CompletionKey is not { } current) return this;
        var prefix = server + "\n";
        var schemas = Schemas.Where(e => e.Key.StartsWith(prefix, StringComparison.Ordinal) && e.Key != current && e.Value is not { Loading: true }).Select(e => e.Key);
        var remotes = Remotes.Where(e => e.Key.StartsWith(prefix, StringComparison.Ordinal) && e.Value is not { Loading: true }).Select(e => e.Key);
        return this with { Schemas = Schemas.RemoveRange(schemas), Remotes = Remotes.RemoveRange(remotes) };
    }

    private Step ToggleAutocomplete()
    {
        var on = !StoredSettings.Autocomplete;
        var (changed, save) = WithSetting(StoredSettings with { Autocomplete = on }, "autocomplete");
        var next = (changed with { Completion = on ? Completion : null }).Say(on ? "Autocomplete on" : "Autocomplete off");
        // Turning it on is also the moment to read the schema it needs.
        var (model, load) = on ? next.SchemaRequested(force: false, announce: false) : (next, null);
        return (model, Cmd.Batch(load, save));
    }

    // ── Opening, filtering, picking ──────────────────────────────────────────

    /// <summary>What completion offers at the cursor, as a list ready to show, or null when there is nothing.</summary>
    internal CompletionState? CompletionAtCursor()
    {
        if (Editor.Language != Kiln.Editor.EditorLanguage.Sql) return null;
        var text = Editor.FullText;
        var offset = Editor.CursorOffset;
        var result = SqlCompleter.Complete(text, offset, CurrentSchema, CompletionOptionsNow());
        if (!result.HasItems) return null;
        var row = Editor.Text.CursorRow;
        var col = Editor.Text.CursorCol;
        var start = col - (offset - result.Start);
        return new CompletionState(ActiveId, Editor.Version, row, start, start + (result.End - result.Start), col, result.Prefix, result.Items,
            CompletionState.PickFor(result.Items), result.Needs);
    }

    // Ctrl+Space: the list at the cursor whatever the setting, or a word to say why not.
    private Step Complete()
    {
        if (Focus != Pane.Editor) return this;
        if (NotAScript() is { } refused) return refused;
        // With the setting off the schema has not been read; asking for the list is the reason to.
        var known = CompletionKey is { } key && Schemas.ContainsKey(key);
        var (model, load) = known ? (this, null) : SchemaRequested(force: true, announce: false);
        var list = model.CompletionAtCursor();
        if (list is null) return (model.Say("No completions here."), load);
        var shown = model with { Completion = list };
        return (load is not null ? shown.Say("Reading the schema; keywords only until it arrives…") : shown, load);
    }

    private KilnModel Recomputed(CompletionState open)
    {
        var list = CompletionAtCursor();
        return list is null || list.StartCol != open.StartCol ? this with { Completion = null } : this with { Completion = list };
    }

    // A key the open list takes for itself: moving the pick, taking it, closing. Anything else is the editor's.
    private Step? CompletionInput(KeyMsg key)
    {
        if (ActiveCompletion is not { } open || key.Ctrl || key.Alt) return null;
        if (key.Key == ConsoleKey.Escape && !key.Shift) return this with { Completion = null };
        // A list of "loading…" and nothing else has nothing to pick: the keys are the editor's (Enter is a new line, and that closes the list).
        if (open.Choices == 0) return null;
        switch (key.Key)
        {
            // The word is already what would be put in its place: there is nothing to accept, and Enter is a new line.
            case ConsoleKey.Enter when !key.Shift && IsWritten(open):
                return null;
            case ConsoleKey.Enter or ConsoleKey.Tab when !key.Shift:
                return AcceptCompletion(open);
            case ConsoleKey.UpArrow or ConsoleKey.DownArrow when !key.Shift:
                {
                    // Wraps, as most completion lists do, over the rows that can be picked.
                    var last = open.Choices - 1;
                    var to = key.Key == ConsoleKey.UpArrow
                        ? (open.Pick.SelectedIndex == 0 ? last : open.Pick.SelectedIndex - 1)
                        : (open.Pick.SelectedIndex == last ? 0 : open.Pick.SelectedIndex + 1);
                    return this with { Completion = open with { Pick = open.Pick.MoveTo(to) } };
                }
            case ConsoleKey.PageUp or ConsoleKey.PageDown when !key.Shift:
                {
                    var paged = open.Pick.HandleKey(key);
                    return this with { Completion = open with { Pick = paged.SelectedIndex >= open.Choices ? paged.MoveTo(open.Choices - 1) : paged } };
                }
        }
        return null;
    }

    private bool IsWritten(CompletionState open)
    {
        var line = Editor.Text.Lines[open.Row];
        return open.Picked is { SnippetName: null } picked && open.EndCol <= line.Length && line[open.StartCol..open.EndCol] == picked.InsertText;
    }

    // The span goes in as one Insert, so Ctrl+Z gives back the word as it was typed.
    private Step AcceptCompletion(CompletionState open)
    {
        var item = open.Picked;
        // A snippet is expanded, not inserted: its body, indent and stops are the editor's to work out.
        if (item.SnippetName is { } snippetName && Data.Snippets.SnippetLibrary.Find(SnippetList, snippetName) is { } snippet)
            return ExpandSnippet(snippet, Editor.Text with { SelectionAnchor = (open.Row, open.StartCol), CursorRow = open.Row, CursorCol = open.EndCol }, open.Row, open.StartCol);
        var text = Editor.Text with { SelectionAnchor = (open.Row, open.StartCol), CursorRow = open.Row, CursorCol = open.EndCol };
        var (edited, cmd) = EditedWith(Editor.With(text.Insert(item.InsertText), out var changed), changed);
        var model = edited with { Completion = null };
        // A schema or a qualified name ends in its dot: what comes after it is the next thing to pick.
        if (item.InsertText.EndsWith('.') && model.CompletionAtCursor() is { } next) model = model with { Completion = next };
        return (model, cmd);
    }

    // After a key that edited the text: keep the list in step with what was typed, or open one.
    private Step TypedKey(KeyMsg key, int versionBefore, bool wasOpen, int startBefore, VimMode? vimBefore, Step step)
    {
        var (m, cmd) = step;
        var model = (KilnModel)m;
        if (model.Editor.Version == versionBefore || model.Focus != Pane.Editor || model.Overlay is not null) return step;
        if (model.Editor.Vim is not null && (vimBefore != VimMode.Insert || model.Editor.Vim.Mode != VimMode.Insert)) return step;

        var typed = key.Character is { } c && !key.Ctrl && !key.Alt && !char.IsControl(c) ? c : (char?)null;
        var wordChar = typed is { } w && (char.IsLetterOrDigit(w) || w is '_' or '@' or '#' or '$');
        // A list that is not open opens for a dot or a letter, and only when the setting lets it.
        if (!wasOpen && (!model.StoredSettings.Autocomplete || !(typed == '.' || wordChar))) return step;

        var list = model.CompletionAtCursor();
        if (list is null) return (model with { Completion = null }, cmd);
        var line = model.Editor.Text.Lines[list.Row];
        var afterDot = list.StartCol > 0 && line[list.StartCol - 1] == '.';
        var bracketed = list.StartCol < line.Length && line[list.StartCol] == '[';

        bool show;
        if (typed == '.') show = true;
        else if (wasOpen) show = list.StartCol == startBefore && (list.Prefix.Length > 0 || afterDot || bracketed);
        // An @ alone is enough: it can only be a variable, and they are few.
        else show = list.Prefix.Length >= 2 || list.Prefix == "@";
        return (model with { Completion = show ? list : null }, cmd);
    }
}
