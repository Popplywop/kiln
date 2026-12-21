using Kiln.Data.Scripting;

namespace Kiln.Tests.Scripting;

public class ScriptAnalyzerTests
{
    [Fact]
    public void ValidScriptHasNoErrors() =>
        Assert.Empty(ScriptAnalyzer.GetErrors("select 1\nGO\ninsert t(a) values (1);\nGO 2\n"));

    [Fact]
    public void ReportsLineColumnAndMessage()
    {
        var errors = ScriptAnalyzer.GetErrors("select 1\nselect from from");
        Assert.NotEmpty(errors);
        var e = errors[0];
        Assert.Equal(2, e.Line);
        Assert.True(e.Column > 1);
        Assert.False(string.IsNullOrWhiteSpace(e.Message));
    }

    [Fact]
    public void PositionsAreRelativeToTheWholeScript()
    {
        const string script = "select 1\nGO\n\nselect 2\nselect from from";
        var e = ScriptAnalyzer.GetErrors(script).First();
        Assert.Equal(5, e.Line);
        Assert.InRange(e.Offset, script.IndexOf("select from", StringComparison.Ordinal), script.Length);
    }

    [Fact]
    public void KnowsSql2025Syntax()
    {
        // JSON_OBJECT and the vector type need the newest parser; an old one reports errors.
        Assert.Empty(ScriptAnalyzer.GetErrors("select json_object('a': 1)"));
    }

    [Fact]
    public void IncompleteInputIsAnErrorNotAnException() =>
        Assert.NotEmpty(ScriptAnalyzer.GetErrors("select 'unterminated\n/* open"));
}
