using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Kiln.Data.Scripting;

/// <summary>Syntax checking of whole scripts.</summary>
public static class ScriptAnalyzer
{
    /// <summary>
    /// Parses each <c>GO</c> batch of <paramref name="script"/> with the newest T-SQL parser in
    /// ScriptDom 180 (SQL Server 2025) and returns every syntax error, positioned in the original
    /// script. A batch is parsed on its own because <c>GO</c> is not T-SQL; errors come in script order.
    /// </summary>
    public static IReadOnlyList<ScriptError> GetErrors(string script)
    {
        ArgumentNullException.ThrowIfNull(script);
        var errors = new List<ScriptError>();
        foreach (var batch in BatchSplitter.Split(script))
        {
            ScriptParsers.Create().Parse(new StringReader(batch.Text), out var parseErrors);
            foreach (var e in parseErrors)
            {
                // A batch always starts at a line start, so the column needs no shifting.
                errors.Add(new ScriptError(batch.StartLine + e.Line - 1, e.Column, batch.Start + e.Offset, e.Message));
            }
        }
        return errors;
    }
}
