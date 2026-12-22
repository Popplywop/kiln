using Kiln.Data.Catalog;

namespace Kiln.Tests.Catalog;

public class SqlNameTests
{
    [Theory]
    [InlineData("Orders", "[Orders]")]
    [InlineData("order", "[order]")]
    [InlineData("two words", "[two words]")]
    [InlineData("a]b", "[a]]b]")]
    [InlineData("]", "[]]]")]
    [InlineData("a]b; DROP TABLE x; --", "[a]]b; DROP TABLE x; --]")]
    [InlineData("a]]b", "[a]]]]b]")]
    public void QuoteDoublesClosingBrackets(string name, string quoted) => Assert.Equal(quoted, SqlName.Quote(name));

    [Fact]
    public void QualifiedQuotesEachPartAndSkipsEmptyOnes() =>
        Assert.Equal("[db].[Sales].[a]]b]", SqlName.Qualified("db", "Sales", "a]b"));

    [Fact]
    public void QualifiedLeavesOutNullParts() => Assert.Equal("[Sales].[Order]", SqlName.Qualified(null, "Sales", "Order"));

    [Theory]
    [InlineData("int", 4, 10, 0, null, "int")]
    [InlineData("varchar", 50, 0, 0, null, "varchar(50)")]
    [InlineData("varchar", -1, 0, 0, null, "varchar(max)")]
    [InlineData("nvarchar", 100, 0, 0, null, "nvarchar(50)")]
    [InlineData("nvarchar", -1, 0, 0, null, "nvarchar(max)")]
    [InlineData("varbinary", -1, 0, 0, null, "varbinary(max)")]
    [InlineData("decimal", 9, 18, 2, null, "decimal(18,2)")]
    [InlineData("datetime2", 8, 27, 7, null, "datetime2(7)")]
    [InlineData("float", 8, 53, 0, null, "float")]
    [InlineData("float", 4, 24, 0, null, "float(24)")]
    [InlineData("sysname", 256, 0, 0, null, "sysname")]
    [InlineData("Phone", 50, 0, 0, "dbo", "[dbo].[Phone]")]
    public void FormatsTypes(string type, short length, byte precision, byte scale, string? schema, string expected) =>
        Assert.Equal(expected, SqlTypeFormatter.Format(type, length, precision, scale, schema));
}
