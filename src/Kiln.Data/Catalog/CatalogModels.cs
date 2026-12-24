namespace Kiln.Data.Catalog;

/// <summary>What a database object is, as far as the explorer groups them.</summary>
public enum ObjectKind
{
    /// <summary>A user table.</summary>
    Table,

    /// <summary>A view.</summary>
    View,

    /// <summary>A stored procedure.</summary>
    Procedure,

    /// <summary>A scalar or table-valued function.</summary>
    Function,
}

/// <summary>A database on the server.</summary>
/// <param name="Name">Database name.</param>
/// <param name="State">The state, e.g. <c>ONLINE</c> or <c>OFFLINE</c>.</param>
/// <param name="CanAccess">Whether this login can use it (<c>HAS_DBACCESS</c>).</param>
/// <param name="IsSystem">One of master, tempdb, model or msdb.</param>
public sealed record CatalogDatabase(string Name, string State, bool CanAccess, bool IsSystem);

/// <summary>A table, view, procedure or function.</summary>
/// <param name="ObjectId">The <c>object_id</c>, valid in its database.</param>
/// <param name="Schema">Schema name.</param>
/// <param name="Name">Object name.</param>
/// <param name="Kind">What it is.</param>
/// <param name="Rows">Row count from <c>sys.partitions</c> (an estimate the server keeps), tables only.</param>
/// <param name="Subtype">For a function: <c>scalar</c>, <c>inline table</c>, <c>table</c> or a CLR variant; null otherwise.</param>
public sealed record CatalogObject(int ObjectId, string Schema, string Name, ObjectKind Kind, long? Rows = null, string? Subtype = null);

/// <summary>A column of a table or view.</summary>
/// <param name="Name">Column name.</param>
/// <param name="Type">The type as written in a <c>CREATE TABLE</c>.</param>
/// <param name="IsNullable">Whether it accepts NULL.</param>
/// <param name="IsPrimaryKey">Whether it is part of the primary key.</param>
public sealed record CatalogColumn(string Name, string Type, bool IsNullable, bool IsPrimaryKey);

/// <summary>An index of a table.</summary>
/// <param name="Name">Index name.</param>
/// <param name="Type">The server's description, e.g. <c>CLUSTERED</c>.</param>
/// <param name="IsUnique">Whether it enforces uniqueness.</param>
/// <param name="IsPrimaryKey">Whether it backs the primary key.</param>
public sealed record CatalogIndex(string Name, string Type, bool IsUnique, bool IsPrimaryKey);

/// <summary>A parameter of a procedure or function.</summary>
/// <param name="Name">Name with its <c>@</c>.</param>
/// <param name="Type">The type as written in a declaration.</param>
/// <param name="IsOutput">Whether it is an OUTPUT parameter.</param>
/// <param name="HasDefault">Whether it has a default value.</param>
public sealed record CatalogParameter(string Name, string Type, bool IsOutput, bool HasDefault);

/// <summary>A trigger: on a table or view, on a database, or on the server.</summary>
/// <param name="ObjectId">Its <c>object_id</c>, valid in its database (or, for one of the server, on the server).</param>
/// <param name="Schema">The schema of a trigger on a table or view; null for a database's or the server's, which have none.</param>
/// <param name="Name">Trigger name.</param>
/// <param name="Events">What fires it, as the server names it: <c>INSERT</c>, <c>CREATE_TABLE</c>, <c>LOGON</c>, or an event group such as <c>DDL_DATABASE_LEVEL_EVENTS</c>.</param>
/// <param name="IsInsteadOf">Whether it runs instead of the statement, not after it.</param>
/// <param name="IsDisabled">Whether it is switched off.</param>
public sealed record CatalogTrigger(int ObjectId, string? Schema, string Name, IReadOnlyList<string> Events, bool IsInsteadOf, bool IsDisabled);

/// <summary>A linked server.</summary>
/// <param name="Name">Its name, the first part of a four-part name.</param>
/// <param name="Product">The product it was added as; may be empty.</param>
/// <param name="Provider">The OLE DB provider that reaches it.</param>
/// <param name="DataSource">What the provider connects to (for SQL Server, the host), or null.</param>
public sealed record CatalogLinkedServer(string Name, string Product, string Provider, string? DataSource);
