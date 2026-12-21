using Kiln.Data.Scripting;

namespace Kiln.Tests.Scripting;

public class StatementLocatorTests
{
    private static string Text(string script, int offset)
    {
        var span = StatementLocator.Find(script, offset);
        Assert.NotNull(span);
        return span.Value.Text(script);
    }

    private const string Two = "select 1;\nselect 2 from sys.objects;\n";

    [Fact]
    public void InsideStatement() => Assert.Equal("select 2 from sys.objects;", Text(Two, Two.IndexOf("sys", StringComparison.Ordinal)));

    [Fact]
    public void AtStartOfStatement() => Assert.Equal("select 2 from sys.objects;", Text(Two, Two.IndexOf("select 2", StringComparison.Ordinal)));

    [Fact]
    public void RightAfterSemicolonIsStillThatStatement() => Assert.Equal("select 1;", Text(Two, 9));

    [Fact]
    public void ReportsStartAndLine()
    {
        var span = StatementLocator.Find(Two, 12)!.Value;
        Assert.Equal(Two.IndexOf("select 2", StringComparison.Ordinal), span.Start);
        Assert.Equal(2, span.StartLine);
        Assert.Equal(StatementSource.Statement, span.Source);
    }

    [Fact]
    public void StatementWithoutSemicolonsCanSpanLines()
    {
        const string s = "select a,\n       b\nfrom t\n\ndelete from t";
        Assert.Equal("select a,\n       b\nfrom t", Text(s, 12));
        Assert.Equal("delete from t", Text(s, s.Length));
    }

    [Fact]
    public void OnlyTheCursorsBatchIsLookedAt()
    {
        const string s = "select 1\nGO\nselect 2\nGO\nselect 3";
        Assert.Equal("select 2", Text(s, s.IndexOf("select 2", StringComparison.Ordinal) + 3));
    }

    [Fact]
    public void CursorOnGoLineBelongsToBatchAbove()
    {
        const string s = "select 1\nGO\nselect 2";
        Assert.Equal("select 1", Text(s, 10));
    }

    [Fact]
    public void BlankLineAfterStatementPicksStatementAbove()
    {
        const string s = "select 1;\n\n\nselect 2;";
        Assert.Equal("select 1;", Text(s, 10));
        Assert.Equal("select 1;", Text(s, 11));
    }

    [Fact]
    public void CommentLineHeadingAStatementPicksThatStatement()
    {
        const string s = "select 1;\n\n-- the second\nselect 2;";
        Assert.Equal("select 2;", Text(s, s.IndexOf("the", StringComparison.Ordinal)));
    }

    [Fact]
    public void TrailingSpacesOnStatementsLastLinePickItToo() => Assert.Equal("select 1;", Text("select 1;   \nselect 2;", 11));

    [Fact]
    public void CursorBeforeFirstStatementPicksIt() => Assert.Equal("select 1;", Text("-- hi\n\nselect 1;", 0));

    [Fact]
    public void CursorPastTheEndPicksLastStatement() => Assert.Equal("select 2;", Text("select 1;\nselect 2;\n\n\n", 1000));

    [Fact]
    public void NothingToRunIsNull()
    {
        Assert.Null(StatementLocator.Find("", 0));
        Assert.Null(StatementLocator.Find("-- only a comment", 3));
    }

    [Fact]
    public void UnparsableBatchFallsBackToBlankLineBlock()
    {
        const string s = "select 1;\n\nselect a,\n  from\nwhere\n\nselect 3;";
        var span = StatementLocator.Find(s, s.IndexOf("from", StringComparison.Ordinal))!.Value;
        Assert.Equal(StatementSource.Block, span.Source);
        Assert.Equal("select a,\n  from\nwhere", span.Text(s));
        Assert.Equal(3, span.StartLine);
    }

    [Fact]
    public void BlockFallbackOnBlankLineUsesBlockAbove()
    {
        const string s = "select a from\n\n\nselect (";
        var span = StatementLocator.Find(s, s.IndexOf("\n\n", StringComparison.Ordinal) + 1)!.Value;
        Assert.Equal("select a from", span.Text(s));
    }

    [Fact]
    public void BlockFallbackStaysInsideTheBatch()
    {
        const string s = "select 1 +\nGO\nselect (";
        Assert.Equal("select (", Text(s, s.Length));
        Assert.Equal("select 1 +", Text(s, 3));
    }
}
