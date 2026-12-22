using System.Globalization;
using System.Text;

namespace Kiln.Data.Catalog;

/// <summary>One column of a table, with everything its definition needs.</summary>
/// <param name="Name">Column name.</param>
/// <param name="Type">Type as written in a <c>CREATE TABLE</c>; empty for a computed column.</param>
/// <param name="IsNullable">Whether it accepts NULL.</param>
/// <param name="IdentitySeed">Seed of an identity column, or null.</param>
/// <param name="IdentityIncrement">Increment of an identity column, or null.</param>
/// <param name="DefaultName">Name of its default constraint, or null.</param>
/// <param name="DefaultDefinition">Expression of its default, as the server stores it (with its own parentheses), or null.</param>
/// <param name="ComputedDefinition">Expression of a computed column, or null.</param>
/// <param name="IsPersisted">Whether a computed column is stored.</param>
public sealed record TableColumn(
    string Name, string Type, bool IsNullable,
    long? IdentitySeed = null, long? IdentityIncrement = null,
    string? DefaultName = null, string? DefaultDefinition = null,
    string? ComputedDefinition = null, bool IsPersisted = false);

/// <summary>A primary key or unique constraint.</summary>
/// <param name="Name">Constraint name.</param>
/// <param name="IsPrimaryKey">Primary key, as opposed to unique.</param>
/// <param name="IsClustered">Whether it is the clustered index.</param>
/// <param name="Columns">Key columns in order, with whether each is descending.</param>
public sealed record TableKey(string Name, bool IsPrimaryKey, bool IsClustered, IReadOnlyList<(string Column, bool Descending)> Columns);

/// <summary>What the catalog says about a table, enough to write a <c>CREATE TABLE</c>.</summary>
/// <param name="Schema">Schema name.</param>
/// <param name="Name">Table name.</param>
/// <param name="Columns">Columns in order.</param>
/// <param name="Keys">Primary key and unique constraints.</param>
public sealed record TableDefinition(string Schema, string Name, IReadOnlyList<TableColumn> Columns, IReadOnlyList<TableKey> Keys);

/// <summary>
/// Writes a <c>CREATE TABLE</c> for a table from catalog facts. Covers columns (types, nullability,
/// identity, defaults, computed columns), the primary key and unique constraints. Leaves out
/// indexes, foreign keys, check constraints, collations, partitioning, filegroups, temporal and
/// memory-optimized options: it is a starting point, not a faithful dump.
/// </summary>
public static class TableScripter
{
    /// <summary>The script for <paramref name="table"/>, ending in a semicolon and a newline.</summary>
    public static string Script(TableDefinition table)
    {
        ArgumentNullException.ThrowIfNull(table);
        var inv = CultureInfo.InvariantCulture;
        var lines = new List<string>();
        foreach (var c in table.Columns)
        {
            var sb = new StringBuilder("    ").Append(SqlName.Quote(c.Name)).Append(' ');
            if (c.ComputedDefinition is { } computed)
            {
                sb.Append("AS ").Append(computed);
                if (c.IsPersisted) sb.Append(" PERSISTED");
                if (!c.IsNullable) sb.Append(" NOT NULL");
            }
            else
            {
                sb.Append(c.Type);
                if (c is { IdentitySeed: { } seed, IdentityIncrement: { } step })
                    sb.Append(" IDENTITY(").Append(seed.ToString(inv)).Append(',').Append(step.ToString(inv)).Append(')');
                sb.Append(c.IsNullable ? " NULL" : " NOT NULL");
                if (c.DefaultDefinition is { } def)
                {
                    if (c.DefaultName is { } name) sb.Append(" CONSTRAINT ").Append(SqlName.Quote(name));
                    sb.Append(" DEFAULT ").Append(def);
                }
            }
            lines.Add(sb.ToString());
        }
        foreach (var k in table.Keys)
        {
            var cols = string.Join(", ", k.Columns.Select(c => SqlName.Quote(c.Column) + (c.Descending ? " DESC" : " ASC")));
            lines.Add($"    CONSTRAINT {SqlName.Quote(k.Name)} {(k.IsPrimaryKey ? "PRIMARY KEY" : "UNIQUE")} {(k.IsClustered ? "CLUSTERED" : "NONCLUSTERED")} ({cols})");
        }

        var text = new StringBuilder();
        text.Append("CREATE TABLE ").Append(SqlName.Qualified(table.Schema, table.Name)).Append('\n').Append("(\n");
        text.Append(string.Join(",\n", lines)).Append('\n').Append(");\n");
        return text.ToString();
    }
}
