using ConsoleForge.Core;

using Kiln.Explorer;
using Kiln.Keys;

namespace Kiln;

internal sealed partial record KilnModel
{
    /// <summary>Windows this wide or wider show the explorer until the user says otherwise.</summary>
    public const int AutoShowWidth = 100;

    /// <summary>Columns the editor and results always keep: the explorer never takes them.</summary>
    public const int MinMainWidth = 40;

    /// <summary>Reads the server's catalog for the explorer, once connected.</summary>
    public Data.Catalog.CatalogClient? Catalog { get; init; }

    /// <summary>The object explorer's tree, filter and cursor.</summary>
    public ExplorerState Explorer { get; init; } = new();

    /// <summary>Whether the window has room for the explorer beside a usable editor: boxed panes, and the minimum widths.</summary>
    public bool CanShowExplorer => Screen == Screen.Main && Boxed && Width >= Settings.ExplorerSettings.MinWidth + MinMainWidth;

    /// <summary>Whether the explorer is on screen: chosen by the user, or by default in a wide enough window.</summary>
    public bool ExplorerShown => CanShowExplorer && (StoredSettings.Explorer.Visible ?? Width >= AutoShowWidth);

    /// <summary>The explorer's width in columns, border included, fitted to the window.</summary>
    public int ExplorerWidth => Math.Clamp(StoredSettings.Explorer.Width, Settings.ExplorerSettings.MinWidth, Math.Max(Settings.ExplorerSettings.MinWidth, Width - MinMainWidth));

    // ── Showing, sizing, focus ───────────────────────────────────────────────

    private Step ToggleExplorer()
    {
        if (!CanShowExplorer && !ExplorerShown)
            return Say($"The window is too small for the explorer (it needs {Settings.ExplorerSettings.MinWidth + MinMainWidth} columns).");

        var show = !ExplorerShown;
        var (changed, save) = WithSetting(StoredSettings with { Explorer = StoredSettings.Explorer with { Visible = show } }, "explorer", "visible");
        var next = changed with { Focus = show ? Pane.Explorer : Focus == Pane.Explorer ? Pane.Editor : Focus };
        var (model, started) = next.StartedExplorer();
        return (model, Cmd.Batch(started, save));
    }

    private Step ResizeExplorer(int columns)
    {
        var width = Math.Clamp(ExplorerWidth + columns, Settings.ExplorerSettings.MinWidth, Math.Max(Settings.ExplorerSettings.MinWidth, Width - MinMainWidth));
        if (width == ExplorerWidth) return this;
        return WithSetting(StoredSettings with { Explorer = StoredSettings.Explorer with { Width = width } }, "explorer", "width");
    }

    /// <summary>
    /// Builds the tree and asks for the databases the first time the explorer is on screen with a server
    /// to ask; the explorer costs nothing until it is looked at.
    /// </summary>
    internal (KilnModel Model, ICmd? Cmd) StartedExplorer()
    {
        if (!ExplorerShown || Explorer.Started || Catalog is null || Info is not { } info) return (this, null);
        var (state, loads) = ExplorerState.Start(ServersInUse(), ServerKey, Session?.Database ?? info.Database);
        return (this with { Explorer = state }, LoadCmds(loads));
    }

    // ── One root for each server the buffers are on ──────────────────────────

    /// <summary>
    /// The servers some buffer is on, in the order they were first used: their key and the name the explorer
    /// shows. Two sign-ins to one host are told apart by the user (<c>host (sa)</c>).
    /// </summary>
    internal IReadOnlyList<(string Key, string Label)> ServersInUse()
    {
        var found = new List<(string Key, string Host, string User)>();
        foreach (var b in AllBuffers)
        {
            var key = b.Opener?.Key ?? b.Info?.Server;
            if (key is null || found.Any(f => f.Key == key)) continue;
            found.Add((key, b.Opener?.Server ?? b.Info!.Server, b.Opener is { } o ? User(o) : ""));
        }
        return [.. found.Select(f => (f.Key, found.Count(g => string.Equals(g.Host, f.Host, StringComparison.OrdinalIgnoreCase)) > 1 ? $"{f.Host} ({f.User})" : f.Host))];
    }

