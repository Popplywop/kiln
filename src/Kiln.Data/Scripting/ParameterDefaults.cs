using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Kiln.Data.Scripting;

/// <summary>
/// The default values of a procedure's or function's parameters, read from its definition. The catalog does not
/// keep them for T-SQL routines (<c>sys.parameters.has_default_value</c> is only set for CLR ones), so the text is the only place.
/// </summary>
public static class ParameterDefaults
{
    /// <summary>
    /// Parameter name (with its <c>@</c>) to the default as written (<c>NULL</c>, <c>'x'</c>, <c>0</c>), for each parameter of the
    /// first procedure or function in <paramref name="definition"/> that has one. Empty when there is none or the text does not parse.
    /// </summary>
    public static IReadOnlyDictionary<string, string> Parse(string definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        var found = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var fragment = ScriptParsers.Create().Parse(new StringReader(definition), out _);
            fragment?.Accept(new Collector(found));
        }
        catch (Exception)
        {
            // The text is the server's own and should parse; if ScriptDom does not know a construct there are simply no defaults to show.
        }
        return found;
    }

    private sealed class Collector(Dictionary<string, string> found) : TSqlFragmentVisitor
    {
        public override void ExplicitVisit(ProcedureParameter node)
        {
            if (node.Value is { } value && value.FirstTokenIndex >= 0)
            {
                var tokens = value.ScriptTokenStream;
                var text = string.Concat(Enumerable.Range(value.FirstTokenIndex, value.LastTokenIndex - value.FirstTokenIndex + 1).Select(i => tokens[i].Text)).Trim();
                if (text.Length > 0) found[node.VariableName.Value] = text;
            }
        }
    }
}
