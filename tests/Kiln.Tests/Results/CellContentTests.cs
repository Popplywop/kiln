using Kiln.Data.Execution;
using Kiln.Results;

namespace Kiln.Tests.Results;

public class CellContentTests
{
    private static ColumnInfo Col(string type, int size = 100, int? precision = null, int? scale = null) => new(0, "c", type, size, precision, scale, true);

    [Fact]
    public void Valid_xml_is_indented_and_a_declaration_is_kept()
    {
        var c = CellContent.Of("<?xml version=\"1.0\"?><a><b>1</b><c x=\"2\"/></a>", Col("xml", int.MaxValue));
        Assert.Equal(CellKind.Xml, c.Kind);
        Assert.True(c.Formatted);
        Assert.Equal("<?xml version=\"1.0\"?>\n<a>\n  <b>1</b>\n  <c x=\"2\" />\n</a>", c.Text);
        Assert.StartsWith("<?xml", c.Raw);
        Assert.DoesNotContain('\n', c.Raw);
    }

    [Fact]
    public void Malformed_xml_in_an_xml_column_is_shown_as_it_is_with_a_note()
    {
        var c = CellContent.Of("<a><b></a>", Col("xml", int.MaxValue));
        Assert.Equal(CellKind.Text, c.Kind);
        Assert.Equal("<a><b></a>", c.Text);
        Assert.False(c.Formatted);
        Assert.Contains("not well-formed XML", c.Description);
    }

    [Fact]
    public void Text_that_only_looks_like_xml_is_left_alone_without_a_note()
    {
        var c = CellContent.Of("<not xml", Col("nvarchar"));
        Assert.Equal(CellKind.Text, c.Kind);
        Assert.DoesNotContain("XML", c.Description);
    }

    [Fact]
    public void A_dtd_is_refused_rather_than_read()
    {
        var c = CellContent.Of("<!DOCTYPE a [<!ENTITY x SYSTEM \"file:///etc/passwd\">]><a>&x;</a>", Col("nvarchar"));
        Assert.Equal(CellKind.Text, c.Kind);
        Assert.DoesNotContain("root:", c.Text);
    }

    [Fact]
    public void Valid_json_is_indented_without_changing_its_values_and_non_ascii_survives()
    {
        var c = CellContent.Of("{\"a\":[1,2.50,{\"b\":null}],\"s\":\"é<>\"}", Col("nvarchar", int.MaxValue));
        Assert.Equal(CellKind.Json, c.Kind);
        Assert.Contains("\"s\": \"é<>\"", c.Text);
        Assert.Contains("2.50", c.Text);
        Assert.StartsWith("{\n  \"a\": [", c.Text);
    }

    [Theory]
    [InlineData("{\"a\":")]
    [InlineData("[1,2,")]
    [InlineData("{not json}")]
    public void Invalid_json_is_shown_as_it_is(string text)
    {
        var c = CellContent.Of(text, Col("nvarchar"));
        Assert.Equal(CellKind.Text, c.Kind);
        Assert.Equal(text, c.Text);
        Assert.Equal(text, c.Raw);
    }

    [Fact]
    public void Plain_text_is_shown_whole_with_its_length()
    {
        var c = CellContent.Of("hello\nworld", Col("nvarchar", int.MaxValue));
        Assert.Equal(CellKind.Text, c.Kind);
        Assert.Equal("hello\nworld", c.Text);
        Assert.Equal("nvarchar(max) · 11 chars", c.Description);
    }

    [Fact]
    public void A_value_over_the_pretty_printing_cap_is_shown_as_it_is()
    {
        var huge = "<a>" + new string('x', CellContent.MaxPrettyChars) + "</a>";
        var c = CellContent.Of(huge, Col("xml", int.MaxValue));
        Assert.Equal(CellKind.Text, c.Kind);
        Assert.Same(huge, c.Text);
        Assert.Contains("too large to indent", c.Description);
        // And one just under it is formatted.
        var fine = CellContent.Of("<a>" + new string('x', 1000) + "</a>", Col("xml", int.MaxValue));
        Assert.Equal(CellKind.Xml, fine.Kind);
    }

    [Fact]
    public void Null_is_its_own_kind()
    {
        var c = CellContent.Of(null, Col("int", 4));
        Assert.Equal(CellKind.Null, c.Kind);
        Assert.Equal("NULL", c.Text);
        Assert.Equal("int · NULL", c.Description);
        Assert.Equal(CellKind.Null, CellContent.Of(DBNull.Value, Col("int", 4)).Kind);
    }

    [Fact]
    public void Bytes_are_a_hex_dump_with_a_byte_count_and_copy_as_hex()
    {
        var c = CellContent.Of(Enumerable.Range(0, 20).Select(i => (byte)(i + 0x40)).ToArray(), Col("varbinary", int.MaxValue));
        Assert.Equal(CellKind.Binary, c.Kind);
        Assert.Equal("varbinary(max) · 20 bytes", c.Description);
        var lines = c.Text.Split('\n');
        Assert.Equal(2, lines.Length);
        Assert.StartsWith("00000000  40 41 42 43 44 45 46 47  48 49 4A 4B 4C 4D 4E 4F  @ABCDEFGHIJKLMNO", lines[0]);
        Assert.StartsWith("00000010  50 51 52 53", lines[1]);
        Assert.EndsWith("PQRS", lines[1]);
        Assert.Equal("0x404142434445464748494A4B4C4D4E4F50515253", c.Raw);
    }

    [Fact]
    public void A_huge_binary_dumps_only_the_first_part_and_says_so()
    {
        var c = CellContent.Of(new byte[CellContent.MaxDumpBytes + 100], Col("varbinary", int.MaxValue));
        Assert.Equal(CellContent.MaxDumpBytes / CellContent.DumpWidth, c.Text.Split('\n').Length);
        Assert.Contains("shown", c.Description);
    }

    [Theory]
    [InlineData("nvarchar", 50, null, null, "nvarchar(50)")]
    [InlineData("varchar", int.MaxValue, null, null, "varchar(max)")]
    [InlineData("decimal", 9, 18, 2, "decimal(18,2)")]
    [InlineData("datetime2", 8, null, 3, "datetime2(3)")]
    [InlineData("int", 4, 10, 0, "int")]
    public void Type_labels_read_like_the_declaration(string type, int size, int? precision, int? scale, string expected) =>
        Assert.Equal(expected, CellContent.TypeLabel(Col(type, size, precision, scale)));

    [Fact]
    public void Other_values_show_as_the_grid_formats_them_but_whole()
    {
        Assert.Equal("1.50", CellContent.Of(1.50m, Col("decimal", 9, 10, 2)).Text);
        Assert.Equal("2024-01-02", CellContent.Of(new DateTime(2024, 1, 2), Col("date", 3)).Text);
    }
}
