using Kiln.Data.References;

namespace Kiln.Tests.References;

/// <summary>Where a module uses one column, dbo.Orders.Status, told from the columns of the same name that other tables have.</summary>
public class ModuleColumnsTests
{
    // dbo.Invoices has a Status too, dbo.Customers has none, and dbo.OrdersSynonym is dbo.Orders.
    private static ColumnOwner Owner(string? server, string? database, string? schema, string name)
    {
        if (server is not null || database is not (null or "Shop") || schema is not (null or "dbo")) return ColumnOwner.Unknown;
        return name.ToUpperInvariant() switch
        {
            "ORDERS" or "ORDERSSYNONYM" => ColumnOwner.Target,
            "INVOICES" => ColumnOwner.Has,
            "CUSTOMERS" => ColumnOwner.HasNot,
            _ => ColumnOwner.Unknown,
        };
    }

    // Each use as `line usage`, with ~ for one that is in a string, ? for one that cannot be told and * for all columns.
    private static string Uses(string body, string head = "CREATE PROCEDURE dbo.p AS\n") =>
        string.Join(", ", ModuleNames.FindColumn(head + body, "Status", Owner).Select(u =>
            $"{u.Line - 1} {u.Usage}{(u.All ? "*" : "")}{u.Source switch { ReferenceSource.Dynamic => "~", ReferenceSource.Possible => "?", _ => "" }}"));

    [Theory]
    [InlineData("SELECT Status FROM dbo.Orders", "1 Select")]
    [InlineData("SELECT o.[status] FROM Orders AS o", "1 Select")]
    [InlineData("SELECT dbo.Orders.Status FROM dbo.Orders", "1 Select")]
    [InlineData("SELECT 1 FROM Shop.dbo.OrdersSynonym WHERE Status = 1", "1 Select")]
    [InlineData("SELECT i.Status FROM dbo.Orders o JOIN dbo.Invoices i ON i.Id = o.Id", "")]
    [InlineData("SELECT o.Id\nFROM dbo.Orders o JOIN dbo.Invoices i\nON i.Status = o.Status", "3 Select")]
    [InlineData("SELECT Status FROM dbo.Orders o JOIN dbo.Customers c ON c.Id = o.Id", "1 Select")]
    [InlineData("SELECT Status FROM dbo.Orders o JOIN dbo.Nobody n ON n.Id = o.Id", "1 Select?")]
    [InlineData("SELECT Status FROM dbo.Invoices", "")]
    [InlineData("SELECT Id FROM dbo.Orders ORDER BY Status", "1 Select")]
    [InlineData("SELECT Id AS Status FROM dbo.Orders ORDER BY Status", "")]
    [InlineData("SELECT DATEPART(Status, Id) FROM dbo.Orders", "")]
    [InlineData("SELECT Id FROM dbo.Orders -- Status", "")]
    public void A_column_belongs_to_the_table_it_is_read_from(string body, string expected) => Assert.Equal(expected, Uses(body));

    [Theory]
    // The inner table has none, so it is the outer one's.
    [InlineData("SELECT 1 FROM dbo.Orders WHERE EXISTS (SELECT 1 FROM dbo.Customers WHERE Status = 1)", "1 Select")]
    [InlineData("SELECT 1 FROM dbo.Orders WHERE EXISTS (SELECT 1 FROM dbo.Invoices WHERE Status = 1)", "")]
    [InlineData("SELECT x.Status FROM (\nSELECT Status FROM dbo.Orders) x", "2 Select")]
    [InlineData("WITH c AS (\nSELECT Status FROM dbo.Orders)\nSELECT Status FROM c", "2 Select")]
    [InlineData("WITH Orders AS (SELECT 1 AS Status) SELECT Status FROM Orders", "")]
    [InlineData("SELECT Status FROM dbo.Orders o CROSS APPLY STRING_SPLIT(o.Tags, ',') s", "1 Select")]
    [InlineData("SELECT Status FROM dbo.Orders o CROSS APPLY OPENJSON(o.Doc) WITH (Status int) j", "1 Select?")]
    public void Queries_in_queries_are_looked_through_from_the_inside_out(string body, string expected) => Assert.Equal(expected, Uses(body));

    [Theory]
    [InlineData("CREATE TABLE #t (Id int);\nSELECT Status FROM dbo.Orders o JOIN #t t ON t.Id = o.Id", "2 Select")]
    [InlineData("CREATE TABLE #t (Id int, Status int);\nSELECT t.Status FROM dbo.Orders o JOIN #t t ON t.Id = o.Id", "")]
    [InlineData("SELECT Id INTO #t FROM dbo.Orders;\nSELECT Status FROM dbo.Orders o JOIN #t t ON t.Id = o.Id", "2 Select")]
    [InlineData("DECLARE @t TABLE (Id int);\nSELECT Status FROM dbo.Orders o JOIN @t t ON t.Id = o.Id", "2 Select")]
    [InlineData("SELECT Status FROM dbo.Orders o JOIN #elsewhere t ON t.Id = o.Id", "1 Select?")]
    public void Temp_tables_and_variables_have_the_columns_they_were_made_with(string body, string expected) => Assert.Equal(expected, Uses(body));

