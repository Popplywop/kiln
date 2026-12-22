using System.Data.SqlTypes;
using System.Text.Json;

using Kiln.Data.Execution;
using Kiln.Data.Export;

namespace Kiln.Tests.Export;

public class ResultExporterTests
{
    private static ColumnInfo Col(string name, string type = "nvarchar", int ordinal = 0, int? scale = null) =>
        new(ordinal, name, type, 0, null, scale, true);

    private static string Export(ExportFormat format, ColumnInfo[] columns, object?[][] rows, ExportOptions? options = null) =>
        ResultExporter.ToText(format, columns, rows, options).Text;

    private static readonly ColumnInfo[] AB = [Col("a"), Col("b", ordinal: 1)];

    // ── CSV ──────────────────────────────────────────────────────────────────

    [Fact]
    public void Csv_has_a_header_and_crlf_between_records()
    {
        Assert.Equal("a,b\r\n1,x\r\n2,y\r\n", Export(ExportFormat.Csv, AB, [[1, "x"], [2, "y"]]));
    }

    [Fact]
    public void Csv_quotes_a_field_with_a_comma_a_quote_or_a_line_break_and_doubles_the_quotes()
    {
        var csv = Export(ExportFormat.Csv, AB, [["a,b", "say \"hi\""], ["line1\nline2", "cr\r\nlf"], [" padded ", "tab\there"]]);
        Assert.Equal("a,b\r\n\"a,b\",\"say \"\"hi\"\"\"\r\n\"line1\nline2\",\"cr\r\nlf\"\r\n padded ,tab\there\r\n", csv);
    }

    [Fact]
    public void A_header_is_quoted_by_the_same_rules()
    {
        Assert.StartsWith("\"a,b\",\"say \"\"x\"\"\"\r\n", Export(ExportFormat.Csv, [Col("a,b"), Col("say \"x\"")], []));
    }

    [Fact]
    public void Csv_writes_null_as_an_empty_field_and_keeps_unicode_whole()
    {
        Assert.Equal("a,b\r\n,Größe 日本語 😀\r\nx,\r\n", Export(ExportFormat.Csv, AB, [[null, "Größe 日本語 😀"], ["x", DBNull.Value]]));
    }

    [Fact]
    public void A_long_text_is_not_cut_and_binary_is_whole_hex()
    {
        var text = new string('x', 10_000);
        var csv = Export(ExportFormat.Csv, [Col("t")], [[text], [new byte[300]]]);
        Assert.Contains(text, csv);
        Assert.Contains("0x" + new string('0', 600) + "\r\n", csv);
    }

    [Fact]
    public void Csv_formats_numbers_dates_guids_and_bits_as_the_grid_does()
    {
        var guid = Guid.Parse("0123abcd-0000-0000-0000-000000000001");
        var columns = new[] { Col("n", "decimal", 0, 2), Col("d", "datetime", 1), Col("g", "uniqueidentifier", 2), Col("b", "bit", 3), Col("f", "float", 4) };
        var csv = Export(ExportFormat.Csv, columns, [[1.50m, new DateTime(2026, 3, 4, 5, 6, 7, 89), guid, true, 0.1]]);
        Assert.Equal("n,d,g,b,f\r\n1.50,2026-03-04 05:06:07.089,0123ABCD-0000-0000-0000-000000000001,1,0.1\r\n", csv);
    }

    [Fact]
    public void Csv_can_leave_the_header_out()
    {
        Assert.Equal("1,x\r\n", Export(ExportFormat.Csv, AB, [[1, "x"]], new ExportOptions(Headers: false)));
    }

    [Fact]
    public void An_empty_result_is_just_the_header()
    {
        Assert.Equal("a,b\r\n", Export(ExportFormat.Csv, AB, []));
        Assert.Equal("a\tb\r\n", Export(ExportFormat.Tsv, AB, []));
    }

    [Fact]
    public void An_unnamed_column_gets_the_name_the_grid_shows()
    {
        Assert.Equal("(No column name)\r\n1\r\n", Export(ExportFormat.Csv, [Col("")], [[1]]));
    }

    // ── TSV ──────────────────────────────────────────────────────────────────

