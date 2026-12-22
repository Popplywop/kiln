using Kiln.Data.Catalog;
using Kiln.Explorer;

namespace Kiln.Tests.Explorer;

public class ExplorerTextTests
{
    private static ExplorerNodeInfo Object(ExplorerKind kind, string db, string schema, string name) =>
        new("id", kind, schema + "." + name) { Database = db, Schema = schema, Name = name };

    [Fact]
    public void SelectTopQualifiesAndQuotes() =>
        Assert.Equal("SELECT TOP 1000 * FROM [Sales].[Order];",
            ExplorerText.SelectTop(Object(ExplorerKind.Table, "db", "Sales", "Order"), "db"));

    [Fact]
    public void AnotherDatabaseGetsAThreePartName() =>
        Assert.Equal("SELECT TOP 1000 * FROM [other].[dbo].[v];",
            ExplorerText.SelectTop(Object(ExplorerKind.View, "other", "dbo", "v"), "db"));

    [Fact]
    public void TheCurrentDatabaseIsMatchedIgnoringCase() =>
        Assert.Equal("SELECT TOP 1000 * FROM [dbo].[v];",
            ExplorerText.SelectTop(Object(ExplorerKind.View, "DB", "dbo", "v"), "db"));

    [Fact]
    public void AWeirdNameCannotBreakOutOfItsBrackets()
    {
        var text = ExplorerText.SelectTop(Object(ExplorerKind.Table, "d]b", "s]; DROP TABLE x; --", "a]b; DROP"), "x");

        Assert.Equal("SELECT TOP 1000 * FROM [d]]b].[s]]; DROP TABLE x; --].[a]]b; DROP];", text);
    }

    [Theory]
    [InlineData((int)ExplorerKind.Procedure)]
    [InlineData((int)ExplorerKind.Function)]
    [InlineData((int)ExplorerKind.Column)]
    [InlineData((int)ExplorerKind.Tables)]
    public void OnlyTablesAndViewsAreSelectable(int kind) =>
        Assert.Null(ExplorerText.SelectTop(Object((ExplorerKind)kind, "db", "s", "n"), "db"));

    [Fact]
    public void NamesToInsert()
    {
        Assert.Equal("[Sales].[Order]", ExplorerText.Name(Object(ExplorerKind.Table, "db", "Sales", "Order"), "db"));
        Assert.Equal("[db].[Sales].[fn]", ExplorerText.Name(Object(ExplorerKind.Function, "db", "Sales", "fn"), "other"));
        Assert.Equal("[a]]b]", ExplorerText.Name(new ExplorerNodeInfo("c", ExplorerKind.Column, "a]b") { Name = "a]b" }, "db"));
        Assert.Equal("[My Db]", ExplorerText.Name(new ExplorerNodeInfo("d", ExplorerKind.Database, "My Db") { Name = "My Db" }, null));
        Assert.Equal("@id", ExplorerText.Name(new ExplorerNodeInfo("p", ExplorerKind.Parameter, "@id") { Name = "@id" }, "db"));
        Assert.Null(ExplorerText.Name(new ExplorerNodeInfo("f", ExplorerKind.Tables, "Tables"), "db"));
    }

    [Fact]
    public void ACreateScriptForAnotherDatabaseStartsWithUse()
    {
        var node = Object(ExplorerKind.View, "other", "dbo", "v");

        Assert.Equal("USE [other];\nGO\nCREATE VIEW v AS SELECT 1\n", ExplorerText.CreateScript(node, "\r\nCREATE VIEW v AS SELECT 1\r\n\r\n", "db"));
        Assert.Equal("CREATE VIEW v AS SELECT 1\n", ExplorerText.CreateScript(node, "CREATE VIEW v AS SELECT 1", "other"));
    }
}
