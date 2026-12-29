using Kiln.Data.Catalog;
using Kiln.Data.References;
using Kiln.Data.Scripting;

namespace Kiln.Tests.References;

/// <summary>What the text of a module says about the objects it names: which, on which line, what for, and what is only in a string.</summary>
public class ModuleNamesTests
{
    private static string Proc(string body) => "CREATE PROCEDURE dbo.p @x int, @s sysname AS\n" + body;

    // Line, use and source of each time Orders is named in a procedure whose body starts on line 2.
    private static List<(int Line, ReferenceUsage Usage, ReferenceSource Source)> Orders(string body) =>
        [.. ModuleNames.Find(Proc(body), "Orders").Select(u => (u.Line, u.Usage, u.Source))];

    private static void Is(string body, ReferenceUsage usage, ReferenceSource source = ReferenceSource.Code) => Assert.Equal([(2, usage, source)], Orders(body));

    [Theory]
    [InlineData("SELECT * FROM dbo.Orders;", ReferenceUsage.Select)]
    [InlineData("SELECT 1 WHERE EXISTS (SELECT 1 FROM [dbo].[ORDERS] o);", ReferenceUsage.Select)]
    [InlineData("INSERT dbo.Orders (a) VALUES (1);", ReferenceUsage.Insert)]
    [InlineData("SELECT 1 AS a INTO dbo.Orders;", ReferenceUsage.Insert)]
    [InlineData("DELETE dbo.T OUTPUT deleted.a INTO dbo.Orders;", ReferenceUsage.Insert)]
    [InlineData("UPDATE dbo.Orders SET a = 1;", ReferenceUsage.Update)]
    [InlineData("DELETE FROM dbo.Orders WHERE a = 1;", ReferenceUsage.Delete)]
    [InlineData("MERGE dbo.Orders AS t USING dbo.S AS s ON t.a = s.a WHEN MATCHED THEN DELETE;", ReferenceUsage.Merge)]
    [InlineData("TRUNCATE TABLE dbo.Orders;", ReferenceUsage.Truncate)]
    [InlineData("EXEC dbo.Orders @x;", ReferenceUsage.Exec)]
    [InlineData("DECLARE @r int; EXEC @r = Orders;", ReferenceUsage.Exec)]
    [InlineData("SELECT dbo.Orders(1);", ReferenceUsage.Call)]
    [InlineData("SELECT * FROM dbo.Orders(1) f;", ReferenceUsage.Select)]
    [InlineData("DROP TABLE dbo.Orders;", ReferenceUsage.Ddl)]
    public void It_says_what_a_statement_does_with_the_object(string body, ReferenceUsage usage) => Is(body, usage);

    [Theory]
    [InlineData("UPDATE o SET a = 1 FROM dbo.Orders o JOIN dbo.T t ON t.a = o.a;", ReferenceUsage.Update)]
    [InlineData("DELETE o FROM dbo.T t JOIN dbo.Orders o ON t.a = o.a;", ReferenceUsage.Delete)]
    public void The_target_of_an_update_by_alias_is_the_table_behind_it(string body, ReferenceUsage usage) => Is(body, usage);

    [Theory]
    [InlineData("SELECT Orders FROM dbo.T;")]
    [InlineData("SELECT o.Orders, 1 AS Orders FROM dbo.T o;")]
    [InlineData("SELECT 1; -- dbo.Orders")]
    [InlineData("/* SELECT * FROM dbo.Orders */ SELECT 1;")]
    [InlineData("SELECT * FROM #Orders;")]
    [InlineData("DECLARE @Orders TABLE (a int); SELECT * FROM @Orders;")]
    [InlineData("WITH Orders AS (SELECT 1 AS a) SELECT * FROM Orders;")]
    [InlineData("DECLARE @o dbo.Orders;")]
    [InlineData("SELECT * FROM dbo.OrdersArchive;")]
    [InlineData("EXEC('SELECT Orders FROM dbo.T -- Orders');")]
    [InlineData("PRINT 'Reorders done';")]
    public void Columns_aliases_comments_ctes_temp_tables_and_types_are_not_the_object(string body) => Assert.Empty(Orders(body));

