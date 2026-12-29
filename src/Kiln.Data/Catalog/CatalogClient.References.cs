using System.Runtime.CompilerServices;

using Kiln.Data.References;

using Microsoft.Data.SqlClient;

namespace Kiln.Data.Catalog;

// What refers to an object, and what it refers to, in one database. The catalog answers at once but says neither where nor how, and
// knows nothing of SQL in strings; the text of the modules says all of that but has to be read. So the catalog comes first and the
// text fills it in.
public sealed partial class CatalogClient
{
    // What can be referred to by a schema and a name.
    private const string ReferableTypes = "'U', 'V', 'P', 'PC', 'X', 'RF', 'FN', 'IF', 'TF', 'FS', 'FT', 'AF', 'TR', 'TA', 'SN', 'SO'";

    /// <summary>The object called <paramref name="name"/> in <paramref name="database"/>, for <see cref="FindReferencesAsync"/>.</summary>
    /// <param name="database">The database to look in.</param>
    /// <param name="schema">The schema, or null for the default one (<c>dbo</c>, else the first that has the name).</param>
    /// <param name="name">The object's bare name.</param>
    /// <param name="column">A column of it to ask about, or null for the object as a whole.</param>
    /// <param name="ct">Cancels the read.</param>
    /// <exception cref="InvalidOperationException">There is no such object or column, or this sign-in is not shown it.</exception>
    public async Task<ReferenceObject> FindReferenceTargetAsync(string database, string? schema, string name, string? column = null, CancellationToken ct = default)
    {
        var found = await QueryAsync(database,
            $"""
            SELECT TOP (1) id, sch, name, type
            FROM (SELECT o.object_id AS id, s.name AS sch, o.name, RTRIM(o.type) AS type, CASE WHEN s.name = 'dbo' THEN 0 ELSE 1 END AS place
                  FROM sys.objects o JOIN sys.schemas s ON s.schema_id = o.schema_id
                  WHERE o.name = @name AND (@schema IS NULL OR s.name = @schema) AND o.type IN ({ReferableTypes})
                  UNION ALL
                  SELECT t.object_id, NULL, t.name, RTRIM(t.type), 2 FROM sys.triggers t WHERE t.parent_class = 0 AND t.name = @name AND @schema IS NULL) found
            ORDER BY place, sch
            """,
            r => new ReferenceObject(database, r.GetInt32(0), Text(r, 1), r.GetString(2), r.GetString(3)),
            ct, ("@name", name), ("@schema", (object?)schema ?? DBNull.Value)).ConfigureAwait(false);
        if (found.Count == 0) throw new InvalidOperationException($"Nothing called {SqlName.Qualified(schema, name)} in {database}.");
        if (column is null) return found[0];
        // As it was made, whatever case it was asked for in.
        var columns = await QueryAsync(database, "SELECT name FROM sys.columns WHERE object_id = @id AND name = @column", r => r.GetString(0), ct, ("@id", found[0].Id!), ("@column", column)).ConfigureAwait(false);
        return columns.Count > 0 ? found[0] with { Column = columns[0] } : throw new InvalidOperationException($"{found[0].DisplayName} has no column called {column}.");
    }

    /// <summary>
    /// The references to or from <paramref name="target"/> within its database, as they are found: a <see cref="CatalogReferences"/>,
    /// a <see cref="ModuleReferences"/> for each module whose text has any, and a <see cref="ReferencesSearched"/> at the end.
    /// A reference the catalog named is named again by its module's text, with its line.
    /// </summary>
    /// <param name="target">The object, from <see cref="FindReferenceTargetAsync"/> or an earlier answer.</param>
    /// <param name="direction">Which way to look.</param>
    /// <param name="ct">Stops the search.</param>
    public async IAsyncEnumerable<ReferenceEvent> FindReferencesAsync(ReferenceObject target, ReferenceDirection direction, [EnumeratorCancellation] CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (target.Id is not { } id) throw new ArgumentException("The object is not in the database.", nameof(target));
        var inward = direction == ReferenceDirection.ReferencedBy;
        var (dependencies, everything) = await RightsAsync(target.Database, ct).ConfigureAwait(false);

        var known = new List<ObjectReference>();
        known.AddRange(await ForeignKeyReferencesAsync(target, id, inward, ct).ConfigureAwait(false));
        if (target.Column is { } column)
        {
            if (dependencies) known.AddRange(await ColumnExpressionsAsync(target, id, column, inward, ct).ConfigureAwait(false));
            if (inward) known.AddRange(await IndexesAsync(target, id, column, ct).ConfigureAwait(false));
            yield return new CatalogReferences([.. known.Distinct()]);
            if (inward) await foreach (var module in ScanModulesAsync(target, target.Database, ct).ConfigureAwait(false)) yield return module;
            yield return new ReferencesSearched(inward ? await HiddenAsync(target.Database, ct).ConfigureAwait(false) : 0, dependencies, everything);
            yield break;
        }
        known.AddRange(inward ? await AttachedToAsync(target, id, ct).ConfigureAwait(false) : await AttachesToAsync(target, id, ct).ConfigureAwait(false));
        if (dependencies)
            known.AddRange(inward ? await DependentsAsync(target, id, ct).ConfigureAwait(false) : await DependenciesAsync(target, id, ct).ConfigureAwait(false));
        if (!inward) known = await LookedUpElsewhereAsync(target, known, ct).ConfigureAwait(false);
        // An object that names another in two ways (Orders, dbo.Orders) has a row for each.
        yield return new CatalogReferences([.. known.Distinct()]);

        int hidden;
        if (inward)
        {
            await foreach (var module in ScanModulesAsync(target, target.Database, ct).ConfigureAwait(false)) yield return module;
            hidden = await HiddenAsync(target.Database, ct).ConfigureAwait(false);
        }
        else
        {
            var text = target.IsModule ? await ModuleTextAsync(target, id, ct).ConfigureAwait(false) : null;
            if (text is { Definition: { } definition })
                yield return new ModuleReferences(target, definition, await UsedInAsync(target, definition, text.Value.QuotedIdentifiers, ct).ConfigureAwait(false));
            hidden = text is { Definition: null } ? 1 : 0;
        }
        yield return new ReferencesSearched(hidden, dependencies, everything);
    }

