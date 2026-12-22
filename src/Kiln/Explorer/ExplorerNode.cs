using System.Collections.Immutable;
using System.Globalization;

using ConsoleForge.Core;
using ConsoleForge.Styling;

using Kiln.Data.Catalog;
using Kiln.Views;

namespace Kiln.Explorer;

/// <summary>What a node of the explorer tree stands for.</summary>
internal enum ExplorerKind
{
    /// <summary>The server, the only root.</summary>
    Server,

    /// <summary>The folder of databases.</summary>
    Databases,

    /// <summary>One database.</summary>
    Database,

    /// <summary>A database's tables.</summary>
    Tables,

    /// <summary>A database's views.</summary>
    Views,

    /// <summary>The folder holding procedures and functions.</summary>
    Programmability,

    /// <summary>A database's stored procedures.</summary>
    Procedures,

    /// <summary>A database's functions.</summary>
    Functions,

    /// <summary>A table.</summary>
    Table,

    /// <summary>A view.</summary>
    View,

    /// <summary>A stored procedure.</summary>
    Procedure,

    /// <summary>A function.</summary>
    Function,

    /// <summary>The columns of a table or view.</summary>
    Columns,

    /// <summary>The indexes of a table.</summary>
    Indexes,

    /// <summary>The parameters of a procedure or function.</summary>
    Parameters,

    /// <summary>A column.</summary>
    Column,

    /// <summary>An index.</summary>
    Index,

    /// <summary>A parameter.</summary>
    Parameter,
}

/// <summary>
/// What the explorer knows about one tree node beyond what the framework's <see cref="TreeNode"/> holds:
/// which database and object it is, so actions never have to parse a label. The tree keeps the nodes, the
/// state keeps these by id.
/// </summary>
/// <param name="Id">The node's id: its parent's id plus a tag and a key, so it is unique in the tree and never shown.</param>
/// <param name="Kind">What it is.</param>
/// <param name="Label">The text of the row.</param>
internal sealed record ExplorerNodeInfo(string Id, ExplorerKind Kind, string Label)
{
    private const char Separator = '\u001f';

    /// <summary>
    /// Which server it is on (<see cref="Connection.SessionOpener.Key"/>), so an action on it goes to that server
    /// whichever buffer is in front. Set on every node below the server root.
    /// </summary>
    public string? ServerKey { get; init; }

    /// <summary>The database it belongs to, or null above the databases.</summary>
    public string? Database { get; init; }

    /// <summary>The schema of an object, or null.</summary>
    public string? Schema { get; init; }

    /// <summary>The bare name: an object's, a column's, an index's, a parameter's, a database's.</summary>
    public string? Name { get; init; }

    /// <summary>The object's <c>object_id</c> within <see cref="Database"/>; for a column, index or parameter, its owner's.</summary>
    public int ObjectId { get; init; }

    /// <summary>The text drawn at the right of the row.</summary>
    public string? Detail { get; init; }

    /// <summary>The database cannot be opened (offline, or no permission), so it has nothing to expand.</summary>
    public bool Unavailable { get; init; }

    /// <summary>A database of the server itself (master, tempdb, model, msdb).</summary>
    public bool IsSystem { get; init; }

    /// <summary>A column that is part of the primary key.</summary>
    public bool IsKey { get; init; }

    /// <summary>Whether this is a table, view, procedure or function.</summary>
    public bool IsObject => Kind is ExplorerKind.Table or ExplorerKind.View or ExplorerKind.Procedure or ExplorerKind.Function;

    /// <summary>Whether the children are read from the server when the node is first opened.</summary>
    public bool IsLazy => Kind is ExplorerKind.Databases or ExplorerKind.Tables or ExplorerKind.Views or ExplorerKind.Procedures
        or ExplorerKind.Functions or ExplorerKind.Columns or ExplorerKind.Indexes or ExplorerKind.Parameters;

    /// <summary>The object kind the catalog lists for a folder or object node, or null.</summary>
    public ObjectKind? CatalogKind => Kind switch
    {
        ExplorerKind.Tables or ExplorerKind.Table => ObjectKind.Table,
        ExplorerKind.Views or ExplorerKind.View => ObjectKind.View,
        ExplorerKind.Procedures or ExplorerKind.Procedure => ObjectKind.Procedure,
        ExplorerKind.Functions or ExplorerKind.Function => ObjectKind.Function,
        _ => null,
    };