    [Fact]
    public void A_procedure_does_not_refer_to_itself_by_its_own_header_but_does_by_calling_itself()
    {
        var text = "CREATE PROCEDURE dbo.Orders AS\nIF 1 = 0\n    EXEC dbo.Orders;";

        Assert.Equal([(3, ReferenceUsage.Exec)], ModuleNames.Find(text, "Orders").Select(u => (u.Line, u.Usage)));
    }

    [Fact]
    public void The_table_a_trigger_is_on_is_a_reference()
    {
        var found = ModuleNames.Find("CREATE TRIGGER dbo.t\nON dbo.Orders AFTER INSERT AS\nINSERT dbo.Log SELECT a FROM inserted;");

        Assert.Equal([("Orders", 2, ReferenceUsage.TriggerOn), ("Log", 3, ReferenceUsage.Insert)], found.Select(u => (u.Name, u.Line, u.Usage)));
    }

    // ── Strings that are SQL ─────────────────────────────────────────────────

    [Theory]
    [InlineData("EXEC('SELECT * FROM dbo.Orders');", ReferenceUsage.Select)]
    [InlineData("EXEC sp_executesql N'UPDATE dbo.Orders SET a = @a', N'@a int', 1;", ReferenceUsage.Update)]
    [InlineData("DECLARE @q nvarchar(max) = N'DELETE FROM [dbo].[Orders] WHERE a = ' + CAST(@x AS nvarchar(9));", ReferenceUsage.Delete)]
    [InlineData("DECLARE @q nvarchar(max) = CONCAT('SELECT * FROM dbo.Orders WHERE a = ', @x);", ReferenceUsage.Select)]
    [InlineData("DECLARE @q varchar(99) = 'SELECT * ' + 'FROM ' + 'dbo.Or' + 'ders';", ReferenceUsage.Select)]
    [InlineData("EXEC('EXEC(''SELECT * FROM dbo.Orders'')');", ReferenceUsage.Select)]
    [InlineData("EXEC('dbo.Orders');", ReferenceUsage.Exec)]
    // Pieces, which do not parse by themselves.
    [InlineData("DECLARE @q varchar(99); SET @q = @q + ' FROM dbo.Orders o WHERE o.name = ''';", ReferenceUsage.Select)]
    [InlineData("DECLARE @q varchar(99) = 'SELECT ' + @s + ' FROM Orders ' + @s;", ReferenceUsage.Select)]
    [InlineData("DECLARE @q varchar(99) = 'INSERT INTO dbo.Orders (';", ReferenceUsage.Insert)]
    public void A_name_in_a_string_that_reads_as_sql_is_dynamic(string body, ReferenceUsage usage) => Is(body, usage, ReferenceSource.Dynamic);

    [Theory]
    [InlineData("RAISERROR('Update Orders failed', 16, 1);")]
    [InlineData("PRINT 'Can''t find Orders';")]
    [InlineData("SELECT OBJECT_ID('dbo.Orders');")]
    [InlineData("EXEC dbo.Archive @table = N'[dbo].[Orders]';")]
    [InlineData("INSERT dbo.T VALUES ('Orders');")]
    [InlineData("DECLARE @q nvarchar(max) = 'SELECT * FROM [' + @s + '].Orders';")]
    public void A_name_in_any_other_string_is_a_possible_match(string body) =>
        Assert.Equal((2, ReferenceSource.Possible), Orders(body).Select(o => (o.Line, o.Source)).Single());

    [Fact]
    public void A_name_put_together_at_run_time_is_not_found() =>
        Assert.Empty(Orders("DECLARE @q nvarchar(max) = 'SELECT * FROM dbo.' + @s + '; SELECT * FROM dbo.Orders' + @s;"));

    [Fact]
    public void Lines_inside_a_string_are_lines_of_the_module()
    {
        var found = Orders("DECLARE @q nvarchar(max) = N'\r\nSELECT ''it''''s''\r\nFROM dbo.Orders\r\nJOIN dbo.Orders b ON 1 = 1';\r\nEXEC(@q);\r\nSELECT * FROM dbo.Orders;");

        Assert.Equal([4, 5, 7], found.Select(f => f.Line));
    }