    // Without VIEW DEFINITION the view of dependencies is empty and says nothing about why, so ask before believing it.
    private async Task<(bool Dependencies, bool Everything)> RightsAsync(string database, CancellationToken ct) =>
        (await QueryAsync(database,
            """
            SELECT CAST(ISNULL(HAS_PERMS_BY_NAME('sys.sql_expression_dependencies', 'OBJECT', 'SELECT'), 0) AS bit),
                   CAST(ISNULL(HAS_PERMS_BY_NAME(QUOTENAME(DB_NAME()), 'DATABASE', 'VIEW DEFINITION'), 0) AS bit)
            """,
            r => (r.GetBoolean(0) && r.GetBoolean(1), r.GetBoolean(1)), ct).ConfigureAwait(false))[0];

    // How many modules cannot be read.
    private async Task<int> HiddenAsync(string database, CancellationToken ct) =>
        (await QueryAsync(database, "SELECT COUNT(*) FROM sys.sql_modules WHERE definition IS NULL", r => r.GetInt32(0), ct).ConfigureAwait(false))[0];

    private static string? Text(SqlDataReader r, int column) => r.IsDBNull(column) ? null : r.GetString(column);

    // ── Foreign keys ─────────────────────────────────────────────────────────

    private async Task<List<ObjectReference>> ForeignKeyReferencesAsync(ReferenceObject target, int id, bool inward, CancellationToken ct)
    {
        if (target.Type != "U") return [];
        // A row per column, joined here: STRING_AGG needs SQL Server 2017.
        var rows = await QueryAsync(target.Database,
            $"""
            SELECT fk.object_id, fk.name, f.object_id, fs.name, f.name, fc.name, t.object_id, ts.name, t.name, tc.name
            FROM sys.foreign_keys fk
            JOIN sys.foreign_key_columns k ON k.constraint_object_id = fk.object_id
            JOIN sys.tables f ON f.object_id = fk.parent_object_id
            JOIN sys.schemas fs ON fs.schema_id = f.schema_id
            JOIN sys.columns fc ON fc.object_id = k.parent_object_id AND fc.column_id = k.parent_column_id
            JOIN sys.tables t ON t.object_id = fk.referenced_object_id
            JOIN sys.schemas ts ON ts.schema_id = t.schema_id
            JOIN sys.columns tc ON tc.object_id = k.referenced_object_id AND tc.column_id = k.referenced_column_id
            WHERE {(inward ? "fk.referenced_object_id" : "fk.parent_object_id")} = @id
            ORDER BY fk.object_id, k.constraint_column_id
            """,
            r => (Key: r.GetInt32(0), Name: r.GetString(1),
                From: new ReferenceObject(target.Database, r.GetInt32(2), r.GetString(3), r.GetString(4), "U"), FromColumn: r.GetString(5),
                To: new ReferenceObject(target.Database, r.GetInt32(6), r.GetString(7), r.GetString(8), "U"), ToColumn: r.GetString(9)),
            ct, ("@id", id)).ConfigureAwait(false);
        return [.. rows.GroupBy(r => r.Key).Where(k => target.Column is not { } column || k.Any(r => (inward ? r.ToColumn : r.FromColumn) == column)).Select(columns =>
        {
            var key = columns.First();
            string List(Func<(int, string, ReferenceObject, string FromColumn, ReferenceObject, string ToColumn), string> column) => string.Join(", ", columns.Select(c => SqlName.Quote(column(c))));
            return new ObjectReference(inward ? key.From : key.To, ReferenceGroup.ForeignKeys, ReferenceUsage.ForeignKey, ReferenceSource.Catalog)
            {
                Through = key.Name,
                Column = inward ? key.FromColumn : key.ToColumn,
                Code = $"ALTER TABLE {SqlName.Qualified(key.From.Schema, key.From.Name)}\nADD CONSTRAINT {SqlName.Quote(key.Name)}\nFOREIGN KEY ({List(c => c.FromColumn)})\n"
                    + $"REFERENCES {SqlName.Qualified(key.To.Schema, key.To.Name)} ({List(c => c.ToColumn)});",
            };
        })];
    }

    // ── Triggers and synonyms ────────────────────────────────────────────────

    // A synonym's own text is its target. A name with another database in front is not looked up: ids mean nothing across databases.
    private const string LocalBase = "PARSENAME(sn.base_object_name, 4) IS NULL AND ISNULL(PARSENAME(sn.base_object_name, 3), DB_NAME()) = DB_NAME()";

    private Task<List<ObjectReference>> AttachedToAsync(ReferenceObject target, int id, CancellationToken ct) => QueryAsync(target.Database,
        $"""
        SELECT o.object_id, s.name, o.name, RTRIM(o.type), NULL, CAST(CASE WHEN m.definition IS NULL THEN 1 ELSE 0 END AS bit)
        FROM sys.triggers t
        JOIN sys.objects o ON o.object_id = t.object_id
        JOIN sys.schemas s ON s.schema_id = o.schema_id
        LEFT JOIN sys.sql_modules m ON m.object_id = t.object_id
        WHERE t.parent_class = 1 AND t.parent_id = @id
        UNION ALL
        SELECT sn.object_id, s.name, sn.name, RTRIM(sn.type), sn.base_object_name, CAST(0 AS bit)
        FROM sys.synonyms sn
        JOIN sys.schemas s ON s.schema_id = sn.schema_id
        WHERE {LocalBase} AND OBJECT_ID(sn.base_object_name) = @id
        """,
        r => Attached(new ReferenceObject(target.Database, r.GetInt32(0), r.GetString(1), r.GetString(2), r.GetString(3)), Text(r, 4), r.GetBoolean(5)), ct, ("@id", id));