    /// <summary>The root of a tree for <paramref name="server"/>; <paramref name="key"/> tells servers apart (the name when null).</summary>
    public static ExplorerNodeInfo ForServer(string server, string? key = null) =>
        new(Separator + "server" + Separator + (key ?? server), ExplorerKind.Server, server) { ServerKey = key ?? server };

    /// <summary>The nodes that are there without asking the server, or none.</summary>
    public IReadOnlyList<ExplorerNodeInfo> StaticChildren() => Kind switch
    {
        ExplorerKind.Server => [Folder(ExplorerKind.Databases, "Databases")],
        ExplorerKind.Database when !Unavailable =>
        [
            Folder(ExplorerKind.Tables, "Tables"), Folder(ExplorerKind.Views, "Views"), Folder(ExplorerKind.Programmability, "Programmability"),
        ],
        ExplorerKind.Programmability => [Folder(ExplorerKind.Procedures, "Stored Procedures"), Folder(ExplorerKind.Functions, "Functions")],
        ExplorerKind.Table => [Folder(ExplorerKind.Columns, "Columns"), Folder(ExplorerKind.Indexes, "Indexes")],
        ExplorerKind.View => [Folder(ExplorerKind.Columns, "Columns")],
        ExplorerKind.Procedure or ExplorerKind.Function => [Folder(ExplorerKind.Parameters, "Parameters")],
        _ => [],
    };

    private ExplorerNodeInfo Folder(ExplorerKind kind, string label) => new(Child(kind.ToString().ToLowerInvariant(), ""), kind, label)
    {
        ServerKey = ServerKey,
        Database = Database,
        ObjectId = ObjectId,
        Schema = Schema,
        Name = Name,
    };

    private string Child(string tag, string key) => Id + Separator + tag + ":" + key;

    // ── Children read from the catalog ───────────────────────────────────────

    /// <summary>The databases of the server, as children of the Databases folder.</summary>
    public IReadOnlyList<ExplorerNodeInfo> FromDatabases(IEnumerable<CatalogDatabase> databases) =>
    [
        .. databases.Select(d => new ExplorerNodeInfo(Child("db", d.Name), ExplorerKind.Database, d.Name)
        {
            ServerKey = ServerKey,
            Database = d.Name,
            Name = d.Name,
            IsSystem = d.IsSystem,
            Unavailable = !d.CanAccess || !d.State.Equals("ONLINE", StringComparison.OrdinalIgnoreCase),
            Detail = !d.State.Equals("ONLINE", StringComparison.OrdinalIgnoreCase) ? d.State.ToLowerInvariant() : !d.CanAccess ? "no access" : null,
        }),
    ];

    /// <summary>The objects a folder lists.</summary>
    public IReadOnlyList<ExplorerNodeInfo> FromObjects(IEnumerable<CatalogObject> objects) =>
    [
        .. objects.Select(o => new ExplorerNodeInfo(Child(o.Kind.ToString().ToLowerInvariant(), o.ObjectId.ToString(CultureInfo.InvariantCulture)), o.Kind switch
        {
            ObjectKind.Table => ExplorerKind.Table,
            ObjectKind.View => ExplorerKind.View,
            ObjectKind.Procedure => ExplorerKind.Procedure,
            _ => ExplorerKind.Function,
        }, o.Schema + "." + o.Name)
        {
            ServerKey = ServerKey,
            Database = Database,
            Schema = o.Schema,
            Name = o.Name,
            ObjectId = o.ObjectId,
            Detail = o.Rows is { } rows ? CompactCount(rows) : o.Subtype,
        }),
    ];

    /// <summary>A row count short enough not to crowd the name: 9,876, 31k, 1.2M.</summary>
    public static string CompactCount(long n) => n switch
    {
        < 10_000 => n.ToString("N0", CultureInfo.InvariantCulture),
        < 1_000_000 => Math.Round(n / 1000.0).ToString("0", CultureInfo.InvariantCulture) + "k",
        _ => (n / 1_000_000.0).ToString("0.#", CultureInfo.InvariantCulture) + "M",
    };