    [Fact]
    public void Tsv_separates_with_tabs_and_quotes_what_would_break_a_row_or_column()
    {
        var tsv = Export(ExportFormat.Tsv, AB, [["a,b", "x\ty"], ["l1\nl2", "q\"q"]]);
        Assert.Equal("a\tb\r\na,b\t\"x\ty\"\r\n\"l1\nl2\"\t\"q\"\"q\"\r\n", tsv);
    }

    // ── JSON ─────────────────────────────────────────────────────────────────

    private static JsonElement Parse(string json) => JsonDocument.Parse(json).RootElement;

    [Fact]
    public void Json_is_an_array_of_objects_with_real_types_and_nulls()
    {
        var columns = new[] { Col("id", "int"), Col("name"), Col("ok", "bit", 2), Col("price", "decimal", 3, 2), Col("gone", "int", 4) };
        var json = Export(ExportFormat.Json, columns, [[1, "Ann", true, 12.50m, null], [2, "Bob \"B\"\n", false, 0m, DBNull.Value]]);
        var root = Parse(json);

        Assert.Equal(JsonValueKind.Array, root.ValueKind);
        var first = root[0];
        Assert.Equal(JsonValueKind.Number, first.GetProperty("id").ValueKind);
        Assert.Equal(1, first.GetProperty("id").GetInt32());
        Assert.Equal("Ann", first.GetProperty("name").GetString());
        Assert.Equal(JsonValueKind.True, first.GetProperty("ok").ValueKind);
        Assert.Contains("12.50", json);
        Assert.Equal(JsonValueKind.Null, first.GetProperty("gone").ValueKind);
        Assert.Equal("Bob \"B\"\n", root[1].GetProperty("name").GetString());
        Assert.Equal(JsonValueKind.False, root[1].GetProperty("ok").ValueKind);
    }

    [Fact]
    public void Json_dates_are_iso_8601_and_binary_and_guids_are_strings()
    {
        var columns = new[] { Col("dt", "datetime"), Col("dto", "datetimeoffset", 1, 3), Col("d", "date", 2), Col("t", "time", 3, 3), Col("bin", "varbinary", 4), Col("g", "uniqueidentifier", 5) };
        var row = new object?[]
        {
            new DateTime(2026, 3, 4, 5, 6, 7, 89), new DateTimeOffset(2026, 3, 4, 5, 6, 7, 89, TimeSpan.FromHours(-5)),
            new DateTime(2026, 3, 4), TimeSpan.FromSeconds(3661.5), new byte[] { 0xCA, 0xFE }, Guid.Empty,
        };
        var o = Parse(Export(ExportFormat.Json, columns, [row]))[0];
        Assert.Equal("2026-03-04T05:06:07.089", o.GetProperty("dt").GetString());
        Assert.Equal("2026-03-04T05:06:07.089-05:00", o.GetProperty("dto").GetString());
        Assert.Equal("2026-03-04", o.GetProperty("d").GetString());
        Assert.Equal("01:01:01.500", o.GetProperty("t").GetString());
        Assert.Equal("0xCAFE", o.GetProperty("bin").GetString());
        Assert.Equal("00000000-0000-0000-0000-000000000000", o.GetProperty("g").GetString());
    }

    [Fact]
    public void Json_has_no_nan_or_infinity_and_keeps_big_integers_exact()
    {
        var columns = new[] { Col("f", "float"), Col("big", "bigint", 1), Col("sd", "decimal", 2) };
        var json = Export(ExportFormat.Json, columns, [[double.NaN, long.MaxValue, new SqlDecimal(12345678901234567890123456m)]]);
        var o = Parse(json)[0];
        Assert.Equal(JsonValueKind.Null, o.GetProperty("f").ValueKind);
        Assert.Contains("9223372036854775807", json);
        Assert.Equal(JsonValueKind.Number, o.GetProperty("sd").ValueKind);
    }

    [Fact]
    public void Json_keys_are_unique_and_unicode_stays_readable()
    {
        var columns = new[] { Col("a"), Col("a", ordinal: 1), Col("", ordinal: 2), Col("a", ordinal: 3) };
        var json = Export(ExportFormat.Json, columns, [["日本語", "2", "3", "4"]]);
        var o = Parse(json)[0];
        Assert.Equal(["a", "a_2", "column3", "a_3"], o.EnumerateObject().Select(p => p.Name));
        Assert.Contains("日本語", json);
    }