    private static string User(Connection.SessionOpener opener) => opener.Target.UserName is { Length: > 0 } user ? user : "integrated";

    /// <summary>The catalog client of a buffer on <paramref name="serverKey"/>, or null when none is.</summary>
    internal Data.Catalog.CatalogClient? CatalogFor(string? serverKey) =>
        serverKey is null ? Catalog : AllBuffers.FirstOrDefault(b => (b.Opener?.Key ?? b.Info?.Server) == serverKey && b.Catalog is not null)?.Catalog;

    /// <summary>The buffer that holds the connection to <paramref name="serverKey"/>, the active one first.</summary>
    internal Buffers.ScriptBuffer? BufferOn(string? serverKey) =>
        serverKey is null ? null : AllBuffers.OrderByDescending(b => b.Id == ActiveId).FirstOrDefault(b => (b.Opener?.Key ?? b.Info?.Server) == serverKey);

    private ICmd? LoadCmds(IReadOnlyList<ExplorerNodeInfo> loads)
    {
        var cmds = loads.Select(node => CatalogFor(node.ServerKey) is { } catalog ? Commands.LoadExplorer(catalog, node) : null).Where(c => c is not null).ToList();
        return cmds.Count == 0 ? null : Cmd.Batch([.. cmds!]);
    }

    private Step Stepped(ExplorerStep step) =>
        (this with { Explorer = step.State }, LoadCmds(step.Loads));

    // After every message: the explorer has a root for each server the buffers are on and marks the active
    // buffer's. Opening, closing or repointing a buffer changes that, and none of them has to say so.
    private Step WithExplorerRoots(Step step)
    {
        var (m, cmd) = step;
        var model = (KilnModel)m;
        if (!model.Explorer.Started || model.Screen != Screen.Main) return step;

        var servers = model.ServersInUse();
        var next = model;
        ICmd? loads = null;
        if (!model.Explorer.Servers.SequenceEqual(servers))
        {
            var reconciled = model.Explorer.Reconciled(servers);
            next = model with { Explorer = reconciled.State };
            loads = next.LoadCmds(reconciled.Loads);
        }
        if (next.ServerKey is { } key && (next.Explorer.CurrentServer != key || !string.Equals(next.Explorer.Current, next.Info?.Database, StringComparison.OrdinalIgnoreCase)))
            next = next with { Explorer = next.Explorer.WithCurrent(key, next.Info?.Database) };
        return ReferenceEquals(next, model) ? step : (next, Cmd.Batch(cmd, loads));
    }

    /// <summary>The editor or the results, whichever had the focus last: where the way right from the explorer leads.</summary>
    internal Pane LastPane { get; init; } = Pane.Editor;

    // Noted before every message rather than by whatever moves the focus, which is done in many places.
    private KilnModel WithLastPane() => Focus == Pane.Explorer || Focus == LastPane ? this : this with { LastPane = Focus };

    // The explorer is over the whole height at the left, the editor above the results at its right.
    private Step MoveFocus(Direction direction) => (direction, Focus) switch
    {
        (Direction.Left, Pane.Editor or Pane.Results) => ExplorerShown ? Focused(Pane.Explorer) : ToggleExplorer(),
        (Direction.Right, Pane.Explorer) => Focused(LastPane),
        (Direction.Up, Pane.Results) => Focused(Pane.Editor),
        (Direction.Down, Pane.Editor) => Focused(Pane.Results),
        _ => this,
    };

    // A pane that maximizing the other hides has to be on screen first. The explorer is beside a maximized pane, not under it.
    private KilnModel Focused(Pane pane) =>
        (this with { Focus = pane, Maximized = pane == Pane.Explorer || Maximized == pane ? Maximized : null }).Relayout();

    private Step CycleFocus()
    {
        var panes = ExplorerShown ? new[] { Pane.Explorer, Pane.Editor, Pane.Results } : [Pane.Editor, Pane.Results];
        var at = Array.IndexOf(panes, Focus);
        // Focusing a pane that is hidden by the other's maximizing would show nothing, so it restores the split.
        return (this with { Focus = panes[(at + 1) % panes.Length], Maximized = null }).Relayout();
    }