    /// <summary>The columns of a table or view.</summary>
    public IReadOnlyList<ExplorerNodeInfo> FromColumns(IEnumerable<CatalogColumn> columns) =>
    [
        .. columns.Select(c => new ExplorerNodeInfo(Child("column", c.Name), ExplorerKind.Column, c.Name)
        {
            ServerKey = ServerKey,
            Database = Database,
            Schema = Schema,
            Name = c.Name,
            ObjectId = ObjectId,
            // A question mark is the one mark for "nullable", so the common NOT NULL costs nothing.
            Detail = c.Type + (c.IsNullable ? "?" : ""),
            IsKey = c.IsPrimaryKey,
        }),
    ];

    /// <summary>The indexes of a table.</summary>
    public IReadOnlyList<ExplorerNodeInfo> FromIndexes(IEnumerable<CatalogIndex> indexes) =>
    [
        .. indexes.Select(i => new ExplorerNodeInfo(Child("index", i.Name), ExplorerKind.Index, i.Name)
        {
            ServerKey = ServerKey,
            Database = Database,
            Schema = Schema,
            Name = i.Name,
            ObjectId = ObjectId,
            Detail = (i.IsPrimaryKey ? "PK " : i.IsUnique ? "unique " : "") + i.Type.ToLowerInvariant().Replace("_", " ", StringComparison.Ordinal),
        }),
    ];

    /// <summary>The parameters of a procedure or function.</summary>
    public IReadOnlyList<ExplorerNodeInfo> FromParameters(IEnumerable<CatalogParameter> parameters) =>
    [
        .. parameters.Select(p => new ExplorerNodeInfo(Child("param", p.Name), ExplorerKind.Parameter, p.Name)
        {
            ServerKey = ServerKey,
            Database = Database,
            Schema = Schema,
            Name = p.Name,
            ObjectId = ObjectId,
            Detail = p.Type + (p.IsOutput ? " out" : "") + (p.HasDefault ? " =" : ""),
        }),
    ];

    // ── As a tree node ───────────────────────────────────────────────────────

    /// <summary>
    /// The framework node for this info, with its static children built below it (and recorded in
    /// <paramref name="infos"/>), and a lazy node's children left <c>null</c> for the tree to ask for.
    /// <paramref name="current"/> is the database the editor is using, which is drawn in the accent colour.
    /// </summary>
    public TreeNode ToNode(ImmutableDictionary<string, ExplorerNodeInfo>.Builder infos, string? current, string? currentServer = null)
    {
        infos[Id] = this;
        var statics = StaticChildren();
        var node = new TreeNode(Id, Label)
        {
            Icon = IconFor(),
            Detail = Detail,
            Style = StyleFor(current, currentServer),
        };
        if (statics.Count > 0) return node with { Children = [.. statics.Select(c => c.ToNode(infos, current, currentServer))] };
        // A leaf unless it is a folder the server fills in.
        return IsLazy ? node with { HasChildren = true } : node with { HasChildren = false };
    }

    private string? IconFor() => Kind switch
    {
        ExplorerKind.Server => "▣",
        ExplorerKind.Database => "◉",
        ExplorerKind.Table => "▤",
        ExplorerKind.View => "◫",
        ExplorerKind.Procedure => "▶",
        ExplorerKind.Function => "ƒ",
        ExplorerKind.Column => IsKey ? "◆" : "·",
        ExplorerKind.Index => "#",
        ExplorerKind.Parameter => "·",
        _ => null,
    };

    /// <summary>
    /// The row's style. <paramref name="current"/> is the database the editor is in and <paramref name="currentServer"/>
    /// the server it is on: only that server's database of that name is the one in use.
    /// </summary>
    public Style? StyleFor(string? current, string? currentServer) => Kind switch
    {
        ExplorerKind.Database when string.Equals(Name, current, StringComparison.OrdinalIgnoreCase) && ServerKey == currentServer => Theming.Accent,
        ExplorerKind.Database when Unavailable || IsSystem => Theming.Muted,
        ExplorerKind.Databases or ExplorerKind.Tables or ExplorerKind.Views or ExplorerKind.Programmability or ExplorerKind.Procedures
            or ExplorerKind.Functions or ExplorerKind.Columns or ExplorerKind.Indexes or ExplorerKind.Parameters => Theming.Muted,
        _ => null,
    };
}
