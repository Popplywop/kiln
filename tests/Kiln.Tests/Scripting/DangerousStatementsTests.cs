using Kiln.Data.Scripting;

namespace Kiln.Tests.Scripting;

public class DangerousStatementsTests
{
    private static string[] Reasons(string script) => [.. DangerousStatements.Find(script).Select(d => d.Description)];

    // ── UPDATE and DELETE ────────────────────────────────────────────────────

    [Theory]
    [InlineData("UPDATE dbo.Orders SET Status = 1", "UPDATE without WHERE")]
    [InlineData("update Orders set Status = 1 from Orders o join Cust c on c.Id = o.CustId", "UPDATE without WHERE")]
    [InlineData("DELETE FROM dbo.Orders", "DELETE without WHERE")]
    [InlineData("delete Orders", "DELETE without WHERE")]
    [InlineData("DELETE o FROM Orders o JOIN Cust c ON c.Id = o.CustId", "DELETE without WHERE")]
    [InlineData("DELETE FROM Orders OUTPUT deleted.* INTO @gone", "DELETE without WHERE")]
    public void An_update_or_delete_with_no_where_is_flagged(string sql, string reason) =>
        Assert.Equal([reason], Reasons(sql));

    [Theory]
    [InlineData("UPDATE dbo.Orders SET Status = 1 WHERE Id = 7")]
    [InlineData("DELETE FROM dbo.Orders WHERE Id = 7")]
    [InlineData("DELETE FROM dbo.Orders WHERE 1 = 1")]
    [InlineData("UPDATE o SET Status = 1 FROM Orders o JOIN Cust c ON c.Id = o.CustId WHERE c.Name = 'x'")]
    [InlineData("DELETE FROM Orders WHERE CURRENT OF c")]
    [InlineData("DELETE TOP (100) FROM Orders")]
    [InlineData("UPDATE TOP (10) Orders SET Status = 1")]
    public void A_where_of_any_kind_or_a_top_keeps_it_quiet(string sql) => Assert.Empty(Reasons(sql));

    [Fact]
    public void A_where_in_a_subquery_is_not_the_statements_own()
    {
        Assert.Equal(["UPDATE without WHERE"], Reasons("UPDATE Orders SET Status = (SELECT max(x) FROM T WHERE y = 1)"));
    }

    [Theory]
    [InlineData("DELETE FROM #work")]
    [InlineData("DELETE #work")]
    [InlineData("UPDATE #work SET a = 1")]
    [InlineData("DELETE FROM tempdb..#work")]
    [InlineData("DELETE FROM @rows")]
    [InlineData("UPDATE @rows SET a = 1")]
    [InlineData("UPDATE t SET a = 1 FROM #work t")]
    [InlineData("DELETE t FROM #work t JOIN dbo.Real r ON r.Id = t.Id")]
    public void Temp_tables_and_table_variables_are_the_scripts_own(string sql) => Assert.Empty(Reasons(sql));

    [Fact]
    public void An_alias_of_a_real_table_is_still_a_real_table() =>
        Assert.Equal(["UPDATE without WHERE"], Reasons("UPDATE t SET a = 1 FROM dbo.Orders t JOIN #keys k ON k.Id = t.Id"));

    [Fact]
    public void A_cte_delete_is_judged_by_what_the_cte_reads()
    {
        Assert.Equal(["DELETE without WHERE"], Reasons("WITH c AS (SELECT * FROM dbo.Orders) DELETE FROM c"));
        Assert.Empty(Reasons("WITH c AS (SELECT * FROM dbo.Orders WHERE Year < 2000) DELETE FROM c"));
        // The batching idiom: bounded.
        Assert.Empty(Reasons("WITH c AS (SELECT TOP (1000) * FROM dbo.Orders ORDER BY Id) DELETE FROM c"));
        Assert.Empty(Reasons("WITH c AS (SELECT * FROM #work) DELETE FROM c"));
    }

    [Fact]
    public void A_cte_that_feeds_a_select_is_not_a_statement_to_ask_about() =>
        Assert.Empty(Reasons("WITH c AS (SELECT * FROM dbo.Orders) SELECT * FROM c"));

    [Fact]
    public void Merge_is_not_flagged_since_its_on_clause_is_its_predicate() =>
        Assert.Empty(Reasons("MERGE dbo.T AS t USING dbo.S AS s ON s.Id = t.Id WHEN MATCHED THEN UPDATE SET a = s.a WHEN NOT MATCHED BY SOURCE THEN DELETE;"));

    // ── DROP, TRUNCATE, ALTER TABLE ... DROP ─────────────────────────────────

    [Theory]
    [InlineData("DROP TABLE dbo.Orders", "DROP TABLE")]
    [InlineData("DROP TABLE IF EXISTS dbo.Orders", "DROP TABLE")]
    [InlineData("DROP VIEW dbo.V", "DROP VIEW")]
    [InlineData("DROP PROCEDURE dbo.P", "DROP PROCEDURE")]
    [InlineData("DROP PROC dbo.P", "DROP PROCEDURE")]
    [InlineData("DROP FUNCTION dbo.F", "DROP FUNCTION")]
    [InlineData("DROP DATABASE Sales", "DROP DATABASE")]
    [InlineData("DROP SCHEMA hr", "DROP SCHEMA")]
    [InlineData("DROP INDEX IX_A ON dbo.Orders", "DROP INDEX")]
    [InlineData("DROP TRIGGER dbo.Tr", "DROP TRIGGER")]
    [InlineData("DROP SEQUENCE dbo.Sq", "DROP SEQUENCE")]
    [InlineData("DROP SYNONYM dbo.Sy", "DROP SYNONYM")]
    [InlineData("DROP LOGIN bob", "DROP LOGIN")]
    [InlineData("TRUNCATE TABLE dbo.Orders", "TRUNCATE TABLE")]
    [InlineData("ALTER TABLE dbo.Orders DROP COLUMN Note", "ALTER TABLE ... DROP")]
    [InlineData("ALTER TABLE dbo.Orders DROP CONSTRAINT FK_A", "ALTER TABLE ... DROP")]
    public void Destructive_ddl_is_flagged(string sql, string reason) => Assert.Equal([reason], Reasons(sql));

