namespace Kiln.Data.Completion;

/// <summary>
/// What one completion run sees of <see cref="IRemoteSchemas"/>: the same answers, plus a note of every one that
/// was not ready, so the result can say what it is waiting for. A run asks for the same thing more than once (a
/// table named in FROM and again after the dot); each is noted once.
/// </summary>
internal sealed class RemoteAccess
{
    private readonly IRemoteSchemas? _remote;
    private readonly SchemaSnapshot _schema;
    private readonly Dictionary<string, RemoteKey> _needs = new(StringComparer.Ordinal);
    private readonly HashSet<string> _requests = new(StringComparer.Ordinal);

    public RemoteAccess(IRemoteSchemas? remote, SchemaSnapshot schema)
    {
        _remote = remote;
        _schema = schema;
    }

    /// <summary>Every answer that was not ready, in the order it was asked for.</summary>
    public IReadOnlyList<RemoteKey> Needs => [.. _needs.Values];

    /// <summary>The ones nobody has asked for yet.</summary>
    public IReadOnlyList<RemoteKey> Requests => [.. _needs.Where(n => _requests.Contains(n.Key)).Select(n => n.Value)];

    /// <summary>Whether <paramref name="name"/> is the database the snapshot was read from, so its names are already here.</summary>
    public bool IsCurrent(string name) => _schema.Database is { } db && string.Equals(db, name, StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether <paramref name="name"/> is a database of the server, by what the snapshot knows.</summary>
    public bool IsDatabase(string name) => IsCurrent(name) || _schema.HasDatabase(name);

    /// <summary>Whether <paramref name="name"/> is a linked server of the server that is not a database too (a database is the likelier reading of a name that is both).</summary>
    public bool IsLinked(string name) => _schema.HasLinkedServer(name) && !IsDatabase(name);

    public Remote<SchemaSnapshot> Database(string database) =>
        Note(new RemoteKey(RemoteKind.Database, Database: database), _remote?.Database(database));

    public Remote<IReadOnlyList<string>> Catalogs(string linked) =>
        Note(new RemoteKey(RemoteKind.Catalogs, linked), _remote?.Catalogs(linked));

    public Remote<IReadOnlyList<RemoteTable>> Tables(string linked, string database) =>
        Note(new RemoteKey(RemoteKind.Tables, linked, database), _remote?.Tables(linked, database));

    public Remote<IReadOnlyList<SchemaColumn>> Columns(string linked, string database, string schema, string table) =>
        Note(new RemoteKey(RemoteKind.Columns, linked, database, schema, table), _remote?.Columns(linked, database, schema, table));

    private Remote<T> Note<T>(RemoteKey key, Remote<T>? answer)
    {
        var a = answer ?? Remote<T>.Failed("not available here");
        if (a.Status != RemoteStatus.Ready)
        {
            _needs.TryAdd(key.Id, key);
            if (a.Status == RemoteStatus.Missing) _requests.Add(key.Id);
        }
        return a;
    }
}
