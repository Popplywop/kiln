using Kiln.Data.Completion;

using static Kiln.Tests.Completion.TestSchema;

namespace Kiln.Tests.Completion;

/// <summary>Completion inside the shapes real queries have: CTEs, derived tables, subqueries, set operations, DML around them.</summary>
public class QueryShapeTests
{
    // 80 lines that belong to the same statement and end in a comma.
    private static readonly string Long = string.Concat(Enumerable.Range(0, 80).Select(i => $"    {i} AS filler{i},\n"));

    private const string Recent = "recent AS (SELECT SalesOrderID, OrderDate AS placed, TotalDue * 2 AS doubled FROM Sales.SalesOrderHeader)";

    public static TheoryData<string, string, string> Shapes => new()
    {
        // CTEs
        { "cte alias", $"WITH {Recent}\nSELECT r.| FROM recent r", "placed doubled" },
        { "cte bare name", $"WITH {Recent}\nSELECT recent.| FROM recent", "placed" },
        { "cte unqualified", $"WITH {Recent}\nSELECT pl| FROM recent", "placed" },
        { "cte where", $"WITH {Recent}\nSELECT * FROM recent WHERE pl|", "placed" },
        { "cte order by", $"WITH {Recent}\nSELECT * FROM recent ORDER BY pl|", "placed" },
        { "cte join on", $"WITH {Recent}\nSELECT * FROM Sales.Customer c JOIN recent r ON r.| = 1", "placed" },
        { "cte name after from", $"WITH {Recent}\nSELECT * FROM rec|", "recent" },
        { "cte name after join", $"WITH {Recent}\nSELECT * FROM Sales.Customer c JOIN rec|", "recent" },
        { "cte name in later cte", $"WITH {Recent}, b AS (SELECT * FROM rec|)\nSELECT 1", "recent" },
        { "cte chain", $"WITH {Recent}, b AS (SELECT r.placed AS p2 FROM recent r)\nSELECT b.| FROM b", "p2" },
        { "cte star of cte", $"WITH {Recent}, b AS (SELECT * FROM recent)\nSELECT b.| FROM b", "placed doubled" },
        { "cte body being typed", $"WITH {Recent}, b AS (SELECT r.| FROM recent r)\nSELECT * FROM b", "placed" },
        { "cte in subquery", $"WITH {Recent}\nSELECT * FROM Sales.Customer c WHERE c.CustomerID IN (SELECT r.| FROM recent r)", "placed" },
        { "cte leading semicolon", $"SELECT 1\n;WITH {Recent}\nSELECT r.| FROM recent r", "placed" },
        { "cte insert select", $"WITH {Recent}\nINSERT INTO dbo.Orders (OrderID)\nSELECT r.| FROM recent r", "placed" },
        { "cte insert select no columns", $"WITH {Recent}\nINSERT INTO dbo.Orders\nSELECT r.| FROM recent r", "placed" },
        { "cte insert no into", $"WITH {Recent}\nINSERT dbo.Orders SELECT r.| FROM recent r", "placed" },
        { "cte update", $"WITH {Recent}\nUPDATE r SET r.| = 1 FROM recent r", "placed" },
        { "cte update direct", $"WITH {Recent}\nUPDATE recent SET pl| = 1", "placed" },
        { "cte delete", $"WITH {Recent}\nDELETE r FROM recent r WHERE r.|", "placed" },
        { "cte merge", $"WITH {Recent}\nMERGE dbo.Orders AS t USING recent AS s ON t.OrderID = s.|", "placed" },
        { "cte select into", $"WITH {Recent}\nSELECT r.| INTO #x FROM recent r", "placed" },
        { "cte in view", $"CREATE VIEW v AS\nWITH {Recent}\nSELECT r.| FROM recent r", "placed" },
        { "cte in create or alter view", $"CREATE OR ALTER VIEW dbo.v AS WITH {Recent} SELECT r.| FROM recent r", "placed" },
        { "cte in proc", $"CREATE PROC p AS\nBEGIN\n  SET NOCOUNT ON;\n  WITH {Recent}\n  SELECT r.| FROM recent r\nEND", "placed" },
        { "cte in proc no semicolon", $"CREATE PROC p @a int AS\nWITH {Recent}\nSELECT r.| FROM recent r", "placed" },
        { "cte in begin", $"IF 1 = 1\nBEGIN\n  WITH {Recent}\n  SELECT r.| FROM recent r\nEND", "placed" },
        { "cte in function", $"CREATE FUNCTION f() RETURNS TABLE AS RETURN (WITH {Recent} SELECT r.| FROM recent r)", "placed" },
        { "cte after declare", $"DECLARE @x int = 1;\nWITH {Recent}\nSELECT r.| FROM recent r", "placed" },
        { "cte after unterminated", $"DECLARE @x int = 1\nWITH {Recent}\nSELECT r.| FROM recent r", "placed" },
        { "cte cursor", $"DECLARE c CURSOR FOR WITH {Recent} SELECT r.| FROM recent r", "placed" },
        { "cte comments", $"WITH -- the recent ones\n{Recent} /* , nothing */\n-- now read\nSELECT r.| FROM recent r", "placed" },
        { "cte with union body", "WITH a AS (SELECT CustomerID AS x FROM Sales.Customer UNION ALL SELECT ProductID FROM Production.Product)\nSELECT a.| FROM a", "x" },
        { "cte union main second", $"WITH {Recent}\nSELECT 1 FROM recent UNION ALL SELECT r.| FROM recent r", "placed" },
        { "cte recursive body", "WITH tree AS (SELECT CustomerID AS id, StoreID AS parent FROM Sales.Customer UNION ALL SELECT c.CustomerID, c.StoreID FROM Sales.Customer c JOIN tree t ON t.|)\nSELECT 1", "id parent" },
        { "cte recursive name", "WITH tree AS (SELECT CustomerID AS id FROM Sales.Customer UNION ALL SELECT 1 FROM tr|)\nSELECT 1", "tree" },
        { "cte recursive main", "WITH tree AS (SELECT CustomerID AS id FROM Sales.Customer UNION ALL SELECT t.id + 1 FROM tree t)\nSELECT t.| FROM tree t", "id" },
        { "cte long before", $"WITH {Recent}\nSELECT\n{Long}    r.|\nFROM recent r", "placed" },
        { "cte long body", $"WITH big AS (SELECT\n{Long}    1 AS wanted FROM Sales.Customer)\nSELECT b.| FROM big b", "wanted" },
        { "cte many", "WITH " + string.Concat(Enumerable.Range(0, 30).Select(i => $"c{i} AS (\n  SELECT CustomerID AS v{i}\n  FROM Sales.Customer\n),\n")) + "z AS (SELECT 1 AS one)\nSELECT a.| FROM c0 a", "v0" },
        { "long select then from", $"SELECT soh.|,\n{Long}    1 AS last\nFROM Sales.SalesOrderHeader soh", "OrderDate" },

        // Derived tables and subqueries
        { "derived alias", "SELECT d.| FROM (SELECT CustomerID AS cid FROM Sales.Customer) d", "cid" },
        { "derived unqualified", "SELECT ci| FROM (SELECT CustomerID AS cid FROM Sales.Customer) d", "cid" },
        { "derived where", "SELECT * FROM (SELECT CustomerID AS cid FROM Sales.Customer) AS d WHERE d.|", "cid" },
        { "derived in join", "SELECT * FROM Sales.Customer c JOIN (SELECT CustomerID AS cid, COUNT(*) AS n FROM Sales.SalesOrderHeader GROUP BY CustomerID) o ON o.|", "cid n" },
        { "derived nested", "SELECT x.| FROM (SELECT d.cid AS deep FROM (SELECT CustomerID AS cid FROM Sales.Customer) d) x", "deep" },
        { "derived nested inside", "SELECT * FROM (SELECT d.| FROM (SELECT CustomerID AS cid FROM Sales.Customer) d) x", "cid" },
        { "derived union", "SELECT x.| FROM (SELECT CustomerID AS cid FROM Sales.Customer UNION SELECT OrderID FROM dbo.Orders) x", "cid" },
        { "derived long", $"SELECT x.| FROM (SELECT\n{Long}    1 AS wanted FROM Sales.Customer) x", "wanted" },
        { "derived double parens", "SELECT x.| FROM ((SELECT CustomerID AS cid FROM Sales.Customer)) x", "cid" },
        { "derived window function", "SELECT * FROM (SELECT *, ROW_NUMBER() OVER (PARTITION BY CustomerID ORDER BY OrderDate DESC) AS rn FROM Sales.SalesOrderHeader) t WHERE t.|", "rn OrderDate" },
        { "derived case alias", "SELECT d.| FROM (SELECT CASE WHEN Status = 1 THEN 'a' ELSE 'b' END AS kind FROM Sales.SalesOrderHeader) d", "kind" },
        { "derived string alias", "SELECT d.| FROM (SELECT Status AS 'The Status', TotalDue AS [Total Due] FROM Sales.SalesOrderHeader) d", "The~Status Total~Due" },
        { "derived scalar subquery column", "SELECT d.| FROM (SELECT (SELECT MAX(OrderDate) FROM Sales.SalesOrderHeader) AS newest FROM Sales.Customer) d", "newest" },
        { "values table", "SELECT v.| FROM (VALUES (1, 'a'), (2, 'b')) AS v (id, label)", "id label" },
        { "cross apply", "SELECT o.| FROM Sales.Customer c CROSS APPLY (SELECT TOP 1 OrderDate AS newest FROM Sales.SalesOrderHeader h WHERE h.CustomerID = c.CustomerID ORDER BY OrderDate DESC) o", "newest" },
        { "cross apply inside", "SELECT * FROM Sales.Customer c CROSS APPLY (SELECT TOP (1) h.| FROM Sales.SalesOrderHeader h WHERE h.CustomerID = c.CustomerID) o", "OrderDate" },
        { "cross apply outer alias", "SELECT * FROM Sales.Customer c OUTER APPLY (SELECT 1 AS x FROM Sales.SalesOrderHeader h WHERE h.CustomerID = c.|) o", "PersonID" },
        { "parenthesized join", "SELECT d.| FROM Sales.SalesOrderHeader h LEFT JOIN (Sales.SalesOrderDetail d JOIN Production.Product p ON p.ProductID = d.ProductID) ON 1 = 1", "OrderQty" },
        { "in subquery", "SELECT * FROM Sales.Customer WHERE CustomerID IN (SELECT Cus| FROM Sales.SalesOrderHeader)", "CustomerID" },
        { "in subquery after from", "SELECT * FROM Sales.Customer WHERE CustomerID IN (SELECT CustomerID FROM Sales.SalesOrderHeader WHERE Ord|)", "OrderDate" },
        { "in subquery unclosed", "SELECT * FROM Sales.Customer WHERE CustomerID IN (SELECT CustomerID FROM Sales.SalesOrderHeader h WHERE h.|", "OrderDate" },
        { "exists nested", "SELECT * FROM Sales.Customer c WHERE NOT EXISTS (SELECT 1 FROM Sales.SalesOrderHeader h WHERE h.CustomerID = c.CustomerID AND EXISTS (SELECT 1 FROM Sales.SalesOrderDetail d WHERE d.SalesOrderID = h.|))", "OrderDate" },
        { "scalar subquery in select", "SELECT (SELECT MAX(h.|) FROM Sales.SalesOrderHeader h) FROM Sales.Customer", "OrderDate" },
        { "subquery table name", "SELECT * FROM Sales.Customer c WHERE EXISTS (SELECT 1 FROM Sales.|)", "SalesOrderHeader" },
        { "case in on", "SELECT * FROM Sales.Customer c JOIN Sales.SalesOrderHeader h ON h.CustomerID = CASE WHEN c.| = 1 THEN 1 END", "StoreID" },
        { "aggregate argument", "SELECT SUM(h.|) FROM Sales.SalesOrderHeader h", "TotalDue" },
        { "order by alias", "SELECT TotalDue * 2 AS doubled FROM Sales.SalesOrderHeader ORDER BY dou|", "doubled" },
        { "group by", "SELECT 1 FROM Sales.SalesOrderHeader h GROUP BY h.|", "OrderDate" },
        { "having", "SELECT 1 FROM Sales.SalesOrderHeader h GROUP BY h.Status HAVING MAX(h.|) > 1", "OrderDate" },
        { "over partition", "SELECT ROW_NUMBER() OVER (PARTITION BY h.| ORDER BY 1) FROM Sales.SalesOrderHeader h", "OrderDate" },
        { "union second", "SELECT CustomerID FROM Sales.Customer UNION ALL SELECT h.| FROM Sales.SalesOrderHeader h", "OrderDate" },
        { "union first", "SELECT c.| FROM Sales.Customer c UNION ALL SELECT 1 FROM Sales.SalesOrderHeader h", "StoreID" },
        { "pivot source", "SELECT p.| FROM (SELECT Status, TotalDue FROM Sales.SalesOrderHeader) s PIVOT (SUM(TotalDue) FOR Status IN ([1], [2])) p", "1 2" },

        // Script-made tables
        { "temp create", "CREATE TABLE #t (id int, name varchar(10));\nSELECT t.| FROM #t t", "id name" },
        { "temp into from cte", $"WITH {Recent}\nSELECT placed, doubled INTO #t FROM recent;\nSELECT t.| FROM #t t", "placed doubled" },
        { "temp into star", "SELECT * INTO #t FROM Sales.Customer;\nSELECT #t.| FROM #t", "StoreID" },
        { "table variable", "DECLARE @t TABLE (id int, name varchar(10));\nSELECT t.| FROM @t t", "id name" },
        { "table variable unqualified", "DECLARE @t TABLE (id int, name varchar(10));\nSELECT na| FROM @t", "name" },
        { "table variable insert", "DECLARE @t TABLE (id int, name varchar(10));\nINSERT INTO @t (|)", "id name" },
        { "cte over temp", "CREATE TABLE #t (id int);\nWITH a AS (SELECT id AS renamed FROM #t)\nSELECT a.| FROM a", "renamed" },

        // DML
        { "insert select", "INSERT INTO dbo.Orders (OrderID)\nSELECT h.| FROM Sales.SalesOrderHeader h", "TotalDue" },
        { "update from", "UPDATE o SET o.Total = h.| FROM dbo.Orders o JOIN Sales.SalesOrderHeader h ON 1 = 1", "TotalDue" },
        { "update from subquery", "UPDATE o SET o.Total = x.| FROM dbo.Orders o JOIN (SELECT SUM(TotalDue) AS s FROM Sales.SalesOrderHeader) x ON 1 = 1", "s" },
        { "update set column", "UPDATE dbo.Orders SET To|", "Total" },
        { "update output", "UPDATE dbo.Orders SET Total = 1 OUTPUT inserted.|", "Total" },
        { "delete output", "DELETE FROM dbo.Orders OUTPUT deleted.| WHERE 1 = 1", "Total" },
        { "insert output", "INSERT INTO dbo.Orders (OrderID) OUTPUT inserted.| VALUES (1)", "Total" },
        { "merge source subquery", "MERGE dbo.Orders t USING (SELECT CustomerID AS cid FROM Sales.Customer) s ON t.OrderID = s.|", "cid" },
        { "merge insert values", "MERGE dbo.Orders t USING Sales.Customer s ON 1 = 1 WHEN NOT MATCHED THEN INSERT (OrderID) VALUES (s.|)", "StoreID" },
        { "merge update set", "MERGE dbo.Orders t USING Sales.Customer s ON 1 = 1 WHEN MATCHED THEN UPDATE SET t.|", "Total" },

        // Functions that return tables
        { "string_split", "SELECT s.| FROM STRING_SPLIT('a,b', ',') s", "value" },
        { "openjson", "SELECT j.| FROM OPENJSON(@j) j", "key value type" },
        { "openjson with", "SELECT j.| FROM OPENJSON(@j) WITH (id int '$.id', name nvarchar(50) '$.name') j", "id name" },
        { "openjson with as", "SELECT j.| FROM Sales.Customer c CROSS APPLY OPENJSON(c.x, '$.a') WITH (id int, doc nvarchar(max) AS JSON) AS j", "id doc" },

        // Half typed
        { "typing cte, no main yet", "WITH a AS (SELECT CustomerID AS cid FROM Sales.Customer)\nSELECT a.|", "cid" },
        { "typing cte, nothing closed", "WITH a AS (SELECT c.| FROM Sales.Customer c", "StoreID" },
        { "typing cte body before the next statement", "WITH a AS (SELECT * FROM Sales.Customer c WHERE c.|\n\nSELECT * FROM dbo.Orders", "StoreID" },
        { "typing second cte unclosed", $"WITH {Recent}, b AS (SELECT * FROM recent r WHERE r.|", "placed" },
        { "typing derived unclosed", "SELECT * FROM (SELECT h.| FROM Sales.SalesOrderHeader h", "OrderDate" },
        { "typing join after derived", "SELECT * FROM (SELECT CustomerID AS cid FROM Sales.Customer) d JOIN Sales.SalesOrderHeader h ON h.CustomerID = d.|", "cid" },
        { "typing where after cte", $"WITH {Recent}\nSELECT * FROM recent r WHERE r.placed > 1 AND r.|", "doubled" },
        { "typing with statement after", $"WITH {Recent}\nSELECT * FROM recent r WHERE r.|\nSELECT * FROM dbo.Orders o", "doubled" },
        { "typing exists", "SELECT * FROM Sales.Customer c WHERE EXISTS (SELECT 1 FROM Sales.SalesOrderHeader h WHERE h.CustomerID = c.|", "StoreID" },
        { "typing select list of cte main", $"WITH {Recent}\nSELECT r.placed, r.|\nFROM recent r\nWHERE 1 = 1", "doubled" },
        { "everything with an empty word", $"WITH {Recent}\nSELECT | FROM recent", "placed doubled" },

        // Neighbours without semicolons
        { "after set nocount", $"SET NOCOUNT ON\nUPDATE o SET o.| = 1 FROM dbo.Orders o", "Total" },
        { "after a label", "DONE:\nSELECT o.| FROM dbo.Orders o", "Total" },
        { "after values", "INSERT INTO dbo.Orders VALUES (1, 2)\nSELECT o.| FROM dbo.Orders o", "Total" },
        { "after insert exec", "INSERT INTO #r EXEC dbo.p 1\nSELECT o.| FROM dbo.Orders o", "Total" },
        { "if exists then", "IF EXISTS (SELECT 1 FROM Sales.Customer)\n  SELECT o.| FROM dbo.Orders o", "Total" },
        { "while then", "WHILE (1 = 1)\n  DELETE o FROM dbo.Orders o WHERE o.|", "Total" },
        { "try catch", $"BEGIN TRY\n  WITH {Recent} SELECT r.| FROM recent r\nEND TRY\nBEGIN CATCH\nEND CATCH", "placed" },
        { "xmlnamespaces", $"WITH XMLNAMESPACES ('u' AS n), {Recent}\nSELECT r.| FROM recent r", "placed" },
        { "parenthesized union", "SELECT x.| FROM ((SELECT CustomerID AS cid FROM Sales.Customer) UNION (SELECT 1)) x", "cid" },
        { "unpivot", "SELECT u.| FROM (SELECT 1 AS id, 2 AS jan, 3 AS feb) s UNPIVOT (amount FOR month IN (jan, feb)) u", "id amount month" },
        { "pivot keeps the rest", "SELECT p.| FROM (SELECT CustomerID, Status, TotalDue FROM Sales.SalesOrderHeader) AS s PIVOT (SUM(TotalDue) FOR Status IN ([1], [2])) AS p", "CustomerID 1 2" },
        { "delete alias", "DELETE o OUTPUT deleted.| FROM dbo.Orders o", "Total" },
        { "output offers the row sets", "UPDATE dbo.Orders SET Total = 1 OUTPUT ins|", "inserted" },
        { "merge output", "MERGE dbo.Orders t USING Sales.Customer s ON 1 = 1 WHEN MATCHED THEN UPDATE SET Total = 1 OUTPUT inserted.|;", "Total" },
        { "order by alias after union", "SELECT CustomerID AS cid FROM Sales.Customer UNION SELECT 1 FROM dbo.Orders ORDER BY ci|", "cid" },
    };

