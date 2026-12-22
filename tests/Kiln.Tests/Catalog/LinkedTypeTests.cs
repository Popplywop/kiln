using Kiln.Data.Catalog;

namespace Kiln.Tests.Catalog;

public class LinkedTypeTests
{
    [Theory]
    [InlineData("int", 10, 0, "int")]
    [InlineData("int identity", 10, 0, "int")]
    [InlineData("nvarchar", 50, null, "nvarchar(50)")]
    [InlineData("nvarchar", 1073741823, null, "nvarchar(max)")]
    [InlineData("varchar", 2147483647, null, "varchar(max)")]
    [InlineData("varbinary", 16, null, "varbinary(16)")]
    [InlineData("decimal", 18, 2, "decimal(18,2)")]
    [InlineData("datetime2", 27, 7, "datetime2(7)")]
    [InlineData("money", 19, 4, "money")]
    public void A_type_from_sp_columns_ex_reads_as_a_CREATE_TABLE_would_write_it(string name, int size, int? scale, string expected) =>
        Assert.Equal(expected, CatalogClient.LinkedTypeOf(name, size, (short?)scale));
}
