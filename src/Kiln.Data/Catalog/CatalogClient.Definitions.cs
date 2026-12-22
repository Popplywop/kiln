using Kiln.Data.Scripting;

namespace Kiln.Data.Catalog;

/// <summary>An object's definition as an editor would open it.</summary>
/// <param name="Database">The database it was read from.</param>
/// <param name="Schema">Its schema.</param>
/// <param name="Name">Its name.</param>
/// <param name="Type">The <c>sys.objects</c> type letters: <c>U</c> table, <c>V</c> view, <c>P</c> procedure, <c>FN</c>/<c>IF</c>/<c>TF</c> function, <c>TR</c> trigger.</param>
/// <param name="Text">The script: <c>CREATE OR ALTER</c> for a module, a generated <c>CREATE TABLE</c> for a table.</param>
public sealed record ObjectDefinition(string Database, string Schema, string Name, string Type, string Text)
{
    /// <summary>What it is called in words.</summary>
    public string Description => Type switch
    {
        "U" => "table",
        "V" => "view",
        "P" or "PC" => "procedure",
        "TR" or "TA" => "trigger",
        _ => "function",
    };
}

public sealed partial class CatalogClient
{
    // The name goes in as parameters, never into the text. A bare name prefers dbo, then the first schema by name, as
    // everywhere else in Kiln (SchemaSnapshot.FindObject). Types are the ones whose text can be opened.
    private const string FindModuleSql =
        """
        SELECT TOP (1) o.object_id, s.name, o.name, RTRIM(o.type), OBJECT_DEFINITION(o.object_id)
        FROM sys.objects o
        JOIN sys.schemas s ON s.schema_id = o.schema_id
        WHERE o.name = @name AND (@schema IS NULL OR s.name = @schema)
          AND o.type IN ('U', 'V', 'P', 'PC', 'FN', 'IF', 'TF', 'FS', 'FT', 'TR', 'TA')
        ORDER BY CASE WHEN s.name = 'dbo' THEN 0 ELSE 1 END, s.name
        """;

    /// <summary>
    /// The definition of the table, view, procedure, function or trigger called <paramref name="name"/> in <paramref name="database"/>,
    /// ready to open in a buffer: a module as <c>CREATE OR ALTER</c> (see <see cref="DefinitionScript"/>), a table as the
    /// <c>CREATE TABLE</c> that <see cref="TableScripter"/> writes.
    /// </summary>
    /// <param name="database">The database to read; the name is looked for in it only.</param>
    /// <param name="schema">The schema, or null for the default one (<c>dbo</c>, else the first that has the name).</param>
    /// <param name="name">The object's bare name.</param>
    /// <param name="ct">Cancels the read.</param>
    /// <exception cref="InvalidOperationException">There is no such object, or its text is hidden (encrypted, or no permission).</exception>
    public async Task<ObjectDefinition> FindDefinitionAsync(string database, string? schema, string name, CancellationToken ct = default)
    {
        var found = await QueryAsync(database, FindModuleSql,
            r => (Id: r.GetInt32(0), Schema: r.GetString(1), Name: r.GetString(2), Type: r.GetString(3), Text: r.IsDBNull(4) ? null : r.GetString(4)),
            ct, ("@name", name), ("@schema", (object?)schema ?? DBNull.Value)).ConfigureAwait(false);
        if (found.Count == 0)
            throw new InvalidOperationException($"No table, view, procedure, function or trigger called {SqlName.Qualified(schema, name)} in {database}.");

        var (id, foundSchema, foundName, type, text) = found[0];
        if (type == "U")
            return new ObjectDefinition(database, foundSchema, foundName, type, TableScripter.Script(await TableDefinitionAsync(database, id, foundSchema, foundName, ct).ConfigureAwait(false)));
        if (text is null)
            throw new InvalidOperationException($"The definition of {SqlName.Qualified(foundSchema, foundName)} is not available (encrypted, or no permission to see it).");
        return new ObjectDefinition(database, foundSchema, foundName, type, DefinitionScript.ToCreateOrAlter(text));
    }

    /// <summary>
    /// The parameter defaults of a procedure or function, read from its text (see <see cref="ParameterDefaults"/>); empty when it has
    /// none or its text is hidden.
    /// </summary>
    public async Task<IReadOnlyDictionary<string, string>> ReadParameterDefaultsAsync(string database, string? schema, string name, CancellationToken ct = default)
    {
        var found = await QueryAsync(database, FindModuleSql,
            r => r.IsDBNull(4) ? null : r.GetString(4),
            ct, ("@name", name), ("@schema", (object?)schema ?? DBNull.Value)).ConfigureAwait(false);
        return found.Count > 0 && found[0] is { } text ? ParameterDefaults.Parse(text) : new Dictionary<string, string>();
    }
}
