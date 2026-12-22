using Kiln.Data.Catalog;

namespace Kiln.Tests.Catalog;

public class TableScripterTests
{
    private static TableDefinition Sample(params TableColumn[] columns) =>
        new("dbo", "T", columns, []);

    [Fact]
    public void ColumnsWithTypesAndNullability()
    {
        var text = TableScripter.Script(Sample(new TableColumn("Id", "int", false), new TableColumn("Name", "nvarchar(50)", true)));

        Assert.Equal("CREATE TABLE [dbo].[T]\n(\n    [Id] int NOT NULL,\n    [Name] nvarchar(50) NULL\n);\n", text);
    }

    [Fact]
    public void IdentityAndDefault()
    {
        var text = TableScripter.Script(Sample(
            new TableColumn("Id", "int", false, IdentitySeed: 1, IdentityIncrement: 5),
            new TableColumn("Qty", "int", false, DefaultName: "DF_T_Qty", DefaultDefinition: "((0))"),
            new TableColumn("Note", "varchar(10)", true, DefaultDefinition: "('n')")));

        Assert.Contains("    [Id] int IDENTITY(1,5) NOT NULL,", text);
        Assert.Contains("    [Qty] int NOT NULL CONSTRAINT [DF_T_Qty] DEFAULT ((0)),", text);
        Assert.Contains("    [Note] varchar(10) NULL DEFAULT ('n')", text);
    }

    [Fact]
    public void ComputedColumnsHaveNoTypeAndMayBePersisted()
    {
        var text = TableScripter.Script(Sample(
            new TableColumn("A", "int", false),
            new TableColumn("B", "", true, ComputedDefinition: "([A]*(2))"),
            new TableColumn("C", "", false, ComputedDefinition: "([A]+(1))", IsPersisted: true)));

        Assert.Contains("    [B] AS ([A]*(2)),", text);
        Assert.Contains("    [C] AS ([A]+(1)) PERSISTED NOT NULL", text);
    }

    [Fact]
    public void KeysComeAfterTheColumns()
    {
        var table = new TableDefinition("Sales", "Order", [new TableColumn("A", "int", false), new TableColumn("B", "int", false)],
        [
            new TableKey("PK_Order", true, true, [("A", false), ("B", true)]),
            new TableKey("UQ_Order_B", false, false, [("B", false)]),
        ]);

        var text = TableScripter.Script(table);

        Assert.Equal(
            "CREATE TABLE [Sales].[Order]\n(\n    [A] int NOT NULL,\n    [B] int NOT NULL,\n"
            + "    CONSTRAINT [PK_Order] PRIMARY KEY CLUSTERED ([A] ASC, [B] DESC),\n"
            + "    CONSTRAINT [UQ_Order_B] UNIQUE NONCLUSTERED ([B] ASC)\n);\n", text);
    }

    [Fact]
    public void NamesAreQuotedSoABracketCannotEndThem()
    {
        var table = new TableDefinition("s]x", "t]; DROP TABLE y; --", [new TableColumn("c]d", "int", false)], []);

        var text = TableScripter.Script(table);

        Assert.StartsWith("CREATE TABLE [s]]x].[t]]; DROP TABLE y; --]", text);
        Assert.Contains("[c]]d] int NOT NULL", text);
    }
}
