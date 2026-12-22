using System.Data;

using Microsoft.Data.SqlClient;

namespace Kiln.Data.Catalog;

/// <summary>
/// Reads the server's catalog (<c>sys.*</c>) for the object explorer. Every call opens its own
/// short-lived connection (pooled, so cheap) rather than borrowing the editor's session: a query
/// running there must not delay the tree, and the tree must not disturb the editor's database,
/// temp tables or transaction.
/// <para>
/// The queries are fixed text with parameters. A database is reached with
/// <c>SqlConnection.ChangeDatabase</c>, which takes the name as data, so no name ever becomes part
/// of SQL here. The connection string can hold a password, so the type never prints it.
/// </para>
/// </summary>
public sealed partial class CatalogClient
{
    private readonly string _connectionString;

    /// <summary>A client for the server <paramref name="connectionString"/> names.</summary>
    public CatalogClient(string connectionString)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        var b = new SqlConnectionStringBuilder(connectionString);
        // A name in sys.dm_exec_sessions that says what these connections are for.
        b.ApplicationName = (string.IsNullOrWhiteSpace(b.ApplicationName) ? "Kiln" : b.ApplicationName) + " explorer";
        // Not the editor's initial database: each call switches to the one it wants.
        _connectionString = b.ConnectionString;
    }

    /// <inheritdoc/>
    public override string ToString() => nameof(CatalogClient);

    private async Task<SqlConnection> OpenAsync(string? database, CancellationToken ct)
    {
        var connection = new SqlConnection(_connectionString);
        try
        {
            await connection.OpenAsync(ct).ConfigureAwait(false);
            if (database is not null) await connection.ChangeDatabaseAsync(database, ct).ConfigureAwait(false);
            return connection;
        }
        catch
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private Task<List<T>> QueryAsync<T>(string? database, string sql, Func<SqlDataReader, T> read, CancellationToken ct, params (string Name, object Value)[] parameters) =>
        RetryOnDeadlockAsync(token => QueryOnceAsync(database, sql, read, token, parameters), ct);

    private async Task<List<T>> QueryOnceAsync<T>(string? database, string sql, Func<SqlDataReader, T> read, CancellationToken ct, (string Name, object Value)[] parameters)
    {
        await using var connection = await OpenAsync(database, ct).ConfigureAwait(false);
        await using var command = new SqlCommand(sql, connection);
        foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value);
        var rows = new List<T>();
        await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false)) rows.Add(read(reader));
        return rows;
    }

    /// <summary>Every database, user databases first.</summary>
    public Task<List<CatalogDatabase>> ListDatabasesAsync(CancellationToken ct = default) => QueryAsync(null,
        """
        SELECT name, state_desc, CAST(ISNULL(HAS_DBACCESS(name), 0) AS bit), CAST(CASE WHEN database_id <= 4 THEN 1 ELSE 0 END AS bit)
        FROM sys.databases
        ORDER BY CASE WHEN database_id <= 4 THEN 1 ELSE 0 END, name
        """,
        r => new CatalogDatabase(r.GetString(0), r.GetString(1), r.GetBoolean(2), r.GetBoolean(3)), ct);

    /// <summary>The user objects of one kind in <paramref name="database"/>, by schema then name.</summary>
    public Task<List<CatalogObject>> ListObjectsAsync(string database, ObjectKind kind, CancellationToken ct = default)
    {
        // The type letters are constants of this method, never input.
        var types = kind switch
        {
            ObjectKind.Table => "'U'",
            ObjectKind.View => "'V'",
            ObjectKind.Procedure => "'P','PC'",
            _ => "'FN','IF','TF','FS','FT'",
        };
        return QueryAsync(database,
            $"""
            SELECT o.object_id, s.name, o.name, RTRIM(o.type),
                   CASE WHEN o.type = 'U' THEN (SELECT SUM(p.rows) FROM sys.partitions p WHERE p.object_id = o.object_id AND p.index_id IN (0, 1)) END
            FROM sys.objects o
            JOIN sys.schemas s ON s.schema_id = o.schema_id
            WHERE o.is_ms_shipped = 0 AND o.type IN ({types})
            ORDER BY s.name, o.name
            """,
            r => new CatalogObject(r.GetInt32(0), r.GetString(1), r.GetString(2), kind,
                r.IsDBNull(4) ? null : r.GetInt64(4), kind == ObjectKind.Function ? FunctionSubtype(r.GetString(3)) : null), ct);
    }

    private static string FunctionSubtype(string type) => type switch
    {
        "FN" => "scalar",
        "IF" => "inline table",
        "TF" => "table",
        "FS" => "CLR scalar",
        _ => "CLR table",
    };

    /// <summary>The columns of a table or view, in order.</summary>
    public Task<List<CatalogColumn>> ListColumnsAsync(string database, int objectId, CancellationToken ct = default) => QueryAsync(database,
        """
        SELECT c.name, t.name, CAST(CASE WHEN t.is_user_defined = 1 OR t.is_assembly_type = 1 THEN SCHEMA_NAME(t.schema_id) END AS sysname),
               c.max_length, c.precision, c.scale, c.is_nullable,
               CAST(CASE WHEN EXISTS (
                   SELECT 1 FROM sys.indexes i JOIN sys.index_columns ic ON ic.object_id = i.object_id AND ic.index_id = i.index_id
                   WHERE i.is_primary_key = 1 AND ic.object_id = c.object_id AND ic.column_id = c.column_id) THEN 1 ELSE 0 END AS bit)
        FROM sys.columns c
        JOIN sys.types t ON t.user_type_id = c.user_type_id
        WHERE c.object_id = @id
        ORDER BY c.column_id
        """,
        r => new CatalogColumn(r.GetString(0), SqlTypeFormatter.Format(r.GetString(1), r.GetInt16(3), r.GetByte(4), r.GetByte(5), r.IsDBNull(2) ? null : r.GetString(2)), r.GetBoolean(6), r.GetBoolean(7)),
        ct, ("@id", objectId));

    /// <summary>The indexes of a table (heaps have none), clustered first.</summary>
    public Task<List<CatalogIndex>> ListIndexesAsync(string database, int objectId, CancellationToken ct = default) => QueryAsync(database,
        """
        SELECT name, type_desc, is_unique, is_primary_key
        FROM sys.indexes
        WHERE object_id = @id AND index_id > 0
        ORDER BY index_id
        """,
        r => new CatalogIndex(r.GetString(0), r.GetString(1), r.GetBoolean(2), r.GetBoolean(3)), ct, ("@id", objectId));

    /// <summary>The parameters of a procedure or function, in order (a function's return value is not one).</summary>
    public Task<List<CatalogParameter>> ListParametersAsync(string database, int objectId, CancellationToken ct = default) => QueryAsync(database,
        """
        SELECT p.name, t.name, CAST(CASE WHEN t.is_user_defined = 1 OR t.is_assembly_type = 1 THEN SCHEMA_NAME(t.schema_id) END AS sysname),
               p.max_length, p.precision, p.scale, p.is_output, p.has_default_value
        FROM sys.parameters p
        JOIN sys.types t ON t.user_type_id = p.user_type_id
        WHERE p.object_id = @id AND p.parameter_id > 0
        ORDER BY p.parameter_id
        """,
        r => new CatalogParameter(r.GetString(0), SqlTypeFormatter.Format(r.GetString(1), r.GetInt16(3), r.GetByte(4), r.GetByte(5), r.IsDBNull(2) ? null : r.GetString(2)), r.GetBoolean(6), r.GetBoolean(7)),
        ct, ("@id", objectId));

    /// <summary>
    /// A <c>CREATE</c> script for the object: the stored text of a view, procedure or function
    /// (<c>OBJECT_DEFINITION</c>), or one generated for a table (see <see cref="TableScripter"/>).
    /// </summary>
    /// <exception cref="InvalidOperationException">The object is gone, or its text is hidden (encrypted, or no permission).</exception>
    public async Task<string> ScriptAsync(string database, int objectId, CancellationToken ct = default)
    {
        var head = await QueryAsync(database,
            "SELECT s.name, o.name, RTRIM(o.type), OBJECT_DEFINITION(o.object_id) FROM sys.objects o JOIN sys.schemas s ON s.schema_id = o.schema_id WHERE o.object_id = @id",
            r => (Schema: r.GetString(0), Name: r.GetString(1), Type: r.GetString(2), Definition: r.IsDBNull(3) ? null : r.GetString(3)),
            ct, ("@id", objectId)).ConfigureAwait(false);
        if (head.Count == 0) throw new InvalidOperationException("The object no longer exists.");
        var (schema, name, type, definition) = head[0];

        if (type != "U")
        {
            return definition ?? throw new InvalidOperationException($"The definition of {SqlName.Qualified(schema, name)} is not available (encrypted, or no permission to see it).");
        }
        return TableScripter.Script(await TableDefinitionAsync(database, objectId, schema, name, ct).ConfigureAwait(false));
    }

    private async Task<TableDefinition> TableDefinitionAsync(string database, int objectId, string schema, string name, CancellationToken ct)
    {
        var columns = await QueryAsync(database,
            """
            SELECT c.name, t.name, CAST(CASE WHEN t.is_user_defined = 1 OR t.is_assembly_type = 1 THEN SCHEMA_NAME(t.schema_id) END AS sysname),
                   c.max_length, c.precision, c.scale, c.is_nullable,
                   CAST(ic.seed_value AS bigint), CAST(ic.increment_value AS bigint),
                   dc.name, dc.definition, cc.definition, ISNULL(cc.is_persisted, 0)
            FROM sys.columns c
            JOIN sys.types t ON t.user_type_id = c.user_type_id
            LEFT JOIN sys.identity_columns ic ON ic.object_id = c.object_id AND ic.column_id = c.column_id
            LEFT JOIN sys.default_constraints dc ON dc.parent_object_id = c.object_id AND dc.parent_column_id = c.column_id
            LEFT JOIN sys.computed_columns cc ON cc.object_id = c.object_id AND cc.column_id = c.column_id
            WHERE c.object_id = @id
            ORDER BY c.column_id
            """,
            r => new TableColumn(
                r.GetString(0),
                r.IsDBNull(11) ? SqlTypeFormatter.Format(r.GetString(1), r.GetInt16(3), r.GetByte(4), r.GetByte(5), r.IsDBNull(2) ? null : r.GetString(2)) : "",
                r.GetBoolean(6),
                r.IsDBNull(7) ? null : r.GetInt64(7), r.IsDBNull(8) ? null : r.GetInt64(8),
                r.IsDBNull(9) ? null : r.GetString(9), r.IsDBNull(10) ? null : r.GetString(10),
                r.IsDBNull(11) ? null : r.GetString(11), r.GetBoolean(12)),
            ct, ("@id", objectId)).ConfigureAwait(false);

        var keyRows = await QueryAsync(database,
            """
            SELECT i.name, i.is_primary_key, CAST(CASE WHEN i.type = 1 THEN 1 ELSE 0 END AS bit), col.name, ic.is_descending_key
            FROM sys.indexes i
            JOIN sys.index_columns ic ON ic.object_id = i.object_id AND ic.index_id = i.index_id
            JOIN sys.columns col ON col.object_id = ic.object_id AND col.column_id = ic.column_id
            WHERE i.object_id = @id AND (i.is_primary_key = 1 OR i.is_unique_constraint = 1) AND ic.is_included_column = 0
            ORDER BY i.index_id, ic.key_ordinal
            """,
            r => (Name: r.GetString(0), Primary: r.GetBoolean(1), Clustered: r.GetBoolean(2), Column: r.GetString(3), Desc: r.GetBoolean(4)),
            ct, ("@id", objectId)).ConfigureAwait(false);

        var keys = keyRows.GroupBy(k => k.Name).Select(g =>
            new TableKey(g.Key, g.First().Primary, g.First().Clustered, [.. g.Select(k => (k.Column, k.Desc))])).ToList();
        return new TableDefinition(schema, name, columns, keys);
    }
}
