using Kiln.Data.Catalog;

namespace Kiln.Explorer;

/// <summary>Reads the children of a lazy node from the catalog. The one place the explorer's I/O is.</summary>
internal static class ExplorerLoader
{
    /// <summary>The children of <paramref name="node"/>; throws what the server throws (no permission, database gone).</summary>
    public static async Task<IReadOnlyList<ExplorerNodeInfo>> LoadAsync(CatalogClient client, ExplorerNodeInfo node, CancellationToken ct)
    {
        var db = node.Database;
        switch (node.Kind)
        {
            case ExplorerKind.Databases:
                return node.FromDatabases(await client.ListDatabasesAsync(ct).ConfigureAwait(false));
            case ExplorerKind.Tables or ExplorerKind.Views or ExplorerKind.Procedures or ExplorerKind.Functions when db is not null && node.CatalogKind is { } kind:
                return node.FromObjects(await client.ListObjectsAsync(db, kind, ct).ConfigureAwait(false));
            case ExplorerKind.Columns when db is not null:
                return node.FromColumns(await client.ListColumnsAsync(db, node.ObjectId, ct).ConfigureAwait(false));
            case ExplorerKind.Indexes when db is not null:
                return node.FromIndexes(await client.ListIndexesAsync(db, node.ObjectId, ct).ConfigureAwait(false));
            case ExplorerKind.Parameters when db is not null:
                return node.FromParameters(await client.ListParametersAsync(db, node.ObjectId, ct).ConfigureAwait(false));
            case ExplorerKind.Triggers when db is not null:
                return node.FromTriggers(await client.ListTriggersAsync(db, node.ObjectId, ct).ConfigureAwait(false));
            case ExplorerKind.DatabaseTriggers when db is not null:
                return node.FromTriggers(await client.ListDatabaseTriggersAsync(db, ct).ConfigureAwait(false));
            case ExplorerKind.ServerTriggers:
                return node.FromTriggers(await client.ListServerTriggersAsync(ct).ConfigureAwait(false));
            case ExplorerKind.LinkedServers:
                return node.FromLinkedServers(await client.ListLinkedServersAsync(ct).ConfigureAwait(false));
            case ExplorerKind.LinkedServer when node.LinkedServer is { } server:
                return node.FromLinkedDatabases(await client.ListLinkedCatalogsAsync(server, ct).ConfigureAwait(false));
            case ExplorerKind.LinkedTables or ExplorerKind.LinkedViews when node is { LinkedServer: { } server, LinkedCatalog: { } catalog }:
                return node.FromLinkedTables(await client.ListLinkedTablesAsync(server, catalog, ct).ConfigureAwait(false));
            case ExplorerKind.LinkedColumns when node is { LinkedServer: { } server, LinkedCatalog: { } catalog, Name: { } name }:
                return node.FromLinkedColumns(await client.ListLinkedColumnsAsync(server, catalog, node.Schema ?? "", name, ct).ConfigureAwait(false));
        }
        return [];
    }
}
