using Kiln.Data.Completion;

using Microsoft.Data.SqlClient;

namespace Kiln.Data.Catalog;

public sealed partial class CatalogClient
{
    // Two fixed queries, no parameters needed: the database is chosen with ChangeDatabase, as everywhere here.
    // System views of sys and INFORMATION_SCHEMA are included (people query them all the time); no other
    // Microsoft-shipped object is, since sp_* and the like would bury the user's own.
    private const string ObjectsSql =
        """
        SELECT s.name, o.name, RTRIM(o.type), c.name, t.name,
               CAST(CASE WHEN t.is_user_defined = 1 OR t.is_assembly_type = 1 THEN SCHEMA_NAME(t.schema_id) END AS sysname),
               c.max_length, c.precision, c.scale, c.is_nullable, c.is_identity, c.is_computed, dc.definition
        FROM sys.all_objects o
        JOIN sys.schemas s ON s.schema_id = o.schema_id
        LEFT JOIN sys.all_columns c ON c.object_id = o.object_id
        LEFT JOIN sys.types t ON t.user_type_id = c.user_type_id
        LEFT JOIN sys.default_constraints dc ON dc.object_id = c.default_object_id
        WHERE (o.is_ms_shipped = 0 AND o.type IN ('U', 'V')) OR (o.type = 'V' AND s.name IN ('sys', 'INFORMATION_SCHEMA'))
        ORDER BY s.name, o.name, o.object_id, c.column_id
        """;

    private const string RoutinesSql =
        """
        SELECT s.name, o.name, RTRIM(o.type), p.name, t.name,
               CAST(CASE WHEN t.is_user_defined = 1 OR t.is_assembly_type = 1 THEN SCHEMA_NAME(t.schema_id) END AS sysname),
               p.max_length, p.precision, p.scale, p.is_output, p.parameter_id, p.has_default_value
        FROM sys.objects o
        JOIN sys.schemas s ON s.schema_id = o.schema_id
        LEFT JOIN sys.parameters p ON p.object_id = o.object_id AND p.parameter_id >= 0
        LEFT JOIN sys.types t ON t.user_type_id = p.user_type_id
        WHERE o.is_ms_shipped = 0 AND o.type IN ('P', 'PC', 'FN', 'IF', 'TF', 'FS', 'FT')
        ORDER BY s.name, o.name, o.object_id, p.parameter_id
        """;

    // The columns of the tables that table functions return, in the shape of ObjectsSql.
    private const string FunctionColumnsSql =
        """
        SELECT s.name, o.name, RTRIM(o.type), c.name, t.name,
               CAST(CASE WHEN t.is_user_defined = 1 OR t.is_assembly_type = 1 THEN SCHEMA_NAME(t.schema_id) END AS sysname),
               c.max_length, c.precision, c.scale, c.is_nullable
        FROM sys.objects o
        JOIN sys.schemas s ON s.schema_id = o.schema_id
        JOIN sys.columns c ON c.object_id = o.object_id
        JOIN sys.types t ON t.user_type_id = c.user_type_id
        WHERE o.is_ms_shipped = 0 AND o.type IN ('IF', 'TF', 'FT')
        ORDER BY o.object_id, c.column_id
        """;

    // What a table's hover says about its size. A third query on the same connection, so it adds a round trip, not a connection.
    private const string RowCountsSql =
        """
        SELECT s.name, o.name, SUM(p.rows)
        FROM sys.partitions p
        JOIN sys.objects o ON o.object_id = p.object_id
        JOIN sys.schemas s ON s.schema_id = o.schema_id
        WHERE o.is_ms_shipped = 0 AND o.type = 'U' AND p.index_id IN (0, 1)
        GROUP BY s.name, o.name
        """;

    // Server-wide, so any database answers. Only the databases the sign-in can use: `db.` is for names it can complete.
    private const string DatabasesSql = "SELECT name FROM sys.databases WHERE HAS_DBACCESS(name) = 1 ORDER BY name";

    private const string LinkedServersSql = "SELECT name FROM sys.servers WHERE is_linked = 1 ORDER BY name";

