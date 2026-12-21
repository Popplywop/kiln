using System.Data.SqlTypes;

using Kiln.Data.Execution;

namespace Kiln.Tests.Execution;

public class CellFormatterTests
{
    [Fact]
    public void NullIsNull()
    {
        Assert.Equal("NULL", CellFormatter.Format(null, "int"));
        Assert.Equal("NULL", CellFormatter.Format(DBNull.Value, "nvarchar"));
    }

    [Theory]
    [InlineData(true, "1")]
    [InlineData(false, "0")]
    public void Bit(bool value, string expected) => Assert.Equal(expected, CellFormatter.Format(value, "bit"));

    [Fact]
    public void Integers()
    {
        Assert.Equal("-42", CellFormatter.Format(-42, "int"));
        Assert.Equal("9223372036854775807", CellFormatter.Format(long.MaxValue, "bigint"));
        Assert.Equal("255", CellFormatter.Format((byte)255, "tinyint"));
    }

    [Fact]
    public void DecimalKeepsItsScale()
    {
        Assert.Equal("1.50", CellFormatter.Format(1.50m, "decimal"));
        Assert.Equal("0.000100", CellFormatter.Format(0.000100m, "numeric"));
        Assert.Equal("12345678901234567890123456789012345678", CellFormatter.Format(SqlDecimal.Parse("12345678901234567890123456789012345678"), "decimal"));
    }

    [Fact]
    public void MoneyHasFourDecimals() => Assert.Equal("12.3400", CellFormatter.Format(12.34m, "money"));

    [Fact]
    public void Floats()
    {
        Assert.Equal("0.1", CellFormatter.Format(0.1d, "float"));
        Assert.Equal("1.5", CellFormatter.Format(1.5f, "real"));
        Assert.Equal("1E+20", CellFormatter.Format(1e20, "float"));
    }

    [Fact]
    public void BinaryIsUpperHexWithPrefix()
    {
        Assert.Equal("0x00FF10", CellFormatter.Format(new byte[] { 0, 255, 16 }, "varbinary"));
        Assert.Equal("0x", CellFormatter.Format(Array.Empty<byte>(), "varbinary"));
    }

    [Fact]
    public void LongBinaryIsTruncatedWithAMarker()
    {
        var text = CellFormatter.Format(new byte[1000], "varbinary", options: new CellFormatOptions(MaxBinaryBytes: 4));
        Assert.Equal("0x00000000… [1000 bytes]", text);
    }

    [Fact]
    public void DateTimeFamily()
    {
        var dt = new DateTime(2024, 3, 5, 14, 7, 9, 123).AddTicks(4567);
        Assert.Equal("2024-03-05", CellFormatter.Format(dt, "date"));
        Assert.Equal("2024-03-05 14:07:09", CellFormatter.Format(dt, "smalldatetime"));
        Assert.Equal("2024-03-05 14:07:09.123", CellFormatter.Format(dt, "datetime"));
        Assert.Equal("2024-03-05 14:07:09.1234567", CellFormatter.Format(dt, "datetime2"));
        Assert.Equal("2024-03-05 14:07:09.123", CellFormatter.Format(dt, "datetime2", scale: 3));
        Assert.Equal("2024-03-05 14:07:09", CellFormatter.Format(dt, "datetime2", scale: 0));
    }

    [Fact]
    public void DateOnlyAndTime()
    {
        Assert.Equal("2024-03-05", CellFormatter.Format(new DateOnly(2024, 3, 5), "date"));
        var t = new TimeSpan(0, 14, 7, 9) + TimeSpan.FromTicks(1234567);
        Assert.Equal("14:07:09.1234567", CellFormatter.Format(t, "time"));
        Assert.Equal("14:07:09.12", CellFormatter.Format(t, "time", scale: 2));
        Assert.Equal("14:07:09", CellFormatter.Format(t, "time", scale: 0));
    }

    [Fact]
    public void DateTimeOffsetShowsOffset()
    {
        var utc = new DateTimeOffset(2024, 3, 5, 14, 7, 9, TimeSpan.Zero).AddTicks(1234567);
        Assert.Equal("2024-03-05 14:07:09.1234567 +00:00", CellFormatter.Format(utc, "datetimeoffset"));
        var west = new DateTimeOffset(2024, 3, 5, 14, 7, 9, new TimeSpan(-5, -30, 0));
        Assert.Equal("2024-03-05 14:07:09.0000000 -05:30", CellFormatter.Format(west, "datetimeoffset"));
        Assert.Equal("2024-03-05 14:07:09 -05:30", CellFormatter.Format(west, "datetimeoffset", scale: 0));
    }

    [Fact]
    public void GuidIsUpperCase() =>
        Assert.Equal("6F9619FF-8B86-D011-B42D-00C04FC964FF", CellFormatter.Format(Guid.Parse("6f9619ff-8b86-d011-b42d-00c04fc964ff"), "uniqueidentifier"));

    [Fact]
    public void TextStaysOneLine() => Assert.Equal("a b c d", CellFormatter.Format("a\r\nb\tc\nd", "nvarchar"));

    [Theory]
    [InlineData("xml")]
    [InlineData("nvarchar")]
    [InlineData("json")]
    public void LongTextIsTruncatedWithAMarker(string type)
    {
        var text = CellFormatter.Format(new string('x', 50), type, options: new CellFormatOptions(MaxTextLength: 10));
        Assert.Equal("xxxxxxxxxx… [50 chars]", text);
    }

    [Fact]
    public void TextAtTheLimitIsNotMarked() =>
        Assert.Equal("xxxxxxxxxx", CellFormatter.Format(new string('x', 10), "varchar", options: new CellFormatOptions(MaxTextLength: 10)));

    [Fact]
    public void ColumnOverloadUsesTypeAndScale()
    {
        var column = new ColumnInfo(0, "t", "time", 0, null, 3, true);
        Assert.Equal("01:02:03.004", CellFormatter.Format(new TimeSpan(0, 1, 2, 3, 4), column));
    }
}
