using ConsoleForge.Core;

using Kiln.Assist;
using Kiln.Data.Catalog;
using Kiln.Data.Completion;
using Kiln.Data.References;
using Kiln.Explorer;
using Kiln.Keys;
using Kiln.References;
using Kiln.Results;
using Kiln.Views;

namespace Kiln;

// Find references: from a name to the object, and the References tab, which is part of the buffer's results so that it goes where
// the buffer goes. The searches themselves are subscriptions (see Subscriptions).
internal sealed partial record KilnModel
{
    private bool OnReferences => Results.Tab == ResultsTab.References && Results.References.HasTarget;

    private KilnModel WithReferences(ReferencesState references) => ReferenceEquals(references, Results.References) ? this : this with { Results = Results with { References = references } };

    private Step? UpdateReferences(IMsg msg) => msg switch
    {
        FindReferencesMsg => RunAssist(AssistAction.References),
        ExplorerReferencesMsg => ExplorerReferences(),
        OpenReferenceMsg => OpenReference(),
        ReferenceTargetMsg found => OnReferenceTarget(found, inFront: true),
        ReferenceTargetFailedMsg failed => failed.Asked == Results.References.Asked ? Say("No references: " + failed.Error, error: true) : this,
        ReferencesFoundMsg found => WithReferences(Results.References.Added(found.SearchId, found.Found)),
        ReferencesReachedMsg reached => WithReferences(Results.References.Reached(reached.SearchId, reached.Progress)),
        ReferencesEndedMsg ended => WithReferences(Results.References.Ended(ended.SearchId, ended.End, ended.Error)),
        RegionChangedMsg { FocusKey: ReferencesView.TreeKey } region => WithReferences(Results.References.WithViewport(region.Region.Height)),
        FocusRequestedMsg { Key: ReferencesView.TreeKey } when Overlay is null => (this with { Focus = Pane.Results }).Relayout(),
        _ => (Step?)null,
    };

    // ── Asking ───────────────────────────────────────────────────────────────

    private Step References(NameTarget target)
    {
        if (target.Kind == TargetKind.Linked) return Say($"{target.Text} is on a linked server; references are looked for in this server's databases only.");
        if (target.Kind == TargetKind.Alias) return Say($"{target.Text} is made by the query itself (a CTE, derived table or temp table): nothing else refers to it.");
        if (target.Kind == TargetKind.Column && target.Object is null) return Say($"{target.Text} is a column of something the query makes up: nothing else refers to it.");
        var database = target.Database ?? CurrentDatabase;
        if (target is { Kind: TargetKind.Column, Object: { } owner }) return AskReferences(database, owner.Schema, owner.Name, target.Name, ServerKey);
        return target.Name.Length == 0 ? Say("No name to look up here.") : AskReferences(database, target.Schema ?? target.Routine?.Schema ?? target.Object?.Schema, target.Name, null, ServerKey);
    }

    // `Orders.Status`: a schema and an object as far as the names go, unless there is no such object and Orders is a table with that column.
    private NameTarget AsColumn(NameTarget target) =>
        target is { Kind: TargetKind.Object, Remote: false, Schema: { Length: > 0 } table }
        && CurrentSchema?.FindObject(null, table) is { } o && o.Columns.FirstOrDefault(c => string.Equals(c.Name, target.Name, StringComparison.OrdinalIgnoreCase)) is { } column
            ? target with { Kind = TargetKind.Column, Object = o, Column = column, Name = column.Name } : target;

    private Step ExplorerReferences()
    {
        if (Explorer.Selected is { Kind: ExplorerKind.Column, Name: { } column, Database: { } from } && Explorer.OwnerOf(Explorer.Selected.Id) is { Name: { } table } owner)
            return AskReferences(from, owner.Schema, table, column, owner.ServerKey);
        if (Explorer.Selected is not { IsObject: true, Name: { } name, Database: { } database } node) return Say("Select a table, view, procedure, function, trigger or column in the explorer first.");
        // A trigger of the database has no schema, and one of a table has its table's, which its node does not say.
        return AskReferences(database, node.Kind == ExplorerKind.Trigger ? null : node.Schema, name, null, node.ServerKey);
    }

    private Step AskReferences(string? database, string? schema, string name, string? column, string? serverKey)
    {
        if (CatalogFor(serverKey) is not { } catalog || database is null) return Say("Not connected.", error: true);
        var (buffer, asked) = (ActiveId, Results.References.Asked + 1);
        var cmd = Cmd.Run(async ct =>
        {
            try
            {
                return (IMsg)new ReferenceTargetMsg(buffer, asked, serverKey, catalog, await catalog.FindReferenceTargetAsync(database, schema, name, column, ct).ConfigureAwait(false));
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                return new ReferenceTargetFailedMsg(buffer, asked, e.Message);
            }
        });
        var what = (schema is { Length: > 0 } ? schema + "." : "") + name + (column is null ? "" : "." + column);
        return (WithReferences(Results.References with { Asked = asked }).Say($"Looking up {what}…"), cmd);
    }

