using Kiln.Data.Scripting;

namespace Kiln.Data.Catalog;

public sealed partial class CatalogClient
{
    // One row for each event, joined up here: STRING_AGG is not there before SQL Server 2017. A DDL trigger on an event group has a
    // row for every event in it (a hundred for DDL_DATABASE_LEVEL_EVENTS), so the group's name stands for them.

    /// <summary>The triggers on one table or view, by name.</summary>
    public Task<IReadOnlyList<CatalogTrigger>> ListTriggersAsync(string database, int objectId, CancellationToken ct = default) => TriggersAsync(database,
        """
        SELECT DISTINCT t.object_id, s.name, t.name, t.is_instead_of_trigger, t.is_disabled, e.type_desc
        FROM sys.triggers t
        JOIN sys.objects o ON o.object_id = t.object_id
        JOIN sys.schemas s ON s.schema_id = o.schema_id
        LEFT JOIN sys.trigger_events e ON e.object_id = t.object_id
        WHERE t.parent_class = 1 AND t.parent_id = @id AND t.is_ms_shipped = 0
        ORDER BY t.name, t.object_id, e.type_desc
        """, ct, ("@id", objectId));

    /// <summary>The DDL triggers of a database (<c>ON DATABASE</c>), by name.</summary>
    public Task<IReadOnlyList<CatalogTrigger>> ListDatabaseTriggersAsync(string database, CancellationToken ct = default) => TriggersAsync(database,
        """
        SELECT DISTINCT t.object_id, CAST(NULL AS sysname), t.name, t.is_instead_of_trigger, t.is_disabled, ISNULL(e.event_group_type_desc, e.type_desc) AS event
        FROM sys.triggers t
        LEFT JOIN sys.trigger_events e ON e.object_id = t.object_id
        WHERE t.parent_class = 0 AND t.is_ms_shipped = 0
        ORDER BY t.name, t.object_id, event
        """, ct);

    /// <summary>The triggers of the server (<c>ON ALL SERVER</c>: DDL and logon), by name. A login without the right to see them gets none.</summary>
    public Task<IReadOnlyList<CatalogTrigger>> ListServerTriggersAsync(CancellationToken ct = default) => TriggersAsync(null,
        """
        SELECT DISTINCT t.object_id, CAST(NULL AS sysname), t.name, CAST(0 AS bit), t.is_disabled, ISNULL(e.event_group_type_desc, e.type_desc) AS event
        FROM sys.server_triggers t
        LEFT JOIN sys.server_trigger_events e ON e.object_id = t.object_id
        WHERE t.is_ms_shipped = 0
        ORDER BY t.name, t.object_id, event
        """, ct);

    private async Task<IReadOnlyList<CatalogTrigger>> TriggersAsync(string? database, string sql, CancellationToken ct, params (string Name, object Value)[] parameters)
    {
        var rows = await QueryAsync(database, sql,
            r => (Id: r.GetInt32(0), Schema: r.IsDBNull(1) ? null : r.GetString(1), Name: r.GetString(2), InsteadOf: r.GetBoolean(3), Disabled: r.GetBoolean(4), Event: r.IsDBNull(5) ? null : r.GetString(5)),
            ct, parameters).ConfigureAwait(false);
        return [.. rows.GroupBy(r => (r.Id, r.Schema, r.Name, r.InsteadOf, r.Disabled)).Select(g =>
            new CatalogTrigger(g.Key.Id, g.Key.Schema, g.Key.Name, [.. g.Select(r => r.Event).OfType<string>()], g.Key.InsteadOf, g.Key.Disabled))];
    }

    /// <summary>
    /// The stored text of a trigger, as it was created. DDL triggers are not in <c>sys.objects</c> and belong to no schema, so a trigger is
    /// read by its id and not as <see cref="ScriptAsync"/> reads the other objects.
    /// </summary>
    /// <param name="database">The database it is in, or null for a trigger of the server.</param>
    /// <param name="objectId">Its <c>object_id</c>.</param>
    /// <param name="ct">Cancels the read.</param>
    /// <exception cref="InvalidOperationException">The trigger is gone, or its text is hidden (encrypted, or no permission).</exception>
    public async Task<string> TriggerScriptAsync(string? database, int objectId, CancellationToken ct = default) =>
        (await ReadTriggerAsync(database, objectId, ct).ConfigureAwait(false)).Text;

    /// <summary>The definition of a trigger as <c>CREATE OR ALTER</c>, ready to open in a buffer; one of the server opens in <c>master</c>. See <see cref="TriggerScriptAsync"/>.</summary>
    /// <param name="database">The database it is in, or null for a trigger of the server.</param>
    /// <param name="objectId">Its <c>object_id</c>.</param>
    /// <param name="ct">Cancels the read.</param>
    /// <exception cref="InvalidOperationException">The trigger is gone, or its text is hidden (encrypted, or no permission).</exception>
    public async Task<ObjectDefinition> TriggerDefinitionAsync(string? database, int objectId, CancellationToken ct = default)
    {
        var (schema, name, text) = await ReadTriggerAsync(database, objectId, ct).ConfigureAwait(false);
        return new ObjectDefinition(database ?? "master", schema ?? "", name, "TR", DefinitionScript.ToCreateOrAlter(text));
    }

    private async Task<(string? Schema, string Name, string Text)> ReadTriggerAsync(string? database, int objectId, CancellationToken ct)
    {
        var found = await QueryAsync(database, database is null
            ? """
              SELECT CAST(NULL AS sysname), t.name, m.definition
              FROM sys.server_triggers t LEFT JOIN sys.server_sql_modules m ON m.object_id = t.object_id
              WHERE t.object_id = @id
              """
            : """
              SELECT s.name, t.name, m.definition
              FROM sys.triggers t
              LEFT JOIN sys.sql_modules m ON m.object_id = t.object_id
              LEFT JOIN sys.objects o ON o.object_id = t.object_id
              LEFT JOIN sys.schemas s ON s.schema_id = o.schema_id
              WHERE t.object_id = @id
              """,
            r => (Schema: r.IsDBNull(0) ? null : r.GetString(0), Name: r.GetString(1), Text: r.IsDBNull(2) ? null : r.GetString(2)),
            ct, ("@id", objectId)).ConfigureAwait(false);
        if (found.Count == 0) throw new InvalidOperationException("The trigger no longer exists.");
        var (schema, name, text) = found[0];
        return (schema, name, text ?? throw new InvalidOperationException($"The definition of {SqlName.Qualified(schema, name)} is not available (encrypted, or no permission to see it)."));
    }
}