    [Fact]
    public void An_empty_result_is_an_empty_json_array()
    {
        Assert.Equal(0, Parse(Export(ExportFormat.Json, AB, [])).GetArrayLength());
    }

    [Fact]
    public void Control_characters_are_escaped_so_the_json_stays_valid()
    {
        var json = Export(ExportFormat.Json, [Col("t")], [["\u0001\t\\ \u2028"]]);
        Assert.Equal("\u0001\t\\ \u2028", Parse(json)[0].GetProperty("t").GetString());
    }

    // ── SQL INSERT ───────────────────────────────────────────────────────────

    [Fact]
    public void Insert_writes_literals_for_every_kind_of_value()
    {
        var columns = new[] { Col("id", "int"), Col("name]x"), Col("ok", "bit", 2), Col("p", "decimal", 3, 2), Col("when", "datetime2", 4, 3), Col("bin", "varbinary", 5), Col("n", "int", 6) };
        var sql = Export(ExportFormat.SqlInsert, columns,
            [[1, "O'Brien\nÅ", true, 1.50m, new DateTime(2026, 3, 4, 5, 6, 7, 89), new byte[] { 1, 0xAB }, null]],
            new ExportOptions(TableName: "[dbo].[T]"));
        Assert.Equal(
            "INSERT INTO [dbo].[T] ([id], [name]]x], [ok], [p], [when], [bin], [n]) VALUES\n" +
            "  (1, N'O''Brien\nÅ', 1, 1.50, '2026-03-04T05:06:07.089', 0x01AB, NULL);\n", sql);
    }

    [Fact]
    public void Insert_starts_a_new_statement_every_thousand_rows()
    {
        var rows = Enumerable.Range(0, 2001).Select(i => new object?[] { i }).ToArray();
        var sql = Export(ExportFormat.SqlInsert, [Col("n", "int")], rows);
        Assert.Equal(3, sql.Split("INSERT INTO").Length - 1);
        Assert.EndsWith("  (2000);\n", sql);
        Assert.Contains("  (999);\nINSERT INTO", sql);
    }

    [Fact]
    public void Insert_of_nothing_is_nothing()
    {
        Assert.Equal("", Export(ExportFormat.SqlInsert, AB, []));
    }

    // ── Limits ───────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(ExportFormat.Csv)]
    [InlineData(ExportFormat.Tsv)]
    [InlineData(ExportFormat.Json)]
    [InlineData(ExportFormat.SqlInsert)]
    public void A_limit_stops_between_rows_and_says_so(ExportFormat format)
    {
        var rows = Enumerable.Range(0, 100).Select(i => new object?[] { i, "row " + i }).ToArray();
        var (text, summary) = ResultExporter.ToText(format, AB, rows, new ExportOptions(MaxChars: 200));
        Assert.True(summary.Truncated);
        Assert.InRange(summary.Rows, 1, 99);
        if (format == ExportFormat.Json) Assert.Equal(summary.Rows, Parse(text).GetArrayLength());
        Assert.True(text.Length < 400);

        var (all, whole) = ResultExporter.ToText(format, AB, rows);
        Assert.False(whole.Truncated);
        Assert.Equal(100, whole.Rows);
        if (format == ExportFormat.SqlInsert) Assert.EndsWith(");\n", text);
        if (format is ExportFormat.Csv or ExportFormat.Tsv) Assert.StartsWith(text, all);
    }

    [Fact]
    public void Rows_are_written_as_they_come_not_all_at_once()
    {
        var pulled = 0;
        IEnumerable<object?[]> Rows()
        {
            for (var i = 0; i < 1_000_000; i++) { pulled++; yield return [i, "x"]; }
        }
        var summary = ResultExporter.Write(new StringWriter(), ExportFormat.Csv, AB, Rows(), new ExportOptions(MaxChars: 1000));
        Assert.True(summary.Truncated);
        Assert.InRange(pulled, 1, 500);
    }

    [Theory]
    [InlineData(ExportFormat.Csv, ".csv")]
    [InlineData(ExportFormat.Tsv, ".tsv")]
    [InlineData(ExportFormat.Json, ".json")]
    [InlineData(ExportFormat.SqlInsert, ".sql")]
    public void Each_format_has_its_extension(ExportFormat format, string ext) => Assert.Equal(ext, ResultExporter.Extension(format));
}