    [Theory]
    [MemberData(nameof(Shapes))]
    public void The_names_a_query_makes_are_offered(string shape, string script, string expected)
    {
        var labels = Labels(script);
        var missing = expected.Split(' ').Select(e => e.Replace('~', ' ')).Where(e => !labels.Contains(e)).ToList();
        Assert.True(missing.Count == 0, $"{shape}: no {string.Join(", ", missing)} in [{string.Join(", ", labels.Take(8))}]");
    }

    [Theory]
    // The other query of a UNION, and the statement next door, each with an alias of the same name.
    [InlineData("SELECT x.CustomerID FROM Sales.Customer x UNION ALL SELECT x.| FROM dbo.Orders x")]
    [InlineData("SELECT * FROM Sales.Customer x WHERE x.CustomerID IN (1, 2)\nSELECT x.| FROM dbo.Orders x")]
    [InlineData("SELECT * FROM Sales.Customer x\nSET NOCOUNT ON\nDELETE x FROM dbo.Orders x WHERE x.|")]
    [InlineData("SELECT x.| FROM dbo.Orders x\nSELECT * FROM Sales.Customer x")]
    public void A_neighbours_tables_are_not_mixed_in(string script) => Assert.Equal(["OrderID", "Total"], Labels(script).Order());

    [Fact]
    public void Names_to_order_by_are_not_offered_where_they_cannot_be_used()
    {
        Assert.DoesNotContain("doubled", Labels("SELECT TotalDue * 2 AS doubled FROM Sales.SalesOrderHeader WHERE dou|"));
        Assert.DoesNotContain("doubled", Labels("SELECT TotalDue * 2 AS doubled, ROW_NUMBER() OVER (ORDER BY dou|) FROM Sales.SalesOrderHeader"));
    }