    // ── Keys ─────────────────────────────────────────────────────────────────

    private Step ExplorerKey(KeyMsg key)
    {
        return Stepped(Explorer.HandleKey(key));
    }

    /// <summary>The filter line has the keyboard: what it takes, or null to let the key through to Kiln's own keys.</summary>
    private Step? ExplorerFilterInput(IMsg msg)
    {
        if (msg is PasteMsg paste) return this with { Explorer = Explorer.FilterPaste(paste.Text) };
        if (msg is KeyMsg key && !IsGiven(key) && Explorer.FilterKey(key, words: Editor.Vim is not null) is { } step) return Stepped(step);
        return null;
    }

    // ── Actions on the selected node ─────────────────────────────────────────

    // A node of another server than the active buffer's: what it asks for happens in a buffer on its own
    // server (a new one), since the active buffer's session cannot see its objects.
    private bool OnThisServer(ExplorerNodeInfo node) => node.ServerKey is null || node.ServerKey == ServerKey;

    private Step ExplorerSelect(bool run)
    {
        // A statement does not belong at the end of a JSON file: it gets a buffer of its own.
        bool Here(ExplorerNodeInfo node) => OnThisServer(node) && Editor.Language == Kiln.Editor.EditorLanguage.Sql;
        if (Explorer.Selected is not { } node || ExplorerText.SelectTop(node, Here(node) ? Info?.Database : node.Database) is not { } sql)
            return Say("Select a table or view in the explorer first.");
        return Here(node) ? PutInEditor(sql, run) : NewQueryOn(node, sql, run, "New query on " + ServerLabel(node));
    }

    private Step ExplorerScript()
    {
        if (Explorer.Selected is not { IsObject: true } node) return Say("Select a table, view, procedure, function or trigger in the explorer first.");
        if (CatalogFor(node.ServerKey) is not { } catalog) return Say("Not connected.", error: true);
        return (Say($"Reading {node.Label}…"), Commands.ReadDefinition(catalog, node));
    }

    private Step ExplorerInsertName()
    {
        if (Explorer.Selected is not { } node || ExplorerText.Name(node, Info?.Database) is not { } name)
            return Say("Select a database, object, column or parameter in the explorer first.");
        if (!OnThisServer(node)) return Say($"That is on {ServerLabel(node)}, not this buffer's server ({Press(KeyCommands.ExplorerNewQuery)} opens a query there).", error: true);
        var (model, cmd) = EditedWith(Editor.Insert(name, out var changed), changed);
        return (model with { Focus = Pane.Editor, Maximized = model.Maximized == Pane.Results ? null : model.Maximized }, cmd);
    }

    private Step ExplorerUse()
    {
        if (Explorer.Selected is { LinkedServer: { } linked }) return Say($"That is on the linked server {linked}: USE only reaches databases of the server itself.", error: true);
        if (Explorer.Selected?.Database is not { } database) return Say("Select a database, or something inside one, first.");
        if (!OnThisServer(Explorer.Selected)) return Say($"That is on {ServerLabel(Explorer.Selected)}, not this buffer's server ({Press(KeyCommands.ExplorerNewQuery)} opens a query there).", error: true);
        if (Run is not null) return Say("A query is running; cancel it or wait before changing database.", error: true);
        // A buffer that has not connected yet opens in the database it is set to.
        if (Session is null && Opener is not null && Info is { } pending)
            return (this with { Info = pending with { Database = database }, Explorer = Explorer.WithCurrent(database) }).Say($"Using {database}");
        if (Session is not { } session) return Say("Not connected.", error: true);
        return (Say($"Using {database}…"), Commands.UseDatabase(session, database, ActiveId));
    }

    /// <summary>A new, empty buffer connected to the selected node's server and database (the server's default for a server or the Databases folder).</summary>
    private Step ExplorerNewQuery() =>
        Explorer.Selected is { } node ? NewQueryOn(node, "", false, "New query on " + ServerLabel(node)) : Say("Select something in the explorer first.");

