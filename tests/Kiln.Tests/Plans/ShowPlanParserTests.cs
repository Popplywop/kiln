using Kiln.Data.Plans;

namespace Kiln.Tests.Plans;

public class ShowPlanParserTests
{
    [Fact]
    public void ScanHasOneOperatorWithItsObject()
    {
        var s = PlanFixtures.Statement("scan");
        Assert.StartsWith("SELECT ProductID", s.Text);
        Assert.Equal("SELECT", s.Type);
        Assert.Equal(0.00605862, s.Cost, 8);
        var root = Assert.IsType<PlanOperator>(s.Root);
        Assert.Equal("Index Scan", root.PhysicalOp);
        Assert.Equal(504, root.EstimatedRows);
        Assert.Empty(root.Children);
        Assert.Equal("[Production].[Product]", root.Object!.Schema + "." + root.Object.Table);
        Assert.StartsWith("[Production].[Product].[", root.Object.Name);
        Assert.False(root.HasActual);
        Assert.Null(root.EstimateRatio);
        Assert.False(s.IsActual);
        Assert.Empty(s.AllWarnings);
        Assert.Empty(s.MissingIndexes);
    }

    [Fact]
    public void NestedLoopsHasTwoSeeksWithTheirPredicates()
    {
        var root = PlanFixtures.Statement("nested-loops").Root!;
        Assert.Equal("Nested Loops", root.PhysicalOp);
        Assert.Equal("Inner Join", root.LogicalOp);
        Assert.Equal([1, 2], root.Children.Select(c => c.NodeId));
        var outer = root.Children[0];
        Assert.Equal("Clustered Index Seek", outer.PhysicalOp);
        Assert.Equal("[Sales].[SalesOrderHeader].[PK_SalesOrderHeader_SalesOrderID]", outer.Object!.Name);
        Assert.Equal("[h]", outer.Object.Alias);
        Assert.Equal(["Seek: [h].[SalesOrderID] = (43659)"], outer.Predicates);
        Assert.Contains("[h].[SalesOrderID]", root.Output);
        Assert.Contains("[d].[ProductID]", root.Output);
    }

    [Fact]
    public void ParallelPlanHasExchangesAndAHashAggregate()
    {
        var s = PlanFixtures.Statement("parallel");
        var ops = s.Root!.Descendants().ToList();
        Assert.Equal(12, ops.Count);
        Assert.Equal("Gather Streams", s.Root.LogicalOp);
        Assert.Equal(3, ops.Count(o => o.PhysicalOp == "Parallelism"));
        Assert.Contains(ops, o => o.PhysicalOp == "Hash Match" && o.LogicalOp == "Partial Aggregate");
        Assert.True(s.IsParallel);
        Assert.All(ops, o => Assert.True(o.Parallel || o == s.Root || o.NodeId > 1));
        Assert.NotNull(s.MemoryGrant);
        Assert.True(s.MemoryGrant!.DesiredKb > 0);
    }

    [Fact]
    public void MissingIndexAndImplicitConversionAreFound()
    {
        var s = PlanFixtures.Statement("missing-index-implicit-convert");
        var index = Assert.Single(s.MissingIndexes);
        Assert.Equal(83.3916, index.Impact, 4);
        Assert.Equal("[Sales]", index.Schema);
        Assert.Equal("[SalesOrderHeader]", index.Table);
        Assert.Equal(["[Status]"], index.Equality);
        Assert.Equal(["[PurchaseOrderNumber]", "[TotalDue]"], index.Include);
        Assert.Equal(
            "CREATE NONCLUSTERED INDEX [IX_SalesOrderHeader_Status_Inc]\nON [Sales].[SalesOrderHeader] ([Status])\nINCLUDE ([PurchaseOrderNumber], [TotalDue])",
            index.CreateStatement);
        var warning = Assert.Single(s.Warnings);
        Assert.Equal(PlanWarningKind.ImplicitConversion, warning.Kind);
        Assert.Contains("CONVERT_IMPLICIT(int,", warning.Text);
        Assert.Contains(s.Root!.Descendants(), o => o.Predicates.Any(p => p.StartsWith("Predicate: ") && p.Contains("CONVERT_IMPLICIT")));
    }