    private static ObjectReference Attached(ReferenceObject o, string? synonymOf, bool hidden) =>
        new(o, o.Group, synonymOf is null ? ReferenceUsage.TriggerOn : ReferenceUsage.Synonym, ReferenceSource.Catalog)
        {
            Hidden = hidden,
            Code = synonymOf is null ? null : $"CREATE SYNONYM {SqlName.Qualified(o.Schema, o.Name)}\nFOR {synonymOf};",
        };

    private async Task<List<ObjectReference>> AttachesToAsync(ReferenceObject target, int id, CancellationToken ct)
    {
        if (target.Type is "SN")
        {
            return await QueryAsync(target.Database,
                $"""
                SELECT sn.base_object_name, o.object_id, s.name, o.name, RTRIM(o.type), PARSENAME(sn.base_object_name, 4), PARSENAME(sn.base_object_name, 3), PARSENAME(sn.base_object_name, 2), PARSENAME(sn.base_object_name, 1),
                       CAST(CASE WHEN {LocalBase} THEN 1 ELSE 0 END AS bit)
                FROM sys.synonyms sn
                LEFT JOIN sys.objects o ON {LocalBase} AND o.object_id = OBJECT_ID(sn.base_object_name)
                LEFT JOIN sys.schemas s ON s.schema_id = o.schema_id
                WHERE sn.object_id = @id
                """,
                r =>
                {
                    var used = r.IsDBNull(1)
                        ? new ReferenceObject(Text(r, 6) ?? target.Database, null, Text(r, 7), Text(r, 8) ?? r.GetString(0), "")
                        : new ReferenceObject(target.Database, r.GetInt32(1), r.GetString(2), r.GetString(3), r.GetString(4));
                    var group = used.Id is not null ? used.Group : r.GetBoolean(9) ? ReferenceGroup.Missing : ReferenceGroup.Elsewhere;
                    return new ObjectReference(used, group, ReferenceUsage.Synonym, ReferenceSource.Catalog)
                    {
                        Through = Text(r, 5) is { } server ? "on " + server : null,
                        Code = $"CREATE SYNONYM {SqlName.Qualified(target.Schema, target.Name)}\nFOR {r.GetString(0)};",
                    };
                }, ct, ("@id", id)).ConfigureAwait(false);
        }
        if (target.Type is not ("TR" or "TA") || target.IsDatabaseTrigger) return [];
        return await QueryAsync(target.Database,
            """
            SELECT o.object_id, s.name, o.name, RTRIM(o.type)
            FROM sys.triggers t
            JOIN sys.objects o ON o.object_id = t.parent_id
            JOIN sys.schemas s ON s.schema_id = o.schema_id
            WHERE t.object_id = @id
            """,
            r => Attached(new ReferenceObject(target.Database, r.GetInt32(0), r.GetString(1), r.GetString(2), r.GetString(3)), null, false), ct, ("@id", id)).ConfigureAwait(false);
    }

    // ── What the server recorded ─────────────────────────────────────────────

    // referencing_class 1 is an object or a column of one, 12 a DDL trigger of the database. The server leaves the id out when the
    // name is only looked up at run time (EXEC proc, with no schema): it is then what it would find, the module's schema first.
    private const string DependencyRows =
        """
        (SELECT DISTINCT d.referencing_class, d.referencing_id, d.referencing_minor_id, d.referenced_server_name, d.referenced_database_name, d.referenced_schema_name, d.referenced_entity_name,
                COALESCE(d.referenced_id, late.object_id) AS referenced_id
         FROM sys.sql_expression_dependencies d
         LEFT JOIN sys.objects ro ON d.referencing_class = 1 AND ro.object_id = d.referencing_id
         OUTER APPLY (SELECT TOP (1) x.object_id
                      FROM sys.objects x JOIN sys.schemas xs ON xs.schema_id = x.schema_id
                      WHERE d.referenced_id IS NULL AND d.referenced_server_name IS NULL AND ISNULL(d.referenced_database_name, DB_NAME()) = DB_NAME() AND x.name = d.referenced_entity_name
                        AND (xs.name = d.referenced_schema_name OR (NULLIF(d.referenced_schema_name, '') IS NULL AND (x.schema_id = ro.schema_id OR xs.name = 'dbo')))
                      ORDER BY CASE WHEN x.schema_id = ro.schema_id THEN 0 ELSE 1 END) late
         WHERE d.referencing_class IN (1, 12) AND d.referenced_class = 1)
        """;

    private const string ConstraintText = "COALESCE(ck.definition, df.definition, cc.definition)";

    private const string ConstraintJoins =
        """
        LEFT JOIN sys.check_constraints ck ON r.referencing_class = 1 AND ck.object_id = r.referencing_id
        LEFT JOIN sys.default_constraints df ON r.referencing_class = 1 AND df.object_id = r.referencing_id
        LEFT JOIN sys.computed_columns cc ON r.referencing_class = 1 AND r.referencing_minor_id > 0 AND cc.object_id = r.referencing_id AND cc.column_id = r.referencing_minor_id
        """;