    [Fact]
    public void A_table_functions_columns_come_from_the_catalog()
    {
        var schema = new SchemaSnapshot([], [new("dbo", "ufnOrdersFor", RoutineKind.TableFunction, [new("@id", "int", false)]) { Columns = [new("OrderID", "int", false), new("Placed", "date", true)] }]);
        Assert.Equal(["OrderID", "Placed"], Labels("SELECT f.| FROM dbo.ufnOrdersFor(1) f", schema));
        Assert.Contains("Placed", Labels("SELECT * FROM dbo.ufnOrdersFor(1) WHERE Pl|", schema));
    }

    // A long script with no semicolon anywhere, with the cursor in a long query near its end: the usual reason not to read it all.
    [Fact]
    public void A_long_query_in_a_long_script_is_read_whole_and_quickly()
    {
        var before = string.Concat(Enumerable.Range(0, 600).Select(i => $"SELECT o.OrderID, o.Total -- {i}\nFROM dbo.Orders o\nJOIN Sales.Customer c ON c.CustomerID = o.OrderID\nWHERE o.Total > {i}\n\n"));
        var (script, at) = ($"{before}WITH {Recent}\nSELECT\n{Long}    r.", 0);
        at = script.Length;
        script += "\nFROM recent r\n" + before;
        SqlCompleter.Complete(script, at, Snapshot);
        var bytes = GC.GetAllocatedBytesForCurrentThread();
        var result = SqlCompleter.Complete(script, at, Snapshot);
        bytes = GC.GetAllocatedBytesForCurrentThread() - bytes;
        Assert.Contains(result.Items, i => i.Label == "placed");
        Assert.InRange(bytes, 0, 1_000_000);
    }
}