    // The tab comes to the front of the buffer that asked; the keyboard only goes to it when that buffer is the one in front.
    private Step OnReferenceTarget(ReferenceTargetMsg found, bool inFront)
    {
        if (found.Asked != Results.References.Asked) return this;
        var model = this with { Results = (Results with { References = Results.References.For(found.Target, found.ServerKey, found.Catalog) }).WithTab(ResultsTab.References) };
        if (!inFront) return model;
        return (model with { Focus = Pane.Results, Maximized = Maximized == Pane.Editor ? null : Maximized, Notice = null }).Relayout();
    }

    // ── In the tab ───────────────────────────────────────────────────────────

    private Step StopReferences() => WithReferences(Results.References.Stopped()).Say("Stopped looking for references.");

    private Step ScrollReferenceCode(int direction)
    {
        var state = Results.References;
        var geometry = ReferencesView.Geometry(Width - (ExplorerShown ? ExplorerWidth : 0) - (Boxed ? 2 : 0), Layout.ResultsRows - Layout.Chrome - PaneLayout.TabBarRows);
        if (geometry.CodeRows == 0) return this;
        var step = direction * Math.Max(1, geometry.CodeRows / 2);
        var (_, before) = ReferencesView.Shown(this, state, geometry);
        var (_, after) = ReferencesView.Shown(this, state with { CodeScroll = state.CodeScroll + step }, geometry);
        // What was moved, not what was asked for: at an end, the way back starts there.
        return WithReferences(state with { CodeScroll = state.CodeScroll + (after - before) });
    }

    private Step OpenReference()
    {
        if (Results.References.Selected is not { Found.Reference: { } reference, Search.Direction: var direction }) return this;
        var o = reference.Object;
        if (!o.HasDefinition)
            return Say(o.Id is null ? $"{o.DisplayName} was not found in {o.Database}, so there is nothing to open." : $"A {o.Description} has no definition to open: {o.DisplayName}.");
        // What an object uses is opened itself; the line is where it is used, in the object above it.
        var place = direction == ReferenceDirection.ReferencedBy ? new DefinitionPlace(reference.Line, reference.Through, reference.Column ?? Results.References.Selected.Search.Target.Column) : new DefinitionPlace(0, null, null);
        var serverKey = Results.References.ServerKey;
        if (IndexOfDefinition(o, serverKey) is var open and >= 0)
        {
            var model = SwitchTo(open);
            model = model with { Focus = Pane.Editor, Maximized = model.Maximized == Pane.Results ? null : model.Maximized, Find = null };
            return model.AtPlace(place).Relayout().Say($"{o.DisplayName} was already open");
        }
        if (Results.References.Catalog is not { } catalog) return Say("Not connected.", error: true);
        // A trigger of the database can only be found by its id.
        Func<CancellationToken, Task<ObjectDefinition>> read = o is { IsDatabaseTrigger: true, Id: { } id }
            ? ct => catalog.TriggerDefinitionAsync(o.Database, id, ct)
            : ct => catalog.FindDefinitionAsync(o.Database, o.Schema, o.Name, ct);
        return RequestDefinition(read, serverKey, BufferOn(serverKey)?.Id ?? 0, DefinitionMode.Open, o.DisplayName, place);
    }

    // A definition's buffer is titled with the object's name (OpenDefinition) and is in its database.
    private int IndexOfDefinition(ReferenceObject o, string? serverKey) => AllBuffers.FindIndex(b =>
        string.Equals(b.Editor.Title, o.DisplayName, StringComparison.OrdinalIgnoreCase)
        && string.Equals(b.Session?.Database ?? b.Info?.Database, o.Database, StringComparison.OrdinalIgnoreCase)
        && (serverKey is null || (b.Opener?.Key ?? b.Info?.Server) == serverKey));

    private KilnModel AtPlace(DefinitionPlace place) => place.LineIn(Editor.Text.Lines) is { } line ? this with { Editor = Editor.GoToLineText(line) } : this;
}

/// <summary>Where to put the cursor in a definition: on a line, or in a table's script, which has no line of its own to go by, where a constraint or a column is.</summary>
internal sealed record DefinitionPlace(int Line, string? Named, string? Column)
{
    /// <summary>The 1-based line in a script, or null to stay at its start.</summary>
    public int? LineIn(IReadOnlyList<string> lines)
    {
        if (Line > 0) return Line;
        foreach (var name in new[] { Named, Column })
        {
            if (name is null) continue;
            for (var i = 0; i < lines.Count; i++) if (lines[i].Contains(SqlName.Quote(name), StringComparison.OrdinalIgnoreCase)) return i + 1;
        }
        return null;
    }
}
