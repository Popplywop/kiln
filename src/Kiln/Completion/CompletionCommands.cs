using ConsoleForge.Core;

using Kiln.Data.Catalog;
using Kiln.Data.Completion;

namespace Kiln;

/// <summary>The command that reads a database's schema for completion.</summary>
internal static class CompletionCommands
{
    /// <summary>
    /// Reads the schema of <paramref name="database"/>; replies with <see cref="SchemaLoadedMsg"/> or
    /// <see cref="SchemaLoadFailedMsg"/> for buffer <paramref name="bufferId"/>. The completer is run once on
    /// the way, which is what pays for the ScriptDom lexer being loaded: the first keystroke should not.
    /// </summary>
    public static ICmd LoadSchema(CatalogClient catalog, string server, string database, int bufferId, int timeoutSeconds = 60) => Cmd.Run(async ct =>
    {
        try
        {
            var snapshot = await catalog.LoadSchemaAsync(database, timeoutSeconds, ct).ConfigureAwait(false);
            SqlCompleter.Complete("SELECT a. FROM Sales.t a", 9, snapshot);
            return new SchemaLoadedMsg(server, database, snapshot, bufferId);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return new SchemaLoadFailedMsg(server, database, e.Message, bufferId);
        }
    });

    /// <summary>
    /// Asks a linked server for what <paramref name="key"/> names (its databases, the tables of one, the columns of a table); replies with
    /// <see cref="RemoteLoadedMsg"/> or <see cref="RemoteLoadFailedMsg"/> for buffer <paramref name="bufferId"/>. The names go to the server as
    /// parameters of its system procedures, and the call is cut short after ten seconds (see <see cref="CatalogClient"/>).
    /// </summary>
    public static ICmd LoadRemote(CatalogClient catalog, string server, RemoteKey key, int bufferId) => Cmd.Run(async ct =>
    {
        try
        {
            object value = key.Kind switch
            {
                RemoteKind.Catalogs => await catalog.ListLinkedCatalogsAsync(key.Linked!, ct).ConfigureAwait(false),
                RemoteKind.Tables => await catalog.ListLinkedTablesAsync(key.Linked!, key.Database!, ct).ConfigureAwait(false),
                _ => await catalog.ListLinkedColumnsAsync(key.Linked!, key.Database!, key.Schema!, key.Table!, ct).ConfigureAwait(false),
            };
            return new RemoteLoadedMsg(server, key, value, bufferId);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return new RemoteLoadFailedMsg(server, key, e.Message, bufferId);
        }
    });
}
