using Kiln.Data.Execution;

namespace Kiln.Tests.Execution;

/// <summary>
/// The messages are real ones from SQL Server 2025, with the whitespace the server sends. English only: a
/// server in another language words them differently and they are left alone.
/// </summary>
public class StatisticsMessagesTests
{
    private const string Full =
        "Table 'SalesOrderDetail'. Scan count 13, logical reads 83, physical reads 4, page server reads 0, read-ahead reads 5, page server read-ahead reads 0, lob logical reads 7, lob physical reads 1, lob page server reads 0, lob read-ahead reads 2, lob page server read-ahead reads 0.";

    private static TableIo Io(string message) => Assert.IsType<TableIoLine>(Parse(message)).Io;

    private static StatisticsLine Parse(string message)
    {
        Assert.True(StatisticsMessages.TryParse(message, out var line), message);
        return line;
    }

    [Fact]
    public void ATableLineOfSql2025GivesEveryCounter()
    {
        var io = Io(Full);
        Assert.Equal("SalesOrderDetail", io.Name);
        Assert.Equal(13, io.Scans);
        Assert.Equal(83, io.Logical);
        Assert.Equal(4, io.Physical);
        Assert.Equal(5, io.ReadAhead);
        Assert.Equal(7, io.LobLogical);
        Assert.Equal(1, io.LobPhysical);
        Assert.Equal(2, io.LobReadAhead);
        Assert.False(io.HasPageServer);
    }

    [Fact]
    public void ThePageServerCountersOfHyperscaleAreRead()
    {
        var io = Io("Table 'T'. Scan count 1, logical reads 2, physical reads 0, page server reads 3, read-ahead reads 0, page server read-ahead reads 4, lob logical reads 0, lob physical reads 0, lob page server reads 5, lob read-ahead reads 0, lob page server read-ahead reads 6.");
        Assert.Equal((3, 4, 5, 6), (io.PageServer, io.PageServerReadAhead, io.LobPageServer, io.LobPageServerReadAhead));
        Assert.True(io.HasPageServer);
    }

    [Fact]
    public void TheShorterLineOfSql2017IsRead()
    {
        var io = Io("Table 'Product'. Scan count 1, logical reads 15, physical reads 0, read-ahead reads 0, lob logical reads 0, lob physical reads 0, lob read-ahead reads 0.");
        Assert.Equal(("Product", 1L, 15L), (io.Name, io.Scans, io.Logical));
    }

    [Theory]
    [InlineData("Worktable")]
    [InlineData("Workfile")]
    [InlineData("syssingleobjrefs")]
    public void WorkTablesAndSystemTablesAreTablesToo(string name)
    {
        Assert.Equal(name, Io($"Table '{name}'. Scan count 0, logical reads 0, physical reads 0, page server reads 0, read-ahead reads 0, page server read-ahead reads 0, lob logical reads 0, lob physical reads 0, lob page server reads 0, lob read-ahead reads 0, lob page server read-ahead reads 0.").Name);
    }

    [Fact]
    public void ATempTableLosesItsPadding()
    {
        var padded = "#found" + new string('_', 110) + "0000000000E6";
        Assert.Equal("#found", Io($"Table '{padded}'. Scan count 1, logical reads 13, physical reads 0, read-ahead reads 0, lob logical reads 0, lob physical reads 0, lob read-ahead reads 0.").Name);
    }

    [Fact]
    public void ANameWithAQuoteAndADotIsKeptWhole()
    {
        Assert.Equal("it's. odd", Io("Table 'it's. odd'. Scan count 1, logical reads 3, physical reads 0, read-ahead reads 0.").Name);
    }

    [Fact]
    public void ColumnstoreSegmentsComeOnTheirOwnLine()
    {
        var io = Io("Table 'Fact'. Segment reads 3, segment skipped 9.");
        Assert.Equal(("Fact", 3L, 9L), (io.Name, io.SegmentReads, io.SegmentSkipped));
        Assert.True(io.HasSegments);
    }

    [Fact]
    public void AnUnknownCounterIsSkippedNotFatal()
    {
        var io = Io("Table 'T'. Scan count 1, logical reads 2, flux reads 99, physical reads 3.");
        Assert.Equal((1L, 2L, 3L), (io.Scans, io.Logical, io.Physical));
    }

    [Fact]
    public void ParseAndCompileTimeIsRead()
    {
        var line = Assert.IsType<CompileTimeLine>(Parse("SQL Server parse and compile time: \n   CPU time = 64 ms, elapsed time = 70 ms."));
        Assert.Equal(new StatisticsTime(64, 70), line.Time);
    }

    [Fact]
    public void ExecutionTimesWithTheLeadingNewlineAndDoubleSpaceAreRead()
    {
        var line = Assert.IsType<ExecutionTimeLine>(Parse("\n SQL Server Execution Times:\n   CPU time = 9 ms,  elapsed time = 12 ms."));
        Assert.Equal(new StatisticsTime(9, 12), line.Time);
    }

    [Theory]
    [InlineData("Hello from PRINT, this is not statistics.")]
    [InlineData("Table 'T' is not a statistics line")]
    [InlineData("(5 rows affected)")]
    [InlineData("Warning: Null value is eliminated by an aggregate or other SET operation.")]
    [InlineData("SQL Server Ausführungszeiten:\n   CPU-Zeit = 9 ms, verstrichene Zeit = 12 ms.")]
    [InlineData("")]
    public void OtherMessagesAreNotStatistics(string message)
    {
        Assert.False(StatisticsMessages.TryParse(message, out _));
        Assert.False(StatisticsMessages.IsStatistics(message));
    }

    [Fact]
    public void PlusAddsEveryCounterAndKeepsTheNameOfTheLeft()
    {
        var a = Io(Full);
        var sum = a.Plus(a);
        Assert.Equal("SalesOrderDetail", sum.Name);
        Assert.Equal((26L, 166L, 8L, 10L, 14L, 2L, 4L), (sum.Scans, sum.Logical, sum.Physical, sum.ReadAhead, sum.LobLogical, sum.LobPhysical, sum.LobReadAhead));
    }
}
