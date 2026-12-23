using System.Collections.Frozen;

namespace Kiln.Data.Completion;

/// <summary>Whether a <see cref="SchemaObject"/> is a table or a view.</summary>
public enum SchemaObjectKind
{
    /// <summary>A user table.</summary>
    Table,

    /// <summary>A view (a catalog view of <c>sys</c> too).</summary>
    View,
}

/// <summary>A column as completion shows it.</summary>
/// <param name="Name">The column's name.</param>
/// <param name="Type">The type as <c>CREATE TABLE</c> writes it, such as <c>nvarchar(50)</c>.</param>
/// <param name="Nullable">Whether it allows NULL.</param>
/// <param name="Identity">Whether it is an identity column.</param>
/// <param name="Computed">Whether it is a computed column.</param>
/// <param name="Default">The expression of its default constraint as the server stores it (<c>((0))</c>), or null.</param>
public sealed record SchemaColumn(string Name, string Type, bool Nullable, bool Identity = false, bool Computed = false, string? Default = null);

/// <summary>A table or view with its columns in order.</summary>
/// <param name="Schema">The schema's name.</param>
/// <param name="Name">The object's name.</param>
/// <param name="Kind">Table or view.</param>
/// <param name="Columns">The columns, in <c>column_id</c> order.</param>
/// <param name="Rows">The row count the server keeps in <c>sys.partitions</c> (an estimate), for tables; null when not read or not a table.</param>
public sealed record SchemaObject(string Schema, string Name, SchemaObjectKind Kind, IReadOnlyList<SchemaColumn> Columns, long? Rows = null);

/// <summary>What a routine is.</summary>
public enum RoutineKind
{
    /// <summary>A stored procedure.</summary>
    Procedure,

    /// <summary>A scalar function.</summary>
    ScalarFunction,

    /// <summary>A function returning a table (inline or multi-statement).</summary>
    TableFunction,
}

/// <summary>A parameter of a routine.</summary>
/// <param name="Name">The name with its <c>@</c>.</param>
/// <param name="Type">The type as <c>CREATE PROCEDURE</c> writes it.</param>
/// <param name="Output">Whether it is an OUTPUT parameter.</param>
/// <param name="HasDefault">Whether it has a default, so a caller may leave it out.</param>
public sealed record SchemaParameter(string Name, string Type, bool Output, bool HasDefault = false);

/// <summary>A stored procedure or function.</summary>
/// <param name="Schema">The schema's name.</param>
/// <param name="Name">The routine's name.</param>
/// <param name="Kind">Procedure, scalar function or table function.</param>
/// <param name="Parameters">Its parameters in order.</param>
/// <param name="Returns">What a scalar function returns (<c>int</c>); null for anything else.</param>
public sealed record SchemaRoutine(string Schema, string Name, RoutineKind Kind, IReadOnlyList<SchemaParameter> Parameters, string? Returns = null)
{
    /// <summary>The columns of the table a table function returns; empty for any other.</summary>
    public IReadOnlyList<SchemaColumn> Columns { get; init; } = [];
}

/// <summary>
/// What completion knows about one database: its tables, views, columns, routines and schemas, read once
/// from the catalog (see <c>CatalogClient.LoadSchemaAsync</c>) and then searched in memory. Immutable.
/// Name lookups ignore case, as a default SQL Server collation does.
/// </summary>
public sealed class SchemaSnapshot
{
    /// <summary>A database with nothing in it, which completes keywords only.</summary>
    public static SchemaSnapshot Empty { get; } = new([], []);

    private readonly FrozenDictionary<string, SchemaObject[]> _objectsByName;
    private readonly FrozenDictionary<string, SchemaRoutine[]> _routinesByName;

    /// <summary>A snapshot of <paramref name="objects"/> and <paramref name="routines"/>.</summary>
    public SchemaSnapshot(IEnumerable<SchemaObject> objects, IEnumerable<SchemaRoutine> routines)
    {
        Objects = [.. objects];
        Routines = [.. routines];
        Schemas = [.. Objects.Select(o => o.Schema).Concat(Routines.Select(r => r.Schema)).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase)];
        _objectsByName = Objects.GroupBy(o => o.Name, StringComparer.OrdinalIgnoreCase).ToFrozenDictionary(g => g.Key, g => g.ToArray(), StringComparer.OrdinalIgnoreCase);
        _routinesByName = Routines.GroupBy(r => r.Name, StringComparer.OrdinalIgnoreCase).ToFrozenDictionary(g => g.Key, g => g.ToArray(), StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>The database this was read from, or null when not known (a hand-built snapshot). A name that is this one is read from here, not asked for again.</summary>
    public string? Database { get; init; }

    /// <summary>The databases of the server that the sign-in can reach, by name: what <c>db.</c> is completed from.</summary>
    public IReadOnlyList<string> Databases { get; init; } = [];

    /// <summary>The linked servers of the server, by name: what <c>ls.</c> is completed from.</summary>
    public IReadOnlyList<string> LinkedServers { get; init; } = [];

    /// <summary>Every table and view.</summary>
    public IReadOnlyList<SchemaObject> Objects { get; }

    /// <summary>Every procedure and function.</summary>
    public IReadOnlyList<SchemaRoutine> Routines { get; }

    /// <summary>The schemas that hold something, by name.</summary>
    public IReadOnlyList<string> Schemas { get; }

    /// <summary>The schema a bare name is looked for in first.</summary>
    public const string DefaultSchema = "dbo";

    /// <summary>
    /// The table or view called <paramref name="name"/>. With no schema, <c>dbo</c> wins and otherwise the
    /// first by schema name does, which is how an ambiguous name is best guessed.
    /// </summary>
    public SchemaObject? FindObject(string? schema, string name)
    {
        if (!_objectsByName.TryGetValue(name, out var candidates)) return null;
        if (schema is not null) return candidates.FirstOrDefault(o => string.Equals(o.Schema, schema, StringComparison.OrdinalIgnoreCase));
        return candidates.FirstOrDefault(o => string.Equals(o.Schema, DefaultSchema, StringComparison.OrdinalIgnoreCase))
            ?? candidates.OrderBy(o => o.Schema, StringComparer.OrdinalIgnoreCase).First();
    }

    /// <summary>The procedure or function called <paramref name="name"/>, found as <see cref="FindObject"/> finds an object.</summary>
    public SchemaRoutine? FindRoutine(string? schema, string name)
    {
        if (!_routinesByName.TryGetValue(name, out var candidates)) return null;
        if (schema is not null) return candidates.FirstOrDefault(r => string.Equals(r.Schema, schema, StringComparison.OrdinalIgnoreCase));
        return candidates.FirstOrDefault(r => string.Equals(r.Schema, DefaultSchema, StringComparison.OrdinalIgnoreCase))
            ?? candidates.OrderBy(r => r.Schema, StringComparer.OrdinalIgnoreCase).First();
    }

    /// <summary>Whether <paramref name="name"/> is a database of the server, as far as this knows.</summary>
    public bool HasDatabase(string name) => Databases.Contains(name, StringComparer.OrdinalIgnoreCase);

    /// <summary>Whether <paramref name="name"/> is a linked server of the server, as far as this knows.</summary>
    public bool HasLinkedServer(string name) => LinkedServers.Contains(name, StringComparer.OrdinalIgnoreCase);

    /// <summary>Whether a schema called <paramref name="name"/> holds anything.</summary>
    public bool HasSchema(string name) => Schemas.Contains(name, StringComparer.OrdinalIgnoreCase);
}
