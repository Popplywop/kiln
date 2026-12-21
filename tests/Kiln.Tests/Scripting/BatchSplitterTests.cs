using Kiln.Data.Scripting;

namespace Kiln.Tests.Scripting;

public class BatchSplitterTests
{
    [Fact]
    public void NoGoIsOneBatch()
    {
        var b = Assert.Single(BatchSplitter.Split("select 1\nselect 2"));
        Assert.Equal("select 1\nselect 2", b.Text);
        Assert.Equal(0, b.Start);
        Assert.Equal(1, b.StartLine);
        Assert.Equal(1, b.Repeat);
    }

    [Fact]
    public void EmptyScriptIsNoBatches() => Assert.Empty(BatchSplitter.Split("  \n -- nothing\n"));

    [Fact]
    public void SplitsOnGoAndRecordsOffsetsAndLines()
    {
        const string script = "select 1\nGO\nselect 2\n\nselect 3\ngo\nselect 4";
        var batches = BatchSplitter.Split(script);
        Assert.Equal(3, batches.Count);
        Assert.Equal("select 1\n", batches[0].Text);
        Assert.Equal("select 2\n\nselect 3\n", batches[1].Text);
        Assert.Equal("select 4", batches[2].Text);
        Assert.Equal([1, 3, 7], batches.Select(b => b.StartLine));
        Assert.All(batches, b => Assert.Equal(b.Text, script.Substring(b.Start, b.Length)));
    }

    [Theory]
    [InlineData("select 1\nGO 3\nselect 2", 3)]
    [InlineData("select 1\n  go   12  \nselect 2", 12)]
    [InlineData("select 1\nGo 2 -- twice\nselect 2", 2)]
    [InlineData("select 1\nGO -- once\nselect 2", 1)]
    public void ReadsRepeatCount(string script, int repeat)
    {
        var batches = BatchSplitter.Split(script);
        Assert.Equal(2, batches.Count);
        Assert.Equal(repeat, batches[0].Repeat);
        Assert.Equal(1, batches[1].Repeat);
    }

    [Fact]
    public void TrailingGoWithCountAppliesToLastBatch()
    {
        var batches = BatchSplitter.Split("select 1\nGO 5");
        var b = Assert.Single(batches);
        Assert.Equal(5, b.Repeat);
    }

    [Fact]
    public void CrLfLineEndings()
    {
        const string script = "select 1\r\nGO\r\nselect 2\r\nGO 2\r\n";
        var batches = BatchSplitter.Split(script);
        Assert.Equal(2, batches.Count);
        Assert.Equal("select 1\r\n", batches[0].Text);
        Assert.Equal("select 2\r\n", batches[1].Text);
        Assert.Equal(3, batches[1].StartLine);
        Assert.Equal(2, batches[1].Repeat);
    }

    [Theory]
    [InlineData("select 'a\nGO\nb'")]
    [InlineData("select 1 /* a\nGO\nb */")]
    [InlineData("select 1 -- GO")]
    [InlineData("select [a\nGO\nb]")]
    [InlineData("select 1 GO")]
    [InlineData("select 1\nGO;")]
    [InlineData("select 1\nGO now")]
    [InlineData("select 1\nGO 99999999999")]
    [InlineData("select 1\n/* x */ GO")]
    [InlineData("select 1\nGOTO x")]
    public void NotASeparator(string script)
    {
        var b = Assert.Single(BatchSplitter.Split(script));
        Assert.Equal(script, b.Text);
    }

    [Fact]
    public void DropsBatchesWithOnlyCommentsAndWhitespace()
    {
        var batches = BatchSplitter.Split("GO\n-- nothing\nGO\nselect 1\nGO\n\n");
        var b = Assert.Single(batches);
        Assert.Equal("select 1\n", b.Text);
        Assert.Equal(4, b.StartLine);
    }

    [Fact]
    public void UnterminatedStringSwallowsLaterGo()
    {
        var b = Assert.Single(BatchSplitter.Split("select 'oops\nGO\nselect 2"));
        Assert.Contains("GO", b.Text);
    }
}