    private async Task<List<ObjectReference>> DependentsAsync(ReferenceObject target, int id, CancellationToken ct) =>
        [.. (await QueryAsync(target.Database,
            $"""
            SELECT r.referencing_id, s.name, COALESCE(o.name, t.name), RTRIM(COALESCE(o.type, t.type)), p.object_id, ps.name, p.name, RTRIM(p.type), cc.name, {ConstraintText},
                   CAST(CASE WHEN m.object_id IS NOT NULL AND m.definition IS NULL THEN 1 ELSE 0 END AS bit)
            FROM {DependencyRows} r
            LEFT JOIN sys.objects o ON r.referencing_class = 1 AND o.object_id = r.referencing_id
            LEFT JOIN sys.schemas s ON s.schema_id = o.schema_id
            LEFT JOIN sys.triggers t ON r.referencing_class = 12 AND t.object_id = r.referencing_id
            LEFT JOIN sys.objects p ON p.object_id = o.parent_object_id AND o.parent_object_id <> 0
            LEFT JOIN sys.schemas ps ON ps.schema_id = p.schema_id
            LEFT JOIN sys.sql_modules m ON m.object_id = r.referencing_id
            {ConstraintJoins}
            WHERE r.referenced_id = @id AND COALESCE(o.name, t.name) IS NOT NULL
            """,
            r =>
            {
                var from = new ReferenceObject(target.Database, r.GetInt32(0), Text(r, 1), r.GetString(2), r.GetString(3));
                var parent = r.IsDBNull(4) ? null : new ReferenceObject(target.Database, r.GetInt32(4), r.GetString(5), r.GetString(6), r.GetString(7));
                return OfExpression(from, parent, Text(r, 8), Text(r, 9)) is { } made
                    ? new ObjectReference(made.On, made.Group, made.Usage, ReferenceSource.Catalog) { Through = made.Through, Code = made.Code }
                    : new ObjectReference(from, from.Group, ReferenceUsage.Unknown, ReferenceSource.Catalog) { Hidden = r.GetBoolean(10) };
            }, ct, ("@id", id)).ConfigureAwait(false))
            // A table's own check constraints and computed columns name the table they are part of, which is no news.
            .Where(r => r.Through is null || r.Object.Id != id)];

    private async Task<List<ObjectReference>> DependenciesAsync(ReferenceObject target, int id, CancellationToken ct) =>
        [.. (await QueryAsync(target.Database,
            $"""
            SELECT r.referenced_id, os.name, o.name, RTRIM(o.type), r.referenced_server_name, r.referenced_database_name, r.referenced_schema_name, r.referenced_entity_name,
                   ro.name, RTRIM(ro.type), cc.name, {ConstraintText}, CAST(CASE WHEN ISNULL(r.referenced_database_name, DB_NAME()) = DB_NAME() AND r.referenced_server_name IS NULL THEN 1 ELSE 0 END AS bit)
            FROM {DependencyRows} r
            LEFT JOIN sys.objects o ON o.object_id = r.referenced_id AND r.referenced_server_name IS NULL AND ISNULL(r.referenced_database_name, DB_NAME()) = DB_NAME()
            LEFT JOIN sys.schemas os ON os.schema_id = o.schema_id
            LEFT JOIN sys.objects ro ON r.referencing_class = 1 AND ro.object_id = r.referencing_id
            {ConstraintJoins}
            WHERE r.referencing_class = @class AND (r.referencing_id = @id OR (r.referencing_class = 1 AND ro.type IN ('C', 'D') AND ro.parent_object_id = @id))
            """,
            r =>
            {
                var here = r.GetBoolean(12);
                var used = r.IsDBNull(3)
                    ? new ReferenceObject(Text(r, 5) ?? target.Database, null, Text(r, 6), r.GetString(7), "")
                    : new ReferenceObject(target.Database, r.GetInt32(0), r.GetString(1), r.GetString(2), r.GetString(3));
                var made = r.IsDBNull(8) ? null : OfExpression(new ReferenceObject(target.Database, null, target.Schema, r.GetString(8), r.GetString(9)), target, Text(r, 10), Text(r, 11));
                return new ObjectReference(used, used.Id is not null ? used.Group : here ? ReferenceGroup.Missing : ReferenceGroup.Elsewhere, made?.Usage ?? ReferenceUsage.Unknown, ReferenceSource.Catalog)
                {
                    Through = made?.Through ?? (Text(r, 4) is { } server ? "on " + server : null),
                    Code = made?.Code,
                };
            }, ct, ("@id", id), ("@class", target.IsDatabaseTrigger ? 12 : 1)).ConfigureAwait(false))
            // A trigger's two tables that are not tables.
            .Where(r => !(r is { Group: ReferenceGroup.Missing, Object.Schema: null } && r.Object.Name.ToUpperInvariant() is ("INSERTED" or "DELETED")))
            .Where(r => r.Object.Id != id || r.Code is null)];

    private sealed record Expression(ReferenceObject On, ReferenceGroup Group, ReferenceUsage Usage, string Through, string Code);

    // A constraint or a computed column refers in the name of its table, which is what can be opened; null for a module.
    private static Expression? OfExpression(ReferenceObject from, ReferenceObject? parent, string? column, string? text)
    {
        if (column is not null) return new Expression(parent ?? from, ReferenceGroup.Tables, ReferenceUsage.ComputedColumn, column, $"{SqlName.Quote(column)} AS {text}");
        if (parent is null || from.Type is not ("C" or "D")) return null;
        return new Expression(parent, ReferenceGroup.Constraints, ReferenceUsage.Constraint, from.Name, $"CONSTRAINT {SqlName.Quote(from.Name)}\n{(from.Type == "C" ? "CHECK" : "DEFAULT")} {text}");
    }

    // ── Columns ──────────────────────────────────────────────────────────────

    private const string ColumnIdSql = "(SELECT column_id FROM sys.columns WHERE object_id = @id AND name = @column)";

