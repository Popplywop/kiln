using System.Diagnostics;
using System.Text;

using Kiln.Data.Scripting;

namespace Kiln.Tests.Scripting;

[Collection(TimingCollection.Name)]
public class SqlHighlighterTests
{
    private static List<(string Text, SqlTokenKind Kind)> Lex(string s) =>
        SqlHighlighter.Tokenize(s).Select(t => (s.Substring(t.Start, t.Length), t.Kind)).ToList();

    [Fact]
    public void ClassifiesCommonTokens()
    {
        var tokens = Lex("select a.[b c], \"d\", 'e', N'f', 12, 1.5e3, 0xFF, @v, @@rowcount, count(*) + 1 -- end\nfrom /* x */ t");
        Assert.Contains(("select", SqlTokenKind.Keyword), tokens);
        Assert.Contains(("a", SqlTokenKind.Identifier), tokens);
        Assert.Contains((".", SqlTokenKind.Operator), tokens);
        Assert.Contains(("[b c]", SqlTokenKind.QuotedIdentifier), tokens);
        Assert.Contains(("\"d\"", SqlTokenKind.QuotedIdentifier), tokens);
        Assert.Contains(("'e'", SqlTokenKind.String), tokens);
        Assert.Contains(("N'f'", SqlTokenKind.String), tokens);
        Assert.Contains(("12", SqlTokenKind.Number), tokens);
        Assert.Contains(("1.5e3", SqlTokenKind.Number), tokens);
        Assert.Contains(("0xFF", SqlTokenKind.Number), tokens);
        Assert.Contains(("@v", SqlTokenKind.Variable), tokens);
        Assert.Contains(("@@rowcount", SqlTokenKind.Variable), tokens);
        Assert.Contains(("count", SqlTokenKind.Function), tokens);
        Assert.Contains(("-- end", SqlTokenKind.Comment), tokens);
        Assert.Contains(("/* x */", SqlTokenKind.Comment), tokens);
        Assert.Contains(("from", SqlTokenKind.Keyword), tokens);
    }

    [Fact]
    public void TypeNamesAreKeywordsAndFunctionNeedsParenthesis()
    {
        var tokens = Lex("declare @x nvarchar(10); select len, len(@x), left(@x, 2)");
        Assert.Contains(("nvarchar", SqlTokenKind.Keyword), tokens);
        Assert.Contains(("len", SqlTokenKind.Identifier), tokens);
        Assert.Contains(("len", SqlTokenKind.Function), tokens);
        Assert.Contains(("left", SqlTokenKind.Function), tokens);
    }

    [Fact]
    public void WhitespaceIsNotReportedAndTokensAreOrdered()
    {
        var tokens = SqlHighlighter.Tokenize("select   1\n,  2");
        Assert.Equal(4, tokens.Count);
        for (var i = 1; i < tokens.Count; i++) Assert.True(tokens[i].Start >= tokens[i - 1].End);
    }

    [Theory]
    [InlineData("select 'abc", "'abc", SqlTokenKind.String)]
    [InlineData("select N'abc\nmore", "N'abc\nmore", SqlTokenKind.String)]
    [InlineData("select 1 /* never closed\nselect 2", "/* never closed\nselect 2", SqlTokenKind.Comment)]
    public void UnterminatedConstructRunsToTheEnd(string script, string text, SqlTokenKind kind)
    {
        var last = SqlHighlighter.Tokenize(script).Last();
        Assert.Equal(text, script.Substring(last.Start, last.Length));
        Assert.Equal(kind, last.Kind);
    }

    [Theory]
    [InlineData("")]
    [InlineData("select")]
    [InlineData("select * from [dbo.")]
    [InlineData("select a from t where b = ")]
    [InlineData("\u0001\u0002 ~~ ?? é")]
    public void NeverThrowsOnIncompleteOrOddInput(string script)
    {
        var tokens = SqlHighlighter.Tokenize(script);
        Assert.All(tokens, t => Assert.InRange(t.End, 0, script.Length));
    }

    [Fact]
    public void ThreeThousandLinesWellUnderBudget()
    {
        var sb = new StringBuilder();
        for (var i = 0; i < 3000; i++)
            sb.Append("select a.id, count(*) as n, 'text ").Append(i).Append("' from dbo.t a -- comment\n");
        var script = sb.ToString();
        // Highlighting runs on the thread pool after a debounce, so its time is not a frame
        // budget. Bytes allocated are exact and say whether the work grew; the clock only
        // guards against a blow-up, since a shared CI runner took 210 ms where this box takes 107.
        for (var i = 0; i < 3; i++) SqlHighlighter.Tokenize(script);
        var best = long.MaxValue;
        IReadOnlyList<SqlToken> tokens = [];
        for (var i = 0; i < 5; i++)
        {
            var sw = Stopwatch.StartNew();
            tokens = SqlHighlighter.Tokenize(script);
            best = Math.Min(best, sw.ElapsedMilliseconds);
        }

        Assert.True(tokens.Count > 30_000);
        var before = GC.GetAllocatedBytesForCurrentThread();
        SqlHighlighter.Tokenize(script);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        // Measured 15.2 MB for these 57,000 tokens (about 267 bytes a token, ScriptDom's
        // own token stream included).
        Assert.True(allocated < 20_000_000, $"allocated {allocated:N0} bytes");
        Assert.True(best < 1000, $"best of 5 took {best} ms");
    }
}
