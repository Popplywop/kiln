using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Kiln.Data.Scripting;

/// <summary>
/// Turns the stored text of a procedure, function, view or trigger (what <c>OBJECT_DEFINITION</c> returns) into
/// something that can be edited and run again: <c>CREATE OR ALTER</c>, so one script both creates and replaces it.
/// </summary>
public static class DefinitionScript
{
    /// <summary>
    /// <paramref name="definition"/> with its leading <c>CREATE</c> (or <c>ALTER</c>, which is what the server keeps after an
    /// object was last changed with one) replaced by <c>CREATE OR ALTER</c>. Only that one token changes; comments before it,
    /// the rest of the text and every line ending stay as they were. Text that already says <c>CREATE OR ALTER</c>, or does not
    /// start with <c>CREATE</c>/<c>ALTER</c> and a module keyword (a <c>CREATE TABLE</c>), is returned untouched.
    /// </summary>
    public static string ToCreateOrAlter(string definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        IList<TSqlParserToken> tokens;
        try
        {
            tokens = ScriptParsers.Create().GetTokenStream(new StringReader(definition), out _);
        }
        catch (Exception)
        {
            return definition;
        }

        var i = NextCode(tokens, 0);
        if (i < 0 || tokens[i].TokenType is not (TSqlTokenType.Create or TSqlTokenType.Alter)) return definition;
        var verb = tokens[i];
        var j = NextCode(tokens, i + 1);
        if (j < 0) return definition;

        // CREATE OR ALTER is already what is wanted.
        if (verb.TokenType == TSqlTokenType.Create && tokens[j].TokenType == TSqlTokenType.Or) return definition;
        if (!IsModuleKeyword(tokens[j])) return definition;

        return string.Concat(definition.AsSpan(0, verb.Offset), "CREATE OR ALTER", definition.AsSpan(verb.Offset + verb.Text.Length));
    }

    private static bool IsModuleKeyword(TSqlParserToken t) =>
        t.TokenType is TSqlTokenType.Procedure or TSqlTokenType.Function or TSqlTokenType.View or TSqlTokenType.Trigger
        // PROC is no token type of its own: the lexer reports it as a word.
        || t.Text.Equals("PROC", StringComparison.OrdinalIgnoreCase);

    // The next token that is not whitespace or a comment.
    private static int NextCode(IList<TSqlParserToken> tokens, int from)
    {
        for (var i = from; i < tokens.Count; i++)
        {
            if (tokens[i].TokenType is TSqlTokenType.WhiteSpace or TSqlTokenType.SingleLineComment or TSqlTokenType.MultilineComment) continue;
            return tokens[i].TokenType == TSqlTokenType.EndOfFile ? -1 : i;
        }
        return -1;
    }
}