    // The constraints and computed columns whose expressions name the column; or, the other way, what a computed column is made of.
    private async Task<List<ObjectReference>> ColumnExpressionsAsync(ReferenceObject target, int id, string column, bool inward, CancellationToken ct)
    {
        var table = target with { Column = null };
        if (!inward)
        {
            return await QueryAsync(target.Database,
                $"""
                SELECT c.name, cc.definition
                FROM sys.sql_expression_dependencies d
                JOIN sys.columns c ON c.object_id = d.referenced_id AND c.column_id = d.referenced_minor_id
                JOIN sys.computed_columns cc ON cc.object_id = d.referencing_id AND cc.column_id = d.referencing_minor_id
                WHERE d.referencing_class = 1 AND d.referencing_id = @id AND d.referencing_minor_id = {ColumnIdSql} AND d.referenced_id = @id AND d.referenced_minor_id > 0
                """,
                r => new ObjectReference(table, ReferenceGroup.Tables, ReferenceUsage.ComputedColumn, ReferenceSource.Catalog) { Through = r.GetString(0), Code = $"{SqlName.Quote(column)} AS {Text(r, 1)}" },
                ct, ("@id", id), ("@column", column)).ConfigureAwait(false);
        }
        // A default belongs to its column and does not name it.
        return await QueryAsync(target.Database,
            $"""
            SELECT o.object_id, s.name, o.name, RTRIM(o.type), cc.name, {ConstraintText}
            FROM (SELECT DISTINCT referencing_class, referencing_id, referencing_minor_id FROM sys.sql_expression_dependencies
                  WHERE referencing_class = 1 AND referenced_class = 1 AND referenced_id = @id AND referenced_minor_id = {ColumnIdSql}
                  UNION SELECT 1, object_id, 0 FROM sys.default_constraints WHERE parent_object_id = @id AND parent_column_id = {ColumnIdSql}) r
            JOIN sys.objects o ON o.object_id = r.referencing_id
            JOIN sys.schemas s ON s.schema_id = o.schema_id
            {ConstraintJoins}
            WHERE o.type IN ('C', 'D') OR cc.name IS NOT NULL
            """,
            r =>
            {
                var made = OfExpression(new ReferenceObject(target.Database, r.GetInt32(0), Text(r, 1), r.GetString(2), r.GetString(3)), table, Text(r, 4), Text(r, 5))!;
                return new ObjectReference(made.On, made.Group, made.Usage, ReferenceSource.Catalog) { Through = made.Through, Code = made.Code };
            }, ct, ("@id", id), ("@column", column)).ConfigureAwait(false);
    }

    private async Task<List<ObjectReference>> IndexesAsync(ReferenceObject target, int id, string column, CancellationToken ct)
    {
        var rows = await QueryAsync(target.Database,
            $"""
            SELECT i.index_id, i.name, i.is_unique, i.is_primary_key, i.is_unique_constraint, i.type_desc, i.filter_definition, c.name, ic.is_included_column, ic.is_descending_key
            FROM sys.indexes i
            JOIN sys.index_columns ic ON ic.object_id = i.object_id AND ic.index_id = i.index_id
            JOIN sys.columns c ON c.object_id = ic.object_id AND c.column_id = ic.column_id
            WHERE i.object_id = @id AND i.name IS NOT NULL
              AND EXISTS (SELECT 1 FROM sys.index_columns x WHERE x.object_id = i.object_id AND x.index_id = i.index_id AND x.column_id = {ColumnIdSql})
            ORDER BY i.index_id, ic.is_included_column, ic.key_ordinal, ic.index_column_id
            """,
            r => (Id: r.GetInt32(0), Name: r.GetString(1), Unique: r.GetBoolean(2), Key: r.GetBoolean(3) ? "PRIMARY KEY" : r.GetBoolean(4) ? "UNIQUE" : null, Kind: r.GetString(5), Filter: Text(r, 6),
                Column: r.GetString(7), Included: r.GetBoolean(8), Descending: r.GetBoolean(9)),
            ct, ("@id", id), ("@column", column)).ConfigureAwait(false);
        return [.. rows.GroupBy(r => r.Id).Select(columns =>
        {
            var index = columns.First();
            var table = SqlName.Qualified(target.Schema, target.Name);
            var key = string.Join(", ", columns.Where(c => !c.Included).Select(c => SqlName.Quote(c.Column) + (c.Descending ? " DESC" : "")));
            var included = string.Join(", ", columns.Where(c => c.Included).Select(c => SqlName.Quote(c.Column)));
            // A columnstore has no key: its columns are all included.
            var list = key.Length == 0 ? $"({included})" : $"({key})" + (included.Length > 0 ? $"\nINCLUDE ({included})" : "");
            return new ObjectReference(target with { Column = null }, ReferenceGroup.Indexes, columns.Any(c => c.Included && c.Column == column) ? ReferenceUsage.Included : ReferenceUsage.Index, ReferenceSource.Catalog)
            {
                Through = index.Name,
                Code = index.Key is { } constraint
                    ? $"ALTER TABLE {table}\nADD CONSTRAINT {SqlName.Quote(index.Name)}\n{constraint} {index.Kind} {list};"
                    : $"CREATE {(index.Unique ? "UNIQUE " : "")}{index.Kind} INDEX {SqlName.Quote(index.Name)}\nON {table} {list}{(index.Filter is { } filter ? "\nWHERE " + filter : "")};",
            };
        })];
    }

    // ── Other databases ──────────────────────────────────────────────────────