    private string ServerLabel(ExplorerNodeInfo node) =>
        Explorer.Servers.FirstOrDefault(s => s.Key == node.ServerKey).Label ?? "another server";

    /// <summary>
    /// A new buffer, with <paramref name="text"/>, on <paramref name="node"/>'s server and database. It connects when it first
    /// runs, with the credential some buffer on that server already holds; with <paramref name="run"/> that is at once.
    /// </summary>
    private Step NewQueryOn(ExplorerNodeInfo node, string text, bool run, string notice)
    {
        if (BufferOn(node.ServerKey) is not { Opener: { } opener } source) return Say("Not connected to that server.", error: true);
        var (created, cmd) = NewBuffer(text: text, notice: notice);
        var database = node.Database ?? source.Info?.Database ?? "master";
        var model = (KilnModel)created with
        {
            Opener = opener,
            Catalog = source.Catalog,
            Session = null,
            Info = new SessionInfo(source.Info?.Server ?? opener.Server, database, 0),
        };
        if (!run) return (model, cmd);

        var last = model.Editor.Text.Lines.Count;
        var (running, runCmd) = model.StartRun(text, last - text.Count(c => c == '\n'), last);
        return (running, Cmd.Batch(cmd, runCmd));
    }

    private Step ExplorerRefresh()
    {
        if (Explorer.Selected is not { } node) return this;
        return Stepped(Explorer.Refresh(node.Id));
    }

    /// <summary>
    /// <paramref name="text"/> into the editor as a statement of its own: in place of an empty buffer,
    /// otherwise after what is there with a blank line between, the cursor at its end. With
    /// <paramref name="run"/> that statement then runs, and nothing else in the script.
    /// </summary>
    private Step PutInEditor(string text, bool run)
    {
        var full = Editor.FullText;
        var t = Editor.Text;
        if (string.IsNullOrWhiteSpace(full))
        {
            t = t.SelectAll().Insert(text);
        }
        else
        {
            var trailing = full.Length - full.TrimEnd('\n').Length;
            var last = t.Lines.Count - 1;
            t = (t with { CursorRow = last, CursorCol = t.Lines[last].Length, SelectionAnchor = null }).Insert(new string('\n', Math.Max(0, 2 - trailing)) + text);
        }

        var (edited, cmd) = EditedWith(Editor.With(t, out var changed), changed);
        // The editor has to be on screen for the user to see it land.
        var model = edited with { Focus = Pane.Editor, Maximized = edited.Maximized == Pane.Results ? null : edited.Maximized };
        model = model.Relayout();
        if (!run) return (model, cmd);

        var lastLine = model.Editor.Text.Lines.Count;
        var (running, runCmd) = model.StartRun(text, lastLine - text.Count(c => c == '\n'), lastLine);
        return (running, Cmd.Batch(cmd, runCmd));
    }

    // ── Messages from the server ─────────────────────────────────────────────

    private Step OnScriptReady(ScriptReadyMsg ready)
    {
        // A definition from another server opens a buffer there, in the object's own database (no USE needed).
        if (!OnThisServer(ready.Node))
            return NewQueryOn(ready.Node, ExplorerText.CreateScript(ready.Node, ready.Definition, ready.Node.Database), false, $"Scripted {ready.Node.Label}");

        var script = ExplorerText.CreateScript(ready.Node, ready.Definition, Info?.Database);
        // A definition is something to read and change, not something to append to the query being written,
        // so it gets a buffer of its own; an untouched empty one is the exception, it is already that.
        if (!Capture().IsUntouched) return NewBuffer(text: script, notice: $"Scripted {ready.Node.Label}");

        var (model, cmd) = PutInEditor(script, run: false);
        return (((KilnModel)model).Say($"Scripted {ready.Node.Label}"), cmd);
    }

    private Step OnDatabaseChanged(string database) =>
        (this with
        {
            Info = Info is null ? null : Info with { Database = database },
            Explorer = Explorer.WithCurrent(database),
        }).Say($"Using {database}");
}