    [Fact]
    public void ActualPlanCarriesRuntimeCounters()
    {
        var s = PlanFixtures.Statement("actual");
        Assert.True(s.IsActual);
        var scan = s.Root!.Descendants().First(o => o.PhysicalOp == "Clustered Index Scan");
        Assert.Equal(22105, scan.ActualRows);
        Assert.Equal(121317, scan.ActualRowsRead);
        Assert.Equal(1, scan.ActualExecutions);
        Assert.Equal(1238, scan.ActualLogicalReads);
        Assert.Equal(11, scan.ActualElapsedMs);
        Assert.Equal(22105 / 30501.7, scan.EstimateRatio!.Value, 3);
        Assert.False(scan.BadEstimate);
        Assert.Equal(245, s.Root.ActualRows);
    }

    [Fact]
    public void CostPercentIsOwnCostOverTheStatementTotal()
    {
        var s = PlanFixtures.Statement("nested-loops");
        var nested = s.Root!;
        var children = nested.Children.Sum(c => c.SubtreeCost);
        Assert.Equal(nested.SubtreeCost - children, nested.OwnCost, 10);
        Assert.Equal(nested.OwnCost / nested.SubtreeCost * 100, nested.CostPercent, 6);
        // Every operator's share, added up, is the whole statement.
        Assert.Equal(100, s.Root!.Descendants().Sum(o => o.CostPercent), 6);
        Assert.Equal(100, PlanFixtures.Statement("parallel").Root!.Descendants().Sum(o => o.CostPercent), 6);
    }

    [Fact]
    public void OwnCostNeverGoesBelowZero()
    {
        // A child priced above its parent, as a parallel plan can do.
        var xml = Wrap("""
            <RelOp NodeId="0" PhysicalOp="Parallelism" LogicalOp="Gather Streams" EstimateRows="1" EstimatedTotalSubtreeCost="1">
              <Parallelism><RelOp NodeId="1" PhysicalOp="Table Scan" LogicalOp="Table Scan" EstimateRows="1" EstimatedTotalSubtreeCost="1.5"><TableScan/></RelOp></Parallelism>
            </RelOp>
            """);
        var root = ShowPlanParser.Parse(xml).Statements.Single().Root!;
        Assert.Equal(0, root.OwnCost);
        Assert.Equal(0, root.CostPercent);
        Assert.Equal(100, root.Children[0].CostPercent);
    }

    [Fact]
    public void RuntimeCountersAreSummedOverThreadsAndTimeIsTheSlowestThread()
    {
        var xml = Wrap("""
            <RelOp NodeId="0" PhysicalOp="Table Scan" LogicalOp="Table Scan" EstimateRows="1000" EstimatedTotalSubtreeCost="1">
              <RunTimeInformation>
                <RunTimeCountersPerThread Thread="0" ActualRows="0" ActualElapsedms="1" ActualCPUms="1" ActualExecutions="1" ActualLogicalReads="0"/>
                <RunTimeCountersPerThread Thread="1" ActualRows="400" ActualElapsedms="30" ActualCPUms="25" ActualExecutions="1" ActualLogicalReads="10"/>
                <RunTimeCountersPerThread Thread="2" ActualRows="600" ActualElapsedms="20" ActualCPUms="18" ActualExecutions="1" ActualLogicalReads="12"/>
              </RunTimeInformation>
              <TableScan/>
            </RelOp>
            """);
        var op = ShowPlanParser.Parse(xml).Statements.Single().Root!;
        Assert.Equal(1000, op.ActualRows);
        Assert.Equal(3, op.ActualExecutions);
        Assert.Equal(30, op.ActualElapsedMs);
        Assert.Equal(44, op.ActualCpuMs);
        Assert.Equal(22, op.ActualLogicalReads);
        Assert.Equal(3, op.ActualThreads);
        Assert.False(op.BadEstimate);
    }

    [Theory]
    [InlineData(1000, 100, true)]
    [InlineData(100, 1000, true)]
    [InlineData(1000, 150, false)]
    [InlineData(12, 1, false)]
    [InlineData(5000, 0, true)]
    [InlineData(0, 5000, true)]
    public void BadEstimateIsTenTimesOffWithEnoughRows(long actual, double estimated, bool bad)
    {
        var op = new PlanOperator { NodeId = 0, PhysicalOp = "x", LogicalOp = "x", EstimatedRows = estimated, ActualRows = actual };
        Assert.Equal(bad, op.BadEstimate);
    }

    [Fact]
    public void EstimateIsOverAllExecutions()
    {
        var op = new PlanOperator { NodeId = 0, PhysicalOp = "x", LogicalOp = "x", EstimatedRows = 10, EstimatedExecutions = 100, ActualRows = 1000 };
        Assert.Equal(1000, op.EstimatedRowsAllExecutions);
        Assert.Equal(1, op.EstimateRatio);
        Assert.False(op.BadEstimate);
    }

