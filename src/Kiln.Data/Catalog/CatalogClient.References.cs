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
    /// <param name="ct">Cancels the read.</param>
    /// <exception cref="InvalidOperationException">There is no such object, or this sign-in is not shown it.</exception>
    public async Task<ReferenceObject> FindReferenceTargetAsync(string database, string? schema, string name, CancellationToken ct = default)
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
        return found.Count > 0 ? found[0] : throw new InvalidOperationException($"Nothing called {SqlName.Qualified(schema, name)} in {database}.");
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
        // Without VIEW DEFINITION the view of dependencies is empty and says nothing about why, so ask before believing it.
        var (dependencies, everything) = (await QueryAsync(target.Database,
            """
            SELECT CAST(ISNULL(HAS_PERMS_BY_NAME('sys.sql_expression_dependencies', 'OBJECT', 'SELECT'), 0) AS bit),
                   CAST(ISNULL(HAS_PERMS_BY_NAME(QUOTENAME(DB_NAME()), 'DATABASE', 'VIEW DEFINITION'), 0) AS bit)
            """,
            r => (Dependencies: r.GetBoolean(0) && r.GetBoolean(1), Everything: r.GetBoolean(1)), ct).ConfigureAwait(false))[0];

        var known = new List<ObjectReference>();
        known.AddRange(await ForeignKeyReferencesAsync(target, id, inward, ct).ConfigureAwait(false));
        known.AddRange(inward ? await AttachedToAsync(target, id, ct).ConfigureAwait(false) : await AttachesToAsync(target, id, ct).ConfigureAwait(false));
        if (dependencies)
            known.AddRange(inward ? await DependentsAsync(target, id, ct).ConfigureAwait(false) : await DependenciesAsync(target, id, ct).ConfigureAwait(false));
        // An object that names another in two ways (Orders, dbo.Orders) has a row for each.
        yield return new CatalogReferences([.. known.Distinct()]);

        int hidden;
        if (inward)
        {
            await foreach (var module in ScanModulesAsync(target, ct).ConfigureAwait(false)) yield return module;
            hidden = (await QueryAsync(target.Database, "SELECT COUNT(*) FROM sys.sql_modules WHERE definition IS NULL", r => r.GetInt32(0), ct).ConfigureAwait(false))[0];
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
        return [.. rows.GroupBy(r => r.Key).Select(columns =>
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

    // ── What the text says ───────────────────────────────────────────────────

    private async Task<(string? Definition, bool QuotedIdentifiers)?> ModuleTextAsync(ReferenceObject target, int id, CancellationToken ct)
    {
        var rows = await QueryAsync(target.Database, "SELECT definition, uses_quoted_identifier FROM sys.sql_modules WHERE object_id = @id",
            r => (Text(r, 0), r.IsDBNull(1) || r.GetBoolean(1)), ct, ("@id", id)).ConfigureAwait(false);
        return rows.Count > 0 ? rows[0] : null;
    }

    private async IAsyncEnumerable<ModuleReferences> ScanModulesAsync(ReferenceObject target, [EnumeratorCancellation] CancellationToken ct)
    {
        // Two schemas can have the name, and a name without one is the module's own schema's first.
        var schemas = await QueryAsync(target.Database, $"SELECT s.name FROM sys.objects o JOIN sys.schemas s ON s.schema_id = o.schema_id WHERE o.name = @name AND o.type IN ({ReferableTypes})",
            r => r.GetString(0), ct, ("@name", target.Name)).ConfigureAwait(false);

        var written = ModuleNames.Written(target.Name);
        await using var connection = await OpenAsync(target.Database, ct).ConfigureAwait(false);
        await using var command = new SqlCommand(
            $"""
            SELECT m.object_id, s.name, COALESCE(o.name, t.name), RTRIM(COALESCE(o.type, t.type)), m.definition, m.uses_quoted_identifier
            FROM sys.sql_modules m
            LEFT JOIN sys.objects o ON o.object_id = m.object_id
            LEFT JOIN sys.schemas s ON s.schema_id = o.schema_id
            LEFT JOIN sys.triggers t ON t.object_id = m.object_id AND t.parent_class = 0
            WHERE COALESCE(o.name, t.name) IS NOT NULL AND ISNULL(o.is_ms_shipped, t.is_ms_shipped) = 0
              AND ({string.Join(" OR ", written.Select((_, i) => $"CHARINDEX(@n{i}, m.definition) > 0"))})
            """, connection)
        {
            // Every module of a large database is looked through: it takes what it takes, and the user can stop it.
            CommandTimeout = 0,
        };
        for (var i = 0; i < written.Length; i++) command.Parameters.AddWithValue("@n" + i, written[i]);
        await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            var module = new ReferenceObject(target.Database, reader.GetInt32(0), Text(reader, 1), reader.GetString(2), reader.GetString(3));
            var text = reader.GetString(4);
            var references = ModuleNames.Find(text, target.Name, reader.GetBoolean(5))
                .Select(use => (Use: use, Source: Meant(use, module, target, schemas)))
                .Where(m => m.Source is not null)
                .Select(m => new ObjectReference(module, m.Source == ReferenceSource.Possible ? ReferenceGroup.Possible : module.Group, m.Use.Usage, m.Source!.Value) { Line = m.Use.Line, At = m.Use.At })
                .ToList();
            if (references.Count > 0) yield return new ModuleReferences(module, text, references);
        }
    }

    /// <summary>How sure it is that <paramref name="use"/> in <paramref name="module"/> is <paramref name="target"/>; null when it is something else.</summary>
    internal static ReferenceSource? Meant(NameUse use, ReferenceObject module, ReferenceObject target, IReadOnlyCollection<string> schemas)
    {
        static bool Same(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        if (use.Server is not null || (use.Database is not null && !Same(use.Database, target.Database))) return null;
        if (use.Schema is not null) return Same(use.Schema, target.Schema) ? use.Source : null;
        if (use.Source == ReferenceSource.Possible) return use.Source;
        var found = schemas.FirstOrDefault(s => Same(s, module.Schema)) ?? schemas.FirstOrDefault(s => Same(s, "dbo"));
        if (found is not null) return Same(found, target.Schema) ? use.Source : null;
        // In neither schema, so it depends on who runs it. The catalog has said so if the code means it; a string nobody can say.
        return use.Source == ReferenceSource.Dynamic ? ReferenceSource.Possible : null;
    }

    private async Task<List<ObjectReference>> UsedInAsync(ReferenceObject module, string text, bool quotedIdentifiers, CancellationToken ct)
    {
        var uses = ModuleNames.Find(text, quotedIdentifiers: quotedIdentifiers)
            .Where(u => u.Server is null && (u.Database is null || string.Equals(u.Database, module.Database, StringComparison.OrdinalIgnoreCase))).ToList();
        var names = uses.Select(u => (u.Schema, u.Name)).Distinct().ToList();
        var found = new Dictionary<(string?, string), ReferenceObject>();
        // Two parameters for each name, of the 2,100 a command can have.
        foreach (var some in names.Chunk(1000))
        {
            var parameters = some.SelectMany((n, i) => new (string, object)[] { ("@s" + i, (object?)n.Schema ?? DBNull.Value), ("@n" + i, n.Name) }).Append(("@home", module.Schema ?? "dbo")).ToArray();
            var rows = await QueryAsync(module.Database,
                $"""
                SELECT v.i, o.object_id, o.sch, o.name, RTRIM(o.type)
                FROM (VALUES {string.Join(", ", some.Select((_, i) => $"({i}, CAST(@s{i} AS nvarchar(128)), @n{i})"))}) v (i, s, n)
                CROSS APPLY (SELECT TOP (1) x.object_id, s.name AS sch, x.name, x.type
                             FROM sys.objects x JOIN sys.schemas s ON s.schema_id = x.schema_id
                             WHERE x.name = v.n AND x.type IN ({ReferableTypes}) AND (s.name = v.s OR (v.s IS NULL AND s.name IN (@home, 'dbo')))
                             ORDER BY CASE WHEN s.name = @home THEN 0 ELSE 1 END) o
                """,
                r => (Name: some[r.GetInt32(0)], Object: new ReferenceObject(module.Database, r.GetInt32(1), r.GetString(2), r.GetString(3), r.GetString(4))),
                ct, parameters).ConfigureAwait(false);
            foreach (var row in rows) found[row.Name] = row.Object;
        }
        return [.. uses.Where(u => found.ContainsKey((u.Schema, u.Name)))
            .Select(u => (Use: u, Object: found[(u.Schema, u.Name)]))
            .Select(u => new ObjectReference(u.Object, u.Object.Group, u.Use.Usage, u.Use.Source) { Line = u.Use.Line, At = u.Use.At })];
    }
}