    /// <summary>
    /// What refers to <paramref name="target"/> from the other databases of its server, one database at a time: a
    /// <see cref="SearchingDatabase"/> for each, then its <see cref="CatalogReferences"/> and <see cref="ModuleReferences"/>, and one
    /// <see cref="ReferencesSearched"/> for all of them at the end. One that cannot be searched is named there and does not stop the rest.
    /// </summary>
    /// <param name="target">The object or column, from <see cref="FindReferenceTargetAsync"/>.</param>
    /// <param name="ct">Stops the search.</param>
    public async IAsyncEnumerable<ReferenceEvent> FindReferencesElsewhereAsync(ReferenceObject target, [EnumeratorCancellation] CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(target);
        // Nothing of a user's refers to anything from the last two.
        var databases = await QueryAsync(target.Database,
            """
            SELECT name, CAST(CASE WHEN state = 0 AND HAS_DBACCESS(name) = 1 THEN 1 ELSE 0 END AS bit)
            FROM sys.databases WHERE database_id <> DB_ID() AND name NOT IN ('model', 'tempdb') ORDER BY name
            """,
            r => (Name: r.GetString(0), Open: r.GetBoolean(1)), ct).ConfigureAwait(false);
        var open = databases.Where(d => d.Open).Select(d => d.Name).ToList();
        var unsearched = databases.Where(d => !d.Open).Select(d => d.Name).ToList();
        var (hidden, dependencies, everything) = (0, true, true);
        for (var i = 0; i < open.Count; i++)
        {
            yield return new SearchingDatabase(open[i], i + 1, open.Count);
            var events = OneDatabaseAsync(target, open[i], ct).GetAsyncEnumerator(ct);
            await using var _ = events.ConfigureAwait(false);
            while (true)
            {
                try
                {
                    if (!await events.MoveNextAsync().ConfigureAwait(false)) break;
                }
                // Gone since it was listed, or a replica that is not read from.
                catch (SqlException) when (!ct.IsCancellationRequested)
                {
                    unsearched.Add(open[i]);
                    break;
                }
                if (events.Current is ReferencesSearched end) (hidden, dependencies, everything) = (hidden + end.Hidden, dependencies && end.DependenciesReadable, everything && end.SeesAllObjects);
                else yield return events.Current;
            }
        }
        yield return new ReferencesSearched(hidden, dependencies, everything) { Unsearched = [.. unsearched.Order(StringComparer.OrdinalIgnoreCase)] };
    }

    private async IAsyncEnumerable<ReferenceEvent> OneDatabaseAsync(ReferenceObject target, string database, [EnumeratorCancellation] CancellationToken ct)
    {
        var (dependencies, everything) = await RightsAsync(database, ct).ConfigureAwait(false);
        var known = await SynonymsAsync(target, database, ct).ConfigureAwait(false);
        // It says which modules name the table, not which name the column: for that there is only the text.
        if (dependencies && target.Column is null)
        {
            known.AddRange(await QueryAsync(database,
                """
                SELECT DISTINCT d.referencing_id, s.name, COALESCE(o.name, t.name), RTRIM(COALESCE(o.type, t.type)), CAST(CASE WHEN m.object_id IS NOT NULL AND m.definition IS NULL THEN 1 ELSE 0 END AS bit)
                FROM sys.sql_expression_dependencies d
                LEFT JOIN sys.objects o ON d.referencing_class = 1 AND o.object_id = d.referencing_id
                LEFT JOIN sys.schemas s ON s.schema_id = o.schema_id
                LEFT JOIN sys.triggers t ON d.referencing_class = 12 AND t.object_id = d.referencing_id
                LEFT JOIN sys.sql_modules m ON m.object_id = d.referencing_id
                WHERE d.referencing_class IN (1, 12) AND d.referenced_class = 1 AND d.referenced_server_name IS NULL AND d.referenced_database_name = @database AND d.referenced_entity_name = @name
                  AND ISNULL(NULLIF(d.referenced_schema_name, ''), 'dbo') = @schema AND COALESCE(o.name, t.name) IS NOT NULL
                """,
                r =>
                {
                    var from = new ReferenceObject(database, r.GetInt32(0), Text(r, 1), r.GetString(2), r.GetString(3));
                    return new ObjectReference(from, from.Group, ReferenceUsage.Unknown, ReferenceSource.Catalog) { Hidden = r.GetBoolean(4) };
                }, ct, ("@database", target.Database), ("@name", target.Name), ("@schema", target.Schema ?? "dbo")).ConfigureAwait(false));
        }
        if (known.Count > 0) yield return new CatalogReferences(known);
        await foreach (var module in ScanModulesAsync(target, database, ct).ConfigureAwait(false)) yield return module;
        yield return new ReferencesSearched(await HiddenAsync(database, ct).ConfigureAwait(false), dependencies, everything);
    }

    // The synonyms of `database` that stand for the target.
    private async Task<List<ObjectReference>> SynonymsAsync(ReferenceObject target, string database, CancellationToken ct) =>
        await QueryAsync(database,
            """
            SELECT sn.object_id, s.name, sn.name, sn.base_object_name
            FROM sys.synonyms sn JOIN sys.schemas s ON s.schema_id = sn.schema_id
            WHERE PARSENAME(sn.base_object_name, 4) IS NULL AND ISNULL(PARSENAME(sn.base_object_name, 3), DB_NAME()) = @database
              AND ISNULL(PARSENAME(sn.base_object_name, 2), 'dbo') = @schema AND PARSENAME(sn.base_object_name, 1) = @name
            """,
            r => Attached(new ReferenceObject(database, r.GetInt32(0), r.GetString(1), r.GetString(2), "SN"), r.GetString(3), false),
            ct, ("@database", target.Database), ("@schema", target.Schema ?? "dbo"), ("@name", target.Name)).ConfigureAwait(false);

    // ── What the text says ───────────────────────────────────────────────────

    private async Task<(string? Definition, bool QuotedIdentifiers)?> ModuleTextAsync(ReferenceObject target, int id, CancellationToken ct)
    {
        var rows = await QueryAsync(target.Database, "SELECT definition, uses_quoted_identifier FROM sys.sql_modules WHERE object_id = @id",
            r => (Text(r, 0), r.IsDBNull(1) || r.GetBoolean(1)), ct, ("@id", id)).ConfigureAwait(false);
        return rows.Count > 0 ? rows[0] : null;
    }

