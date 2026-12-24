using System.Data;

using Kiln.Data.Completion;

using Microsoft.Data.SqlClient;

namespace Kiln.Data.Catalog;

public sealed partial class CatalogClient
{
    // Linked servers are asked through the system procedures that exist for it, called as RPC with parameters:
    // a name from a script is data here, never part of SQL text. A linked server can be slow or down, so the
    // calls are short-fused; the caller decides when to try again.
    private const int LinkedTimeoutSeconds = 10;

    // What SqlClient numbers its own command timeout.
    private const int TimeoutError = -2;

    private async Task<List<T>> CallAsync<T>(string linkedServer, string procedure, Func<SqlDataReader, T> read, CancellationToken ct, params (string Name, SqlDbType Type, object Value)[] parameters)
    {
        try
        {
            return await RetryOnDeadlockAsync(token => CallOnceAsync(procedure, read, token, parameters), ct).ConfigureAwait(false);
        }
        catch (SqlException e) when (e.Number == TimeoutError)
        {
            // The client's own words are about an operation or a server "not responding", which reads as if the server Kiln is on were at fault.
            throw new TimeoutException($"The linked server {linkedServer} did not answer within {LinkedTimeoutSeconds} seconds.", e);
        }
    }

    private async Task<List<T>> CallOnceAsync<T>(string procedure, Func<SqlDataReader, T> read, CancellationToken ct, (string Name, SqlDbType Type, object Value)[] parameters)
    {
        await using var connection = await OpenAsync(null, ct).ConfigureAwait(false);
        await using var command = new SqlCommand(procedure, connection) { CommandType = CommandType.StoredProcedure, CommandTimeout = LinkedTimeoutSeconds };
        foreach (var (name, type, value) in parameters) command.Parameters.Add(name, type).Value = value;
        var rows = new List<T>();
        await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false)) rows.Add(read(reader));
        return rows;
    }

    /// <summary>The linked servers, by name.</summary>
    public Task<List<CatalogLinkedServer>> ListLinkedServersAsync(CancellationToken ct = default) => QueryAsync(null,
        "SELECT name, ISNULL(product, N''), provider, data_source FROM sys.servers WHERE is_linked = 1 ORDER BY name",
        r => new CatalogLinkedServer(r.GetString(0), r.GetString(1), r.GetString(2), r.IsDBNull(3) ? null : r.GetString(3)), ct);

    /// <summary>The databases (catalogs) of the linked server <paramref name="linkedServer"/>, by <c>sp_catalogs</c>.</summary>
    public async Task<IReadOnlyList<string>> ListLinkedCatalogsAsync(string linkedServer, CancellationToken ct = default)
    {
        var rows = await CallAsync(linkedServer, "sp_catalogs", r => r.GetString(0), ct, ("@server_name", SqlDbType.NVarChar, linkedServer)).ConfigureAwait(false);
        return [.. rows.Order(StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>
    /// The tables and views of <paramref name="catalog"/> on <paramref name="linkedServer"/>, by <c>sp_tables_ex</c>:
    /// the whole database at once, since the list of its schemas comes from the same answer. System tables are left out.
    /// </summary>
    public async Task<IReadOnlyList<RemoteTable>> ListLinkedTablesAsync(string linkedServer, string catalog, CancellationToken ct = default)
    {
        var rows = await CallAsync(linkedServer, "sp_tables_ex",
            r => (Schema: r.IsDBNull(1) ? "" : r.GetString(1), Name: r.GetString(2), Type: r.GetString(3)),
            ct,
            ("@table_server", SqlDbType.NVarChar, linkedServer),
            ("@table_catalog", SqlDbType.NVarChar, catalog)).ConfigureAwait(false);
        return [.. rows
            .Where(r => r.Type is "TABLE" or "VIEW" or "SYSTEM VIEW")
            .Select(r => new RemoteTable(r.Schema, r.Name, r.Type == "TABLE" ? SchemaObjectKind.Table : SchemaObjectKind.View))
            .OrderBy(t => t.Schema, StringComparer.OrdinalIgnoreCase).ThenBy(t => t.Name, StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>The columns of one table of a linked server, in order, by <c>sp_columns_ex</c> (names matched exactly, not as patterns).</summary>
    public async Task<IReadOnlyList<SchemaColumn>> ListLinkedColumnsAsync(string linkedServer, string catalog, string schema, string table, CancellationToken ct = default)
    {
        var rows = await CallAsync(linkedServer, "sp_columns_ex",
            r => (Schema: r.IsDBNull(1) ? "" : r.GetString(1), Table: r.GetString(2), Column: r.GetString(3), Type: r.GetString(5),
                  Size: Number(r, 6), Scale: Number(r, 8),
                  Nullable: !r.IsDBNull(17) && string.Equals(r.GetString(17), "YES", StringComparison.OrdinalIgnoreCase), Position: Number(r, 16) ?? 0),
            ct,
            ("@table_server", SqlDbType.NVarChar, linkedServer),
            ("@table_name", SqlDbType.NVarChar, EscapePattern(table)),
            ("@table_schema", SqlDbType.NVarChar, EscapePattern(schema)),
            ("@table_catalog", SqlDbType.NVarChar, catalog)).ConfigureAwait(false);
        // The names are LIKE patterns to the procedure, escaped above; a table that still matches more than itself is cut down to the one asked for.
        return [.. rows.Where(r => string.Equals(r.Table, table, StringComparison.OrdinalIgnoreCase) && string.Equals(r.Schema, schema, StringComparison.OrdinalIgnoreCase))
            .OrderBy(r => r.Position).Select(r => new SchemaColumn(r.Column, LinkedTypeOf(r.Type, r.Size, (short?)r.Scale), r.Nullable))];
    }

    // The numbers come as int or smallint by the provider's mood; either way, one int.
    private static int? Number(SqlDataReader r, int ordinal) => r.IsDBNull(ordinal) ? null : Convert.ToInt32(r.GetValue(ordinal), System.Globalization.CultureInfo.InvariantCulture);

    // sp_columns_ex takes its table and schema as LIKE patterns, with no switch to turn that off: the characters that mean something there are bracketed.
    private static string EscapePattern(string name) =>
        name.Replace("[", "[[]", StringComparison.Ordinal).Replace("%", "[%]", StringComparison.Ordinal).Replace("_", "[_]", StringComparison.Ordinal);

    // sp_columns_ex reports ODBC's view of a type: the name (with " identity" on those that have it), a size and a scale.
    internal static string LinkedTypeOf(string typeName, int? size, short? scale)
    {
        var name = typeName.Split(' ')[0];
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        switch (name.ToLowerInvariant())
        {
            case "char" or "varchar" or "nchar" or "nvarchar" or "binary" or "varbinary":
                return size is null ? name : size is <= 0 or >= 1_073_741_823 ? $"{name}(max)" : $"{name}({size.Value.ToString(inv)})";
            case "decimal" or "numeric":
                return size is null ? name : $"{name}({size.Value.ToString(inv)},{(scale ?? 0).ToString(inv)})";
            case "datetime2" or "datetimeoffset" or "time":
                return scale is null ? name : $"{name}({scale.Value.ToString(inv)})";
            default:
                return name;
        }
    }
}
