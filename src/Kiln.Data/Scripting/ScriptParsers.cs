using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Kiln.Data.Scripting;

/// <summary>
/// The one place that picks the parser, so the newest compatibility level ScriptDom 180 ships
/// (<see cref="TSql180Parser"/>, SQL Server 2025) is used everywhere. Parsers are not thread safe,
/// so every caller gets its own.
/// </summary>
internal static class ScriptParsers
{
    // Quoted identifiers ON: the default for every SqlClient connection and for SSMS.
    // A module can have been created with it OFF, which the server remembers.
    public static TSql180Parser Create(bool quotedIdentifiers = true) => new(initialQuotedIdentifiers: quotedIdentifiers);
}