    [Theory]
    [InlineData("UPDATE dbo.Orders SET Status = 1", "1 Update")]
    [InlineData("UPDATE dbo.Orders SET Id = 1\nWHERE Status = 2", "2 Select")]
    [InlineData("UPDATE o SET Status = i.Status FROM dbo.Orders o JOIN dbo.Invoices i ON i.Id = o.Id", "1 Update")]
    [InlineData("UPDATE i SET Status =\no.Status FROM dbo.Orders o JOIN dbo.Invoices i ON i.Id = o.Id", "2 Select")]
    [InlineData("DELETE dbo.Orders WHERE Status = 1", "1 Select")]
    [InlineData("INSERT dbo.Orders (Id, Status) VALUES (1, 2)", "1 Insert")]
    [InlineData("INSERT dbo.Orders (Id) SELECT Status FROM dbo.Invoices", "")]
    [InlineData("INSERT dbo.Invoices (Id, Status)\nSELECT Id, Status FROM dbo.Orders", "2 Select")]
    [InlineData("MERGE dbo.Orders AS t USING dbo.Invoices AS s ON s.Id = t.Id\nWHEN MATCHED THEN UPDATE SET Status = s.Status\nWHEN NOT MATCHED THEN INSERT (Status) VALUES (s.Status);", "2 Update, 3 Insert")]
    [InlineData("DELETE dbo.Orders OUTPUT deleted.Status", "1 Select")]
    [InlineData("DELETE dbo.Invoices OUTPUT deleted.Status", "")]
    [InlineData("ALTER TABLE dbo.Orders ALTER COLUMN Status bigint", "1 Ddl")]
    [InlineData("ALTER TABLE dbo.Orders DROP COLUMN Status", "1 Ddl")]
    [InlineData("CREATE INDEX i ON dbo.Orders (Status)", "1 Ddl")]
    public void Changes_are_told_from_reads(string body, string expected) => Assert.Equal(expected, Uses(body));

    [Theory]
    [InlineData("SELECT * FROM dbo.Orders", "1 Select*")]
    [InlineData("SELECT i.* FROM dbo.Orders o JOIN dbo.Invoices i ON i.Id = o.Id", "")]
    [InlineData("SELECT o.* FROM dbo.Orders o JOIN dbo.Invoices i ON i.Id = o.Id", "1 Select*")]
    [InlineData("SELECT COUNT(*) FROM dbo.Orders", "")]
    [InlineData("IF EXISTS (SELECT * FROM dbo.Orders) PRINT 'x'", "")]
    [InlineData("INSERT dbo.Orders VALUES (1, 2)", "1 Insert*")]
    [InlineData("INSERT dbo.Orders DEFAULT VALUES", "")]
    [InlineData("SELECT * FROM dbo.Orders WHERE Status = 1", "1 Select*, 1 Select")]
    public void All_columns_at_once_are_said_to_be_that(string body, string expected) => Assert.Equal(expected, Uses(body));

    [Theory]
    [InlineData("IF UPDATE(Status)\nSELECT Status FROM inserted", "1 Select, 2 Select")]
    [InlineData("SELECT d.Status FROM deleted d JOIN dbo.Invoices i ON i.Id = d.Id", "1 Select")]
    public void A_triggers_two_tables_are_the_one_it_is_on(string body, string expected)
    {
        Assert.Equal(expected, Uses(body, "CREATE TRIGGER dbo.t ON dbo.Orders AFTER UPDATE AS\n"));
        Assert.Equal("", Uses(body, "CREATE TRIGGER dbo.t ON dbo.Invoices AFTER UPDATE AS\n"));
    }

    [Theory]
    [InlineData("EXEC('SELECT Status FROM dbo.Orders')", "1 Select~")]
    [InlineData("DECLARE @s nvarchar(max) = N'SELECT o.Status FROM dbo.Orders o WHERE ' + @w", "1 Select~")]
    [InlineData("DECLARE @s nvarchar(max) = N'SELECT i.Status FROM dbo.Orders o JOIN dbo.Invoices i ON ' + @w", "")]
    [InlineData("DECLARE @s nvarchar(max) = N'UPDATE dbo.Orders SET Status = 1 WHERE ' + @w", "1 Update~")]
    [InlineData("DECLARE @s nvarchar(max) = N'SELECT * FROM dbo.Orders WHERE ' + @w", "1 Select*~")]
    // Which table it is about is in some other piece.
    [InlineData("SET @s = @s + N' AND o.Status = 1'", "1 Select?")]
    [InlineData("SET @s = @s + N' AND Status = 1'", "1 Select?")]
    public void Sql_in_strings_is_read_too(string body, string expected) => Assert.Equal(expected, Uses(body));

    [Theory]
    [InlineData("PRINT 'Status changed'", "")]
    [InlineData("SELECT COL_LENGTH('dbo.Orders', 'Status')", "1 Unknown?")]
    [InlineData("EXEC sp_rename 'dbo.Orders.Status', 'State', 'COLUMN'", "1 Unknown?")]
    [InlineData("EXEC sp_rename 'dbo.Invoices.Status', 'State', 'COLUMN'", "")]
    public void Other_strings_count_only_when_they_name_the_column(string body, string expected) => Assert.Equal(expected, Uses(body));

    [Fact]
    public void It_says_where_in_the_line_the_name_is() =>
        Assert.Equal(9, Assert.Single(ModuleNames.FindColumn("CREATE VIEW dbo.v AS\nSELECT o.Status FROM dbo.Orders o", "Status", Owner)).At);
}
