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
        var settings = StoredSettings with { Explorer = StoredSettings.Explorer with { Visible = show } };
        var next = this with { StoredSettings = settings, Focus = show ? Pane.Explorer : Focus == Pane.Explorer ? Pane.Editor : Focus };
        var (model, started) = next.StartedExplorer();
        return (model, Cmd.Batch(started, Commands.SaveSettings(SettingsPath, settings)));
    }

    private Step ResizeExplorer(int columns)
    {
        var width = Math.Clamp(ExplorerWidth + columns, Settings.ExplorerSettings.MinWidth, Math.Max(Settings.ExplorerSettings.MinWidth, Width - MinMainWidth));
        if (width == ExplorerWidth) return this;
        var settings = StoredSettings with { Explorer = StoredSettings.Explorer with { Width = width } };
        return (this with { StoredSettings = settings }, Commands.SaveSettings(SettingsPath, settings));
    }

    /// <summary>
    /// Builds the tree and asks for the databases the first time the explorer is on screen with a server
    /// to ask; the explorer costs nothing until it is looked at.
    /// </summary>
    internal (KilnModel Model, ICmd? Cmd) StartedExplorer()
    {
        if (!ExplorerShown || Explorer.Started || Catalog is not { } catalog || Info is not { } info) return (this, null);
        var (state, loads) = ExplorerState.Start(info.Server, Session?.Database ?? info.Database);
        return (this with { Explorer = state }, LoadCmds(catalog, loads));
    }

    private static ICmd? LoadCmds(Data.Catalog.CatalogClient catalog, IReadOnlyList<ExplorerNodeInfo> loads) =>
        loads.Count == 0 ? null : Cmd.Batch([.. loads.Select(node => Commands.LoadExplorer(catalog, node))]);

    private Step Stepped(ExplorerStep step) =>
        (this with { Explorer = step.State }, Catalog is { } catalog ? LoadCmds(catalog, step.Loads) : null);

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
        if (key.Key == ConsoleKey.Escape && Explorer.FilterText.Length > 0) return this with { Explorer = Explorer.ClearFilter() };
        return Stepped(Explorer.HandleKey(key));
    }

    /// <summary>The filter line has the keyboard: what it takes, or null to let the key through to Kiln's own keys.</summary>
    private Step? ExplorerFilterInput(IMsg msg)
    {
        if (msg is PasteMsg paste) return this with { Explorer = Explorer.FilterPaste(paste.Text) };
        if (msg is KeyMsg key && Explorer.FilterKey(key) is { } step) return Stepped(step);
        return null;
    }

    // ── Actions on the selected node ─────────────────────────────────────────

    private Step ExplorerSelect(bool run)
    {
        if (Explorer.Selected is not { } node || ExplorerText.SelectTop(node, Info?.Database) is not { } sql)
            return Say("Select a table or view in the explorer first.");
        return PutInEditor(sql, run);
    }

    private Step ExplorerScript()
    {
        if (Explorer.Selected is not { IsObject: true } node) return Say("Select a table, view, procedure or function in the explorer first.");
        if (Catalog is not { } catalog) return Say("Not connected.", error: true);
        return (Say($"Reading {node.Label}…"), Commands.ReadDefinition(catalog, node));
    }

    private Step ExplorerInsertName()
    {
        if (Explorer.Selected is not { } node || ExplorerText.Name(node, Info?.Database) is not { } name)
            return Say("Select a database, object, column or parameter in the explorer first.");
        var (model, cmd) = EditedWith(Editor.Insert(name, out var changed), changed);
        return (model with { Focus = Pane.Editor, Maximized = model.Maximized == Pane.Results ? null : model.Maximized }, cmd);
    }

    private Step ExplorerUse()
    {
        if (Explorer.Selected?.Database is not { } database) return Say("Select a database, or something inside one, first.");
        if (Run is not null) return Say("A query is running; cancel it or wait before changing database.", error: true);
        // A buffer that has not connected yet opens in the database it is set to.
        if (Session is null && Opener is not null && Info is { } pending)
            return (this with { Info = pending with { Database = database }, Explorer = Explorer.WithCurrent(database) }).Say($"Using {database}");
        if (Session is not { } session) return Say("Not connected.", error: true);
        return (Say($"Using {database}…"), Commands.UseDatabase(session, database, ActiveId));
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
        var script = ExplorerText.CreateScript(ready.Node, ready.Definition, Info?.Database);
        // CREATE VIEW, PROCEDURE and FUNCTION must be the first statement of their batch, so after other text they
        // need a GO of their own (a USE header already ends the batch with its own).
        if (ready.Node.Kind != ExplorerKind.Table && !string.IsNullOrWhiteSpace(Editor.FullText) && !script.StartsWith("USE ", StringComparison.Ordinal))
            script = "GO\n" + script;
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