    // Reads through the modules of `database`, the target's own or another, for what refers to it.
    private async IAsyncEnumerable<ModuleReferences> ScanModulesAsync(ReferenceObject target, string database, [EnumeratorCancellation] CancellationToken ct)
    {
        var home = Same(database, target.Database);
        Func<ReferenceObject, string, bool, List<ObjectReference>> read;
        string[] synonyms = [];
        if (target.Column is { } column)
        {
            // A synonym has no columns of its own, so what goes through one is about the table.
            var stands = (await SynonymsAsync(target, database, ct).ConfigureAwait(false)).Select(r => (r.Object.Schema!, r.Object.Name)).ToList();
            synonyms = [.. stands.Select(s => s.Name)];
            var tables = new Dictionary<string, Dictionary<(string, string), bool>>(StringComparer.OrdinalIgnoreCase) { [database] = await TablesAsync(database, column, ct).ConfigureAwait(false) };
            if (!home) tables[target.Database] = await TablesAsync(target.Database, column, ct).ConfigureAwait(false);
            read = (module, text, quoted) => ColumnsIn(module, text, quoted, target, column, tables, stands);
        }
        else
        {
            // Two schemas can have the name, and a name without one is the module's own schema's first.
            var schemas = await QueryAsync(target.Database, $"SELECT s.name FROM sys.objects o JOIN sys.schemas s ON s.schema_id = o.schema_id WHERE o.name = @name AND o.type IN ({ReferableTypes})",
                r => r.GetString(0), ct, ("@name", target.Name)).ConfigureAwait(false);
            read = (module, text, quoted) =>
            [
                .. ModuleNames.Find(text, target.Name, quoted)
                    .Select(use => (Use: use, Source: Meant(use, module, target, schemas)))
                    .Where(m => m.Source is not null)
                    .Select(m => new ObjectReference(module, m.Source == ReferenceSource.Possible ? ReferenceGroup.Possible : module.Group, m.Use.Usage, m.Source!.Value) { Line = m.Use.Line, At = m.Use.At }),
            ];
        }

        var written = new List<string>();
        string Has(string name)
        {
            var first = written.Count;
            written.AddRange(ModuleNames.Written(name));
            return "(" + string.Join(" OR ", Enumerable.Range(first, written.Count - first).Select(i => $"CHARINDEX(@n{i}, m.definition) > 0")) + ")";
        }
        // From outside, the name has the database's in front of it.
        var names = string.Join(" OR ", synonyms.Distinct(StringComparer.OrdinalIgnoreCase).Select(Has).Prepend(home ? Has(target.Name) : $"({Has(target.Name)} AND {Has(target.Database)})"));
        await using var connection = await OpenAsync(database, ct).ConfigureAwait(false);
        await using var command = new SqlCommand(
            $"""
            SELECT m.object_id, s.name, COALESCE(o.name, t.name), RTRIM(COALESCE(o.type, t.type)), m.definition, m.uses_quoted_identifier
            FROM sys.sql_modules m
            LEFT JOIN sys.objects o ON o.object_id = m.object_id
            LEFT JOIN sys.schemas s ON s.schema_id = o.schema_id
            LEFT JOIN sys.triggers t ON t.object_id = m.object_id AND t.parent_class = 0
            WHERE COALESCE(o.name, t.name) IS NOT NULL AND ISNULL(o.is_ms_shipped, t.is_ms_shipped) = 0
              AND ({names})
            """, connection)
        {
            // Every module of a large database is looked through: it takes what it takes, and the user can stop it.
            CommandTimeout = 0,
        };
        for (var i = 0; i < written.Count; i++) command.Parameters.AddWithValue("@n" + i, written[i]);
        await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            var module = new ReferenceObject(database, reader.GetInt32(0), Text(reader, 1), reader.GetString(2), reader.GetString(3));
            var text = reader.GetString(4);
            var references = read(module, text, reader.GetBoolean(5));
            if (references.Count > 0) yield return new ModuleReferences(module, text, references);
        }
    }

    // Every table, view and function with columns, and whether it has one called `column`.
    private async Task<Dictionary<(string, string), bool>> TablesAsync(string database, string column, CancellationToken ct) =>
        (await QueryAsync(database,
            """
            SELECT s.name, o.name, CAST(CASE WHEN c.object_id IS NULL THEN 0 ELSE 1 END AS bit)
            FROM sys.objects o
            JOIN sys.schemas s ON s.schema_id = o.schema_id
            LEFT JOIN sys.columns c ON c.object_id = o.object_id AND c.name = @column
            WHERE o.type IN ('U', 'V', 'IF', 'TF', 'FT')
            """,
            r => (Name: (r.GetString(0).ToUpperInvariant(), r.GetString(1).ToUpperInvariant()), Has: r.GetBoolean(2)), ct, ("@column", column)).ConfigureAwait(false))
            // Names that differ in case only, in a database that tells them apart.
            .DistinctBy(t => t.Name).ToDictionary(t => t.Name, t => t.Has);

    private static List<ObjectReference> ColumnsIn(ReferenceObject module, string text, bool quotedIdentifiers, ReferenceObject target, string column,
        Dictionary<string, Dictionary<(string, string), bool>> tables, List<(string Schema, string Name)> synonyms)
    {
        ColumnOwner Owner(string? server, string? database, string? schema, string name)
        {
            if (server is not null || !tables.TryGetValue(database ?? module.Database, out var known)) return ColumnOwner.Unknown;
            var upper = name.ToUpperInvariant();
            var here = Same(database ?? module.Database, module.Database);
            bool There(string s) => known.ContainsKey((s.ToUpperInvariant(), upper)) || (here && synonyms.Contains((s, name)));
            schema ??= here && database is null && module.Schema is { } own && There(own) ? own : "dbo";
            if (Same(database ?? module.Database, target.Database) && Same(schema, target.Schema) && Same(name, target.Name)) return ColumnOwner.Target;
            if (here && synonyms.Any(s => Same(s.Schema, schema) && Same(s.Name, name))) return ColumnOwner.Target;
            return known.TryGetValue((schema.ToUpperInvariant(), upper), out var has) ? has ? ColumnOwner.Has : ColumnOwner.HasNot : ColumnOwner.Unknown;
        }
        return
        [
            .. ModuleNames.FindColumn(text, column, Owner, quotedIdentifiers).Select(u => new ObjectReference(module,
                u.Source == ReferenceSource.Possible ? ReferenceGroup.Possible : u.All ? ReferenceGroup.AllColumns : module.Group, u.Usage, u.Source) { Line = u.Line, At = u.At }),
        ];
    }

    /// <summary>How sure it is that <paramref name="use"/> in <paramref name="module"/> is <paramref name="target"/>; null when it is something else.</summary>
    internal static ReferenceSource? Meant(NameUse use, ReferenceObject module, ReferenceObject target, IReadOnlyCollection<string> schemas)
    {
        if (use.Server is not null || !Same(use.Database ?? module.Database, target.Database)) return null;
        if (use.Schema is not null) return Same(use.Schema, target.Schema) ? use.Source : null;
        if (use.Source == ReferenceSource.Possible) return use.Source;
        // Shop..Orders, from another database: the module's own schema is not one of Shop's.
        if (!Same(module.Database, target.Database)) return Same(target.Schema, "dbo") ? use.Source : null;
        var found = schemas.FirstOrDefault(s => Same(s, module.Schema)) ?? schemas.FirstOrDefault(s => Same(s, "dbo"));
        if (found is not null) return Same(found, target.Schema) ? use.Source : null;
        // In neither schema, so it depends on who runs it. The catalog has said so if the code means it; a string nobody can say.
        return use.Source == ReferenceSource.Dynamic ? ReferenceSource.Possible : null;
    }

    private async Task<List<ObjectReference>> UsedInAsync(ReferenceObject module, string text, bool quotedIdentifiers, CancellationToken ct)
    {
        var uses = ModuleNames.Find(text, quotedIdentifiers: quotedIdentifiers).Where(u => u.Server is null).ToList();
        var found = new List<ObjectReference>();
        foreach (var database in uses.GroupBy(u => u.Database is { } named && !Same(named, module.Database) ? named : module.Database, StringComparer.OrdinalIgnoreCase))
        {
            var home = Same(database.Key, module.Database);
            var objects = await ResolvedAsync(database.Key, home ? module.Schema ?? "dbo" : "dbo", home, [.. database.Select(u => (u.Schema, u.Name)).Distinct()], ct).ConfigureAwait(false);
            found.AddRange(database.Where(u => objects.ContainsKey((u.Schema, u.Name))).Select(u =>
            {
                var used = objects[(u.Schema, u.Name)];
                return new ObjectReference(used, home ? used.Group : ReferenceGroup.Elsewhere, u.Usage, u.Source) { Line = u.Line, At = u.At };
            }));
        }
        return found;
    }

    // The catalog names what is in other databases without saying what it is; those that can be opened do.
    private async Task<List<ObjectReference>> LookedUpElsewhereAsync(ReferenceObject target, List<ObjectReference> known, CancellationToken ct)
    {
        // Through says "on" which linked server.
        bool Far(ObjectReference r) => r is { Group: ReferenceGroup.Elsewhere, Object.Id: null, Through: null };
        var objects = new Dictionary<(string, string?, string), ReferenceObject>();
        foreach (var database in known.Where(Far).GroupBy(r => r.Object.Database, StringComparer.OrdinalIgnoreCase))
            foreach (var (name, o) in await ResolvedAsync(database.Key, "dbo", home: false, [.. database.Select(r => (NullIfEmpty(r.Object.Schema), r.Object.Name)).Distinct()], ct).ConfigureAwait(false))
                objects[(database.Key.ToUpperInvariant(), name.Schema, name.Name)] = o;
        return [.. known.Select(r => Far(r) && objects.TryGetValue((r.Object.Database.ToUpperInvariant(), NullIfEmpty(r.Object.Schema), r.Object.Name), out var o) ? r with { Object = o } : r)];
    }

    private static string? NullIfEmpty(string? text) => text is { Length: > 0 } ? text : null;

    private static bool Same(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    // The objects some names stand for, where one with no schema is that of `schema` or of dbo. Another database may be closed to this sign-in, and then nothing is found.
    private async Task<Dictionary<(string? Schema, string Name), ReferenceObject>> ResolvedAsync(string database, string schema, bool home, IReadOnlyList<(string? Schema, string Name)> names, CancellationToken ct)
    {
        var found = new Dictionary<(string?, string), ReferenceObject>();
        // Two parameters for each name, of the 2,100 a command can have.
        foreach (var some in names.Chunk(1000))
        {
            var parameters = some.SelectMany((n, i) => new (string, object)[] { ("@s" + i, (object?)n.Schema ?? DBNull.Value), ("@n" + i, n.Name) }).Append(("@home", schema)).ToArray();
            try
            {
                var rows = await QueryAsync(database,
                    $"""
                    SELECT v.i, o.object_id, o.sch, o.name, RTRIM(o.type)
                    FROM (VALUES {string.Join(", ", some.Select((_, i) => $"({i}, CAST(@s{i} AS nvarchar(128)), @n{i})"))}) v (i, s, n)
                    CROSS APPLY (SELECT TOP (1) x.object_id, s.name AS sch, x.name, x.type
                                 FROM sys.objects x JOIN sys.schemas s ON s.schema_id = x.schema_id
                                 WHERE x.name = v.n AND x.type IN ({ReferableTypes}) AND (s.name = v.s OR (v.s IS NULL AND s.name IN (@home, 'dbo')))
                                 ORDER BY CASE WHEN s.name = @home THEN 0 ELSE 1 END) o
                    """,
                    r => (Name: some[r.GetInt32(0)], Object: new ReferenceObject(database, r.GetInt32(1), r.GetString(2), r.GetString(3), r.GetString(4))),
                    ct, parameters).ConfigureAwait(false);
                foreach (var row in rows) found[row.Name] = row.Object;
            }
            catch (SqlException) when (!home && !ct.IsCancellationRequested)
            {
                break;
            }
        }
        return found;
    }
}
