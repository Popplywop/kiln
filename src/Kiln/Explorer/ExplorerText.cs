using Kiln.Data.Catalog;

namespace Kiln.Explorer;

/// <summary>
/// The T-SQL text the explorer's actions put into the editor. Pure, so what a node turns into is
/// tested without a server. Every name is bracket-quoted, so an object called <c>a]b</c> or a reserved
/// word is always valid; a name outside the session's current database is qualified with its database.
/// </summary>
internal static class ExplorerText
{
    /// <summary>Rows <see cref="SelectTop"/> asks for.</summary>
    public const int TopRows = 1000;

    /// <summary>
    /// <c>SELECT TOP 1000 * FROM [schema].[name];</c> for a table or view, or null for anything else.
    /// <paramref name="currentDatabase"/> is where the editor is: another database gets a three-part name, a linked server four.
    /// </summary>
    public static string? SelectTop(ExplorerNodeInfo node, string? currentDatabase) =>
        node.Kind is ExplorerKind.Table or ExplorerKind.View or ExplorerKind.LinkedTable or ExplorerKind.LinkedView
            ? $"SELECT TOP {TopRows} * FROM {Qualified(node, currentDatabase)};"
            : null;

    /// <summary>The name to insert at the cursor: a database, an object, a column or a parameter; null for folders.</summary>
    public static string? Name(ExplorerNodeInfo node, string? currentDatabase) => node.Kind switch
    {
        ExplorerKind.Database => SqlName.Quote(node.Name!),
        ExplorerKind.Table or ExplorerKind.View or ExplorerKind.Procedure or ExplorerKind.Function => Qualified(node, currentDatabase),
        // A database's or the server's trigger has no schema, and nothing takes its name with a database before it.
        ExplorerKind.Trigger => node.Schema is null ? SqlName.Quote(node.Name!) : Qualified(node, currentDatabase),
        ExplorerKind.LinkedTable or ExplorerKind.LinkedView => Qualified(node, currentDatabase),
        ExplorerKind.LinkedServer => SqlName.Quote(node.Name!),
        ExplorerKind.LinkedDatabase => SqlName.Qualified(node.LinkedServer, node.LinkedCatalog),
        ExplorerKind.Column or ExplorerKind.Index => SqlName.Quote(node.Name!),
        // A parameter's name already has its @, and is not an identifier to bracket.
        ExplorerKind.Parameter => node.Name,
        _ => null,
    };

    /// <summary>
    /// A script for the object's creation, with a <c>USE</c> and <c>GO</c> first when it lives in another
    /// database than the editor's, so running it cannot create the object in the wrong place.
    /// </summary>
    public static string CreateScript(ExplorerNodeInfo node, string definition, string? currentDatabase)
    {
        var text = definition.ReplaceLineEndings("\n").TrimStart('\n').TrimEnd('\n', ' ', '\t') + "\n";
        return node.Database is { } db && !string.Equals(db, currentDatabase, StringComparison.OrdinalIgnoreCase)
            ? $"USE {SqlName.Quote(db)};\nGO\n{text}"
            : text;
    }

    // A linked name always has its four parts: a source without schemas leaves that one empty (server.db..table).
    private static string Qualified(ExplorerNodeInfo node, string? currentDatabase) =>
        node.LinkedServer is { } linked
            ? $"{SqlName.Quote(linked)}.{SqlName.Quote(node.LinkedCatalog!)}.{(node.Schema is { Length: > 0 } schema ? SqlName.Quote(schema) : "")}.{SqlName.Quote(node.Name!)}"
            : string.Equals(node.Database, currentDatabase, StringComparison.OrdinalIgnoreCase)
            ? SqlName.Qualified(node.Schema, node.Name)
            : SqlName.Qualified(node.Database, node.Schema, node.Name);
}