    [Fact]
    public void WarningsOfEveryKindAreRecognised()
    {
        // Synthetic: a server only produces these under the right data, which a fixture should not depend on.
        var xml = Wrap("""
            <RelOp NodeId="0" PhysicalOp="Nested Loops" LogicalOp="Inner Join" EstimateRows="1" EstimatedTotalSubtreeCost="1">
              <Warnings NoJoinPredicate="1">
                <ColumnsWithNoStatistics><ColumnReference Database="[d]" Schema="[s]" Table="[t]" Column="c"/></ColumnsWithNoStatistics>
                <SpillToTempDb SpillLevel="1" SpilledThreadCount="2"/>
                <SortSpillDetails GrantedMemoryKb="1024" UsedMemoryKb="900" WritesToTempDb="5" ReadsFromTempDb="5"/>
                <Wait WaitType="MEMORY_GRANT" WaitTime="120"/>
                <MemoryGrantWarning GrantWarningKind="Excessive Grant" RequestedMemory="1000" GrantedMemory="1000" MaxUsedMemory="10"/>
              </Warnings>
              <NestedLoops/>
            </RelOp>
            """);
        var kinds = ShowPlanParser.Parse(xml).Statements.Single().Root!.Warnings.Select(w => w.Kind).ToList();
        Assert.Equal(
            [PlanWarningKind.MissingJoinPredicate, PlanWarningKind.NoStatistics, PlanWarningKind.Spill, PlanWarningKind.Spill, PlanWarningKind.Wait, PlanWarningKind.MemoryGrant],
            kinds);
        Assert.Equal("No statistics on [t].[c]", ShowPlanParser.Parse(xml).Statements.Single().Root!.Warnings[1].Text);
    }

    [Fact]
    public void SeveralStatementsAndNoPlanStatements()
    {
        var xml = $$"""
            <ShowPlanXML xmlns="http://schemas.microsoft.com/sqlserver/2004/07/showplan" Build="1.2">
              <BatchSequence><Batch><Statements>
                <StmtSimple StatementText="SET NOCOUNT ON" StatementType="SET ON/OFF"/>
                <StmtSimple StatementText="SELECT 1" StatementType="SELECT" StatementSubTreeCost="0.5"><QueryPlan><RelOp NodeId="0" PhysicalOp="Constant Scan" LogicalOp="Constant Scan" EstimateRows="1" EstimatedTotalSubtreeCost="0.5"><ConstantScan/></RelOp></QueryPlan></StmtSimple>
                <StmtSimple StatementText="SELECT 2" StatementType="SELECT"><QueryPlan><RelOp NodeId="0" PhysicalOp="Constant Scan" LogicalOp="Constant Scan" EstimateRows="1" EstimatedTotalSubtreeCost="0.25"><ConstantScan/></RelOp></QueryPlan></StmtSimple>
              </Statements></Batch></BatchSequence>
            </ShowPlanXML>
            """;
        var doc = ShowPlanParser.Parse(xml);
        Assert.Equal("1.2", doc.ServerBuild);
        Assert.Equal(["SELECT 1", "SELECT 2"], doc.Statements.Select(s => s.Text));
        Assert.Equal([0, 1], doc.Statements.Select(s => s.Index));
        Assert.Equal(0.25, doc.Statements[1].Cost);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not xml")]
    [InlineData("<a/>")]
    [InlineData("<!DOCTYPE x [<!ENTITY e \"y\">]><ShowPlanXML xmlns=\"http://schemas.microsoft.com/sqlserver/2004/07/showplan\"/>")]
    public void NotShowplanXmlIsRefused(string xml)
    {
        Assert.False(ShowPlanParser.TryParse(xml, out _));
        if (xml.Length > 0) Assert.Throws<FormatException>(() => ShowPlanParser.Parse(xml));
    }

    [Fact]
    public void MissingIndexNamesAreTruncatedToWhatSqlServerAllows()
    {
        var index = new MissingIndex(50, "[d]", "[s]", "[T]", [$"[{new string('a', 200)}]"], [], []);
        Assert.True(index.CreateStatement.Split('\n')[0]["CREATE NONCLUSTERED INDEX [".Length..^1].Length <= 128);
    }

    private static string Wrap(string relOp) => $$"""
        <ShowPlanXML xmlns="http://schemas.microsoft.com/sqlserver/2004/07/showplan">
          <BatchSequence><Batch><Statements>
            <StmtSimple StatementText="SELECT 1" StatementType="SELECT"><QueryPlan>{{relOp}}</QueryPlan></StmtSimple>
          </Statements></Batch></BatchSequence>
        </ShowPlanXML>
        """;
}
