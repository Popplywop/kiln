using System.Collections.Immutable;

using Kiln.Data.Completion;

namespace Kiln.Completion;

/// <summary>
/// The model's caches seen as <see cref="IRemoteSchemas"/>, for one server: another database's schema is a
/// <see cref="KilnModel.Schemas"/> entry (the same cache as the connected database's), what a linked server
/// said is a <see cref="KilnModel.Remotes"/> entry. It reads only; asking is done by the model after the completer says what it lacked.
/// </summary>
internal sealed class RemoteView : IRemoteSchemas
{
    private readonly string _server;
    private readonly ImmutableDictionary<string, SchemaEntry> _schemas;
    private readonly ImmutableDictionary<string, RemoteEntry> _remotes;

    public RemoteView(string server, ImmutableDictionary<string, SchemaEntry> schemas, ImmutableDictionary<string, RemoteEntry> remotes)
    {
        _server = server;
        _schemas = schemas;
        _remotes = remotes;
    }

    public Remote<SchemaSnapshot> Database(string database)
    {
        if (!_schemas.TryGetValue(KilnModel.SchemaKey(_server, database), out var entry)) return Remote<SchemaSnapshot>.Missing;
        // A schema that is being read again still serves the one it has.
        if (entry.Snapshot is { } snapshot) return Remote<SchemaSnapshot>.Ready(snapshot);
        if (entry.Error is { } error) return Remote<SchemaSnapshot>.Failed(error);
        return entry.Loading ? Remote<SchemaSnapshot>.Loading : Remote<SchemaSnapshot>.Missing;
    }

    public Remote<IReadOnlyList<string>> Catalogs(string linkedServer) =>
        Read<IReadOnlyList<string>>(new RemoteKey(RemoteKind.Catalogs, linkedServer));

    public Remote<IReadOnlyList<RemoteTable>> Tables(string linkedServer, string database) =>
        Read<IReadOnlyList<RemoteTable>>(new RemoteKey(RemoteKind.Tables, linkedServer, database));

    public Remote<IReadOnlyList<SchemaColumn>> Columns(string linkedServer, string database, string schema, string table) =>
        Read<IReadOnlyList<SchemaColumn>>(new RemoteKey(RemoteKind.Columns, linkedServer, database, schema, table));

    private Remote<T> Read<T>(RemoteKey key)
    {
        if (!_remotes.TryGetValue(KilnModel.RemoteCacheKey(_server, key), out var entry)) return Remote<T>.Missing;
        if (entry.Error is { } error) return Remote<T>.Failed(error);
        return entry.Value is T value ? Remote<T>.Ready(value) : Remote<T>.Loading;
    }
}
