namespace Kiln.Data.Completion;

/// <summary>How far an answer from somewhere other than the connected database has got.</summary>
public enum RemoteStatus
{
    /// <summary>Nobody has asked yet; the completer reports what it wants and shows a loading row meanwhile.</summary>
    Missing,

    /// <summary>The question is in flight.</summary>
    Loading,

    /// <summary>The answer is here.</summary>
    Ready,

    /// <summary>The question failed or timed out; it is not asked again until the cache is refreshed.</summary>
    Failed,
}

/// <summary>An answer that may not be there yet.</summary>
/// <typeparam name="T">What is being asked for.</typeparam>
/// <param name="Status">How far it has got.</param>
/// <param name="Value">The answer, when <see cref="RemoteStatus.Ready"/>.</param>
/// <param name="Error">Why it failed, when <see cref="RemoteStatus.Failed"/>.</param>
public readonly record struct Remote<T>(RemoteStatus Status, T? Value = default, string? Error = null)
{
    /// <summary>Not asked for yet.</summary>
    public static Remote<T> Missing => new(RemoteStatus.Missing);

    /// <summary>Being read.</summary>
    public static Remote<T> Loading => new(RemoteStatus.Loading);

    /// <summary>Read.</summary>
    public static Remote<T> Ready(T value) => new(RemoteStatus.Ready, value);

    /// <summary>Not readable.</summary>
    public static Remote<T> Failed(string error) => new(RemoteStatus.Failed, default, error);
}

/// <summary>A table or view of a linked server, as <c>sp_tables_ex</c> lists it.</summary>
/// <param name="Schema">The schema's name.</param>
/// <param name="Name">The object's name.</param>
/// <param name="Kind">Table or view.</param>
public sealed record RemoteTable(string Schema, string Name, SchemaObjectKind Kind);

/// <summary>What a request for something the completer cannot read itself is about.</summary>
public enum RemoteKind
{
    /// <summary>The schema of another database on the connected server.</summary>
    Database,

    /// <summary>The databases of a linked server.</summary>
    Catalogs,

    /// <summary>The tables and views of one database of a linked server.</summary>
    Tables,

    /// <summary>The columns of one table of a linked server.</summary>
    Columns,
}

/// <summary>
/// Which answer a completion wanted: the key of a cache entry. Names are compared without regard to case, as
/// the server does, so <c>[Ls]</c> and <c>[LS]</c> are the same question.
/// </summary>
/// <param name="Kind">What is asked.</param>
/// <param name="Linked">The linked server, for everything but <see cref="RemoteKind.Database"/>.</param>
/// <param name="Database">The database (the catalog of a linked server).</param>
/// <param name="Schema">The schema, for <see cref="RemoteKind.Columns"/>.</param>
/// <param name="Table">The table, for <see cref="RemoteKind.Columns"/>.</param>
public sealed record RemoteKey(RemoteKind Kind, string? Linked = null, string? Database = null, string? Schema = null, string? Table = null)
{
    /// <summary>A stable text for it, lower-cased, to key a dictionary by.</summary>
    public string Id => string.Join('\n', Kind, Linked?.ToLowerInvariant(), Database?.ToLowerInvariant(), Schema?.ToLowerInvariant(), Table?.ToLowerInvariant());

    /// <summary>What it asks for in words, for a status line.</summary>
    public string Describe() => Kind switch
    {
        RemoteKind.Database => Database ?? "",
        RemoteKind.Catalogs => Linked ?? "",
        RemoteKind.Tables => $"{Linked}.{Database}",
        _ => $"{Linked}.{Database}.{Schema}.{Table}",
    };
}

/// <summary>
/// What completion can ask about besides the database it is connected to: the schemas of the server's other
/// databases (<c>db.schema.table</c>) and what a linked server holds (<c>ls.db.schema.table</c>). The completer is
/// pure, so this only answers from what is already read; what is not is reported back (see
/// <see cref="CompletionResult.Requests"/>) for the caller to read and ask again when it arrives.
/// </summary>
public interface IRemoteSchemas
{
    /// <summary>The tables, routines and columns of another database on the connected server.</summary>
    Remote<SchemaSnapshot> Database(string database);

    /// <summary>The databases of a linked server (<c>sp_catalogs</c>).</summary>
    Remote<IReadOnlyList<string>> Catalogs(string linkedServer);

    /// <summary>The tables and views of a database of a linked server (<c>sp_tables_ex</c>).</summary>
    Remote<IReadOnlyList<RemoteTable>> Tables(string linkedServer, string database);

    /// <summary>The columns of a table of a linked server (<c>sp_columns_ex</c>).</summary>
    Remote<IReadOnlyList<SchemaColumn>> Columns(string linkedServer, string database, string schema, string table);
}