    [Theory]
    [InlineData("DROP TABLE #work")]
    [InlineData("DROP TABLE IF EXISTS #work")]
    [InlineData("DROP TABLE #a, #b")]
    [InlineData("TRUNCATE TABLE #work")]
    [InlineData("ALTER TABLE #work DROP COLUMN x")]
    [InlineData("DROP INDEX IX_A ON #work")]
    public void Ddl_on_temp_tables_is_the_scripts_own(string sql) => Assert.Empty(Reasons(sql));

    [Fact]
    public void Dropping_a_real_table_among_temp_ones_is_flagged() =>
        Assert.Equal(["DROP TABLE"], Reasons("DROP TABLE #work, dbo.Orders"));

    [Theory]
    [InlineData("ALTER TABLE dbo.Orders ADD Note nvarchar(10)")]
    [InlineData("ALTER TABLE dbo.Orders ALTER COLUMN Note nvarchar(20)")]
    [InlineData("CREATE TABLE dbo.T (id int)")]
    [InlineData("SELECT * FROM dbo.Orders")]
    [InlineData("INSERT dbo.T VALUES (1)")]
    [InlineData("EXEC sp_who")]
    [InlineData("BEGIN TRAN")]
    public void Everything_else_is_quiet(string sql) => Assert.Empty(Reasons(sql));

    // ── Where it is looked for ───────────────────────────────────────────────

    [Fact]
    public void Words_in_strings_comments_and_names_are_not_statements()
    {
        Assert.Empty(Reasons("PRINT 'delete from Orders'"));
        Assert.Empty(Reasons("-- delete from Orders\nSELECT 1"));
        Assert.Empty(Reasons("/* drop table x */ SELECT 1"));
        Assert.Empty(Reasons("SELECT [delete], [drop table] FROM dbo.T"));
        // Dynamic SQL is text until it runs; the guard does not look inside it.
        Assert.Empty(Reasons("EXEC('DELETE FROM Orders')"));
    }

    [Fact]
    public void The_bodies_of_definitions_are_not_run_by_the_script_that_defines_them()
    {
        Assert.Empty(Reasons("CREATE PROCEDURE dbo.Purge AS DELETE FROM dbo.Orders"));
        Assert.Empty(Reasons("ALTER PROCEDURE dbo.Purge AS BEGIN DELETE FROM dbo.Orders; DROP TABLE dbo.X; END"));
        Assert.Empty(Reasons("CREATE FUNCTION dbo.F() RETURNS int AS BEGIN DECLARE @t TABLE (a int); DELETE FROM @t; RETURN 1; END"));
        Assert.Empty(Reasons("CREATE TRIGGER dbo.Tr ON dbo.T AFTER INSERT AS DELETE FROM dbo.Log"));
    }

    [Fact]
    public void A_statement_nested_in_if_begin_and_while_is_found()
    {
        Assert.Equal(["DELETE without WHERE"], Reasons("IF 1 = 1 BEGIN DELETE FROM dbo.Orders END"));
        Assert.Equal(["DROP TABLE"], Reasons("WHILE 1 = 0 DROP TABLE dbo.X"));
        Assert.Equal(["TRUNCATE TABLE"], Reasons("BEGIN TRY TRUNCATE TABLE dbo.X END TRY BEGIN CATCH SELECT 1 END CATCH"));
    }

    [Fact]
    public void Lines_and_text_point_into_the_script_across_go_batches()
    {
        var script = "SELECT 1\nGO\n\n  UPDATE dbo.A\n  SET x = 1;\nDELETE FROM dbo.B;\nGO\nDROP TABLE dbo.C";
        var found = DangerousStatements.Find(script);
        Assert.Equal([(4, "UPDATE dbo.A"), (6, "DELETE FROM dbo.B;"), (8, "DROP TABLE dbo.C")], found.Select(d => (d.Line, d.Text)));
        Assert.Equal([DangerKind.UpdateWithoutWhere, DangerKind.DeleteWithoutWhere, DangerKind.Drop], found.Select(d => d.Kind));
    }

    [Fact]
    public void A_batch_that_does_not_parse_runs_nothing_so_it_is_not_flagged_but_the_next_is()
    {
        Assert.Equal(["DROP TABLE"], Reasons("DELETE FROM FROM\nGO\nDROP TABLE dbo.X"));
        Assert.Empty(Reasons("DELETE FROM FROM"));
    }

    [Fact]
    public void A_statement_run_alone_keeps_a_line_of_its_own() =>
        Assert.Equal([1], DangerousStatements.Find("DELETE FROM dbo.Orders").Select(d => d.Line));

    [Fact]
    public void An_empty_script_and_one_without_the_words_are_quiet()
    {
        Assert.Empty(Reasons(""));
        Assert.Empty(Reasons("SELECT 1; SELECT 2"));
    }

    [Fact]
    public void A_semicolon_and_a_with_prefix_do_not_hide_a_statement() =>
        Assert.Equal(["DELETE without WHERE", "DELETE without WHERE"], Reasons(";DELETE FROM dbo.A;\n;WITH x AS (SELECT 1 AS i FROM dbo.B) DELETE FROM dbo.B"));
}