    [Fact]
    public void A_double_quoted_string_is_a_string_when_the_module_was_made_that_way()
    {
        var text = Proc("EXEC(\"SELECT * FROM dbo.Orders\");");

        Assert.Equal(ReferenceSource.Dynamic, Assert.Single(ModuleNames.Find(text, "Orders", quotedIdentifiers: false)).Source);
    }

    [Theory]
    [InlineData("a]b", "SELECT * FROM dbo.[a]]b];")]
    [InlineData("O'Brien", "EXEC('SELECT * FROM dbo.[O''Brien]');")]
    [InlineData("Order Details", "SELECT * FROM \"Order Details\";")]
    public void Names_that_need_quoting_are_found(string name, string body) => Assert.Equal(name, Assert.Single(ModuleNames.Find(Proc(body), name)).Name);

    [Fact]
    public void A_schema_in_front_is_reported_so_another_ones_object_can_be_told_apart()
    {
        var found = ModuleNames.Find(Proc("SELECT * FROM Sales.Orders;\nPRINT 'see Archive.Orders';\nSELECT * FROM Other..Orders;"), "Orders");

        Assert.Equal([(null, "Sales"), (null, "Archive"), ("Other", null)], found.Select(f => (f.Database, f.Schema)));
    }

    [Fact]
    public void Without_a_name_to_look_for_every_object_is_reported()
    {
        var found = ModuleNames.Find(Proc("SELECT dbo.f(a), 'Log' FROM Sales.Orders o CROSS APPLY o.doc.nodes('/a') x(y);\nEXEC('DELETE dbo.T');\nEXEC dbo.Next;"));

        Assert.Equal(["f", "Orders", "T", "Next"], found.Select(f => f.Name));
    }

    [Fact]
    public void Text_the_parser_does_not_take_is_searched_by_its_words()
    {
        var found = Orders("SELECT * FROM dbo.Orders SOME NEW CLAUSE (;\nPRINT 'Orders';\n-- Orders");

        Assert.Equal([(2, ReferenceUsage.Select, ReferenceSource.Code), (3, ReferenceUsage.Unknown, ReferenceSource.Possible)], found);
    }

    // The reference is found in the stored text and gone to in the text that opens.
    [Fact]
    public void Lines_of_the_stored_text_are_the_lines_of_the_text_that_opens()
    {
        var stored = "/* history\n   CREATE PROC */\n\ncreate\n  PROC dbo.p\nAS\n-- one\nSELECT * FROM dbo.Orders;";
        var opened = DefinitionScript.ToCreateOrAlter(stored);

        Assert.Contains("CREATE OR ALTER", opened);
        Assert.Equal(Assert.Single(ModuleNames.Find(stored, "Orders")).Line, Assert.Single(ModuleNames.Find(opened, "Orders")).Line);
        Assert.Equal(8, Assert.Single(ModuleNames.Find(opened, "Orders")).Line);
    }

    // ── Which object a name is ───────────────────────────────────────────────

    private static ReferenceSource? Meant(string? schema, string target, string module, ReferenceSource source, params string[] schemas) =>
        CatalogClient.Meant(new NameUse(null, null, schema, "Orders", 1, ReferenceUsage.Select, source), new ReferenceObject("db", 1, module, "p", "P"), new ReferenceObject("db", 2, target, "Orders", "U"), schemas);

    [Fact]
    public void A_name_without_a_schema_is_the_modules_own_schemas_first_and_then_dbos()
    {
        Assert.Equal(ReferenceSource.Code, Meant(null, "dbo", "Sales", ReferenceSource.Code, "dbo"));
        Assert.Equal(ReferenceSource.Code, Meant(null, "Sales", "Sales", ReferenceSource.Code, "dbo", "Sales"));
        Assert.Null(Meant(null, "dbo", "Sales", ReferenceSource.Code, "dbo", "Sales"));
        Assert.Null(Meant("Sales", "dbo", "Sales", ReferenceSource.Code, "dbo", "Sales"));
        // Nobody can say which schema a string's reader has.
        Assert.Equal(ReferenceSource.Possible, Meant(null, "Sales", "dbo", ReferenceSource.Dynamic, "Sales"));
    }
}
