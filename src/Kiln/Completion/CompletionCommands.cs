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
    public static ICmd LoadSchema(CatalogClient catalog, string server, string database, int bufferId) => Cmd.Run(async ct =>
    {
        try
        {
            var snapshot = await catalog.LoadSchemaAsync(database, ct: ct).ConfigureAwait(false);
            SqlCompleter.Complete("SELECT a. FROM Sales.t a", 9, snapshot);
            return new SchemaLoadedMsg(server, database, snapshot, bufferId);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return new SchemaLoadFailedMsg(server, database, e.Message, bufferId);
        }
    });
}