    /// <summary>
    /// Everything completion needs to know about <paramref name="database"/>: its tables and views with
    /// their columns and types in one query, its procedures and functions with their parameters in another,
    /// on one short-lived connection; and the names of the server's databases and linked servers, which
    /// <c>db.</c> and <c>ls.</c> are completed from.
    /// </summary>
    /// <param name="database">The database to read.</param>
    /// <param name="commandTimeoutSeconds">How long each query may take; a database read on demand while typing gets less than the one a buffer connects to.</param>
    /// <param name="ct">Cancels the read.</param>
    public async Task<SchemaSnapshot> LoadSchemaAsync(string database, int commandTimeoutSeconds = 60, CancellationToken ct = default)
    {
        await using var connection = await OpenAsync(database, ct).ConfigureAwait(false);
        var objects = new List<SchemaObject>();
        var routines = new List<SchemaRoutine>();

        await using (var command = new SqlCommand(ObjectsSql, connection) { CommandTimeout = commandTimeoutSeconds })
        await using (var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false))
        {
            (string Schema, string Name, char Type)? current = null;
            var columns = new List<SchemaColumn>();
            void Flush()
            {
                if (current is { } c) objects.Add(new SchemaObject(c.Schema, c.Name, c.Type == 'U' ? SchemaObjectKind.Table : SchemaObjectKind.View, [.. columns]));
                columns.Clear();
            }
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                var key = (reader.GetString(0), reader.GetString(1), reader.GetString(2)[0]);
                if (current is not { } now || now != key)
                {
                    Flush();
                    current = key;
                }
                if (!reader.IsDBNull(3))
                {
                    columns.Add(new SchemaColumn(reader.GetString(3), TypeOf(reader), reader.GetBoolean(9),
                        reader.GetBoolean(10), reader.GetBoolean(11), reader.IsDBNull(12) ? null : reader.GetString(12)));
                }
            }
            Flush();
        }

        await using (var command = new SqlCommand(RoutinesSql, connection) { CommandTimeout = commandTimeoutSeconds })
        await using (var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false))
        {
            (string Schema, string Name, string Type)? current = null;
            var parameters = new List<SchemaParameter>();
            string? returns = null;
            void Flush()
            {
                if (current is { } c)
                {
                    var kind = c.Type switch { "P" or "PC" => RoutineKind.Procedure, "FN" or "FS" => RoutineKind.ScalarFunction, _ => RoutineKind.TableFunction };
                    routines.Add(new SchemaRoutine(c.Schema, c.Name, kind, [.. parameters], returns));
                }
                parameters.Clear();
                returns = null;
            }
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                var key = (reader.GetString(0), reader.GetString(1), reader.GetString(2));
                if (current is not { } now || now != key)
                {
                    Flush();
                    current = key;
                }
                if (reader.IsDBNull(3)) continue;
                // Parameter 0 is the return value of a scalar function, not something a caller passes.
                if (reader.GetInt32(10) == 0) returns = TypeOf(reader);
                else parameters.Add(new SchemaParameter(reader.GetString(3), TypeOf(reader), reader.GetBoolean(9), reader.GetBoolean(11)));
            }
            Flush();
        }
        await AddFunctionColumnsAsync(connection, routines, commandTimeoutSeconds, ct).ConfigureAwait(false);
        var databases = await NamesAsync(connection, DatabasesSql, commandTimeoutSeconds, ct).ConfigureAwait(false);
        var linked = await NamesAsync(connection, LinkedServersSql, commandTimeoutSeconds, ct).ConfigureAwait(false);
        await AddRowCountsAsync(connection, objects, commandTimeoutSeconds, ct).ConfigureAwait(false);
        return new SchemaSnapshot(objects, routines) { Database = database, Databases = databases, LinkedServers = linked };
    }

    // Row counts only decorate a table's hover: a server that hides them still completes the rest.
    private static async Task AddRowCountsAsync(SqlConnection connection, List<SchemaObject> objects, int timeout, CancellationToken ct)
    {
        try
        {
            var counts = new Dictionary<(string, string), long>();
            await using (var command = new SqlCommand(RowCountsSql, connection) { CommandTimeout = timeout })
            await using (var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false))
            {
                while (await reader.ReadAsync(ct).ConfigureAwait(false))
                    if (!reader.IsDBNull(2)) counts[(reader.GetString(0), reader.GetString(1))] = reader.GetInt64(2);
            }
            for (var i = 0; i < objects.Count; i++)
                if (objects[i].Kind == SchemaObjectKind.Table && counts.TryGetValue((objects[i].Schema, objects[i].Name), out var rows)) objects[i] = objects[i] with { Rows = rows };
        }
        catch (SqlException)
        {
        }
    }

    // A list of names that only decorates the snapshot: a server that does not have the view, or hides it, still completes the rest.
    private static async Task AddFunctionColumnsAsync(SqlConnection connection, List<SchemaRoutine> routines, int timeout, CancellationToken ct)
    {
        if (!routines.Any(r => r.Kind == RoutineKind.TableFunction)) return;
        var columns = new Dictionary<(string, string), List<SchemaColumn>>();
        await using (var command = new SqlCommand(FunctionColumnsSql, connection) { CommandTimeout = timeout })
        await using (var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false))
        {
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                var key = (reader.GetString(0), reader.GetString(1));
                if (!columns.TryGetValue(key, out var list)) columns[key] = list = [];
                list.Add(new SchemaColumn(reader.GetString(3), TypeOf(reader), reader.GetBoolean(9)));
            }
        }
        for (var i = 0; i < routines.Count; i++)
        {
            if (columns.TryGetValue((routines[i].Schema, routines[i].Name), out var found)) routines[i] = routines[i] with { Columns = found };
        }
    }

    private static async Task<List<string>> NamesAsync(SqlConnection connection, string sql, int timeout, CancellationToken ct)
    {
        var names = new List<string>();
        try
        {
            await using var command = new SqlCommand(sql, connection) { CommandTimeout = timeout };
            await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false)) names.Add(reader.GetString(0));
        }
        catch (SqlException)
        {
            names.Clear();
        }
        return names;
    }

    // Columns 4 to 8 of both queries: type name, user-defined schema, length, precision, scale.
    private static string TypeOf(SqlDataReader r) =>
        SqlTypeFormatter.Format(r.GetString(4), r.GetInt16(6), r.GetByte(7), r.GetByte(8), r.IsDBNull(5) ? null : r.GetString(5));
}
