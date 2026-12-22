using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

using Kiln.Data.Catalog;
using Kiln.Data.Execution;

namespace Kiln.Data.Export;

/// <summary>
/// Writes a result set as CSV, TSV, JSON or SQL <c>INSERT</c> statements. Streams: a row is formatted and written
/// before the next is looked at, so a million rows cost what one does, and it works on any
/// <see cref="TextWriter"/> (a file, or a string for the clipboard). Pure apart from the writer.
/// </summary>
public static class ResultExporter
{
    /// <summary>Rows per <c>INSERT</c>: the most a table value constructor takes.</summary>
    public const int InsertBatch = 1000;

    // The grid's own formatter with its limits lifted: an export is not a view, a cell is whole.
    private static readonly CellFormatOptions Whole = new(int.MaxValue, int.MaxValue);

    // Not escaped to \uXXXX, so accents and CJK stay readable; the characters JSON requires escaped still are.
    private static readonly JavaScriptEncoder Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping;

    /// <summary>The file extension for <paramref name="format"/>, with its dot.</summary>
    public static string Extension(ExportFormat format) => format switch
    {
        ExportFormat.Csv => ".csv",
        ExportFormat.Tsv => ".tsv",
        ExportFormat.Json => ".json",
        _ => ".sql",
    };

    /// <summary>What the format is called in a menu.</summary>
    public static string Label(ExportFormat format) => format switch
    {
        ExportFormat.Csv => "CSV",
        ExportFormat.Tsv => "TSV",
        ExportFormat.Json => "JSON",
        _ => "SQL INSERT",
    };

    /// <summary>Writes <paramref name="rows"/> of <paramref name="columns"/> to <paramref name="writer"/> in <paramref name="format"/>.</summary>
    public static ExportSummary Write(TextWriter writer, ExportFormat format, IReadOnlyList<ColumnInfo> columns, IEnumerable<object?[]> rows, ExportOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(columns);
        ArgumentNullException.ThrowIfNull(rows);
        options ??= new ExportOptions();
        var counting = new CountingWriter(writer);
        return format switch
        {
            ExportFormat.Csv => Delimited(counting, columns, rows, ',', "\r\n", options),
            ExportFormat.Tsv => Delimited(counting, columns, rows, '\t', "\r\n", options),
            ExportFormat.Json => Json(counting, columns, rows, options),
            _ => Insert(counting, columns, rows, options),
        };
    }

    /// <summary><see cref="Write"/> into a string.</summary>
    public static (string Text, ExportSummary Summary) ToText(ExportFormat format, IReadOnlyList<ColumnInfo> columns, IEnumerable<object?[]> rows, ExportOptions? options = null)
    {
        var sw = new StringWriter(CultureInfo.InvariantCulture);
        var summary = Write(sw, format, columns, rows, options);
        return (sw.ToString(), summary);
    }

    // ── CSV and TSV ──────────────────────────────────────────────────────────

    private static ExportSummary Delimited(CountingWriter w, IReadOnlyList<ColumnInfo> columns, IEnumerable<object?[]> rows, char sep, string newline, ExportOptions o)
    {
        if (o.Headers)
        {
            for (var c = 0; c < columns.Count; c++)
            {
                if (c > 0) w.Write(sep);
                Field(w, columns[c].DisplayName, sep);
            }
            w.Write(newline);
        }

        long count = 0;
        foreach (var row in rows)
        {
            if (w.Count >= o.MaxChars) return new ExportSummary(count, Truncated: true);
            for (var c = 0; c < columns.Count; c++)
            {
                if (c > 0) w.Write(sep);
                // NULL is an empty field, as every importer reads it; there is no way to say NULL apart from an empty string.
                if (!IsNull(row, c)) Field(w, Text(row[c], columns[c]), sep);
            }
            w.Write(newline);
            count++;
        }
        return new ExportSummary(count, false);
    }

    // RFC 4180: a field with the separator, a quote or a line break is wrapped in quotes with its quotes doubled.
    // A leading or trailing space is left alone: a reader that trims it is not reading CSV.
    private static void Field(CountingWriter w, string value, char sep)
    {
        if (value.AsSpan().IndexOfAny((ReadOnlySpan<char>)[sep, '"', '\r', '\n']) < 0) { w.Write(value); return; }
        w.Write('"');
        w.Write(value.Replace("\"", "\"\"", StringComparison.Ordinal));
        w.Write('"');
    }

    // ── JSON ─────────────────────────────────────────────────────────────────

    private static ExportSummary Json(CountingWriter w, IReadOnlyList<ColumnInfo> columns, IEnumerable<object?[]> rows, ExportOptions o)
    {
        var keys = UniqueNames(columns).Select(n => "\"" + JsonEncodedText.Encode(n, Encoder).ToString() + "\": ").ToArray();
        w.Write("[");
        long count = 0;
        foreach (var row in rows)
        {
            if (w.Count >= o.MaxChars) { w.Write(count == 0 ? "]" : "\n]"); return new ExportSummary(count, Truncated: true); }
            w.Write(count == 0 ? "\n  {" : ",\n  {");
            for (var c = 0; c < columns.Count; c++)
            {
                if (c > 0) w.Write(", ");
                w.Write(keys[c]);
                w.Write(JsonValue(row[c], columns[c]));
            }
            w.Write("}");
            count++;
        }
        w.Write(count == 0 ? "]\n" : "\n]\n");
        return new ExportSummary(count, false);
    }

    /// <summary>
    /// <paramref name="value"/> as a JSON value: a number or boolean as such, null as <c>null</c>, everything else
    /// (text, dates as ISO 8601, GUIDs, binary as <c>0x…</c> hex) a string. A float JSON cannot hold (NaN, infinity) is <c>null</c>.
    /// </summary>
    public static string JsonValue(object? value, ColumnInfo column)
    {
        switch (value)
        {
            case null or DBNull:
                return "null";
            case bool b:
                return b ? "true" : "false";
            case double d when !double.IsFinite(d):
            case float f when !float.IsFinite(f):
                return "null";
            case byte or sbyte or short or ushort or int or uint or long or ulong or decimal or double or float or System.Data.SqlTypes.SqlDecimal:
                return CellFormatter.Format(value, column, Whole);
            case DateTime or DateTimeOffset or DateOnly or TimeOnly or TimeSpan:
                return Quoted(Iso(value, column));
            default:
                return Quoted(Text(value, column));
        }
    }

    private static string Quoted(string s) => "\"" + JsonEncodedText.Encode(s, Encoder) + "\"";

    // JSON object keys must not repeat or the second silently wins; SELECT 1 AS a, 2 AS a is legal T-SQL.
    private static IEnumerable<string> UniqueNames(IReadOnlyList<ColumnInfo> columns)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var column in columns)
        {
            var name = column.Name.Length == 0 ? "column" + (column.Ordinal + 1).ToString(CultureInfo.InvariantCulture) : column.Name;
            var unique = name;
            for (var n = 2; !seen.Add(unique); n++) unique = name + "_" + n.ToString(CultureInfo.InvariantCulture);
            yield return unique;
        }
    }

    // ── SQL INSERT ───────────────────────────────────────────────────────────

    private static ExportSummary Insert(CountingWriter w, IReadOnlyList<ColumnInfo> columns, IEnumerable<object?[]> rows, ExportOptions o)
    {
        var head = $"INSERT INTO {o.TableName} ({string.Join(", ", UniqueNames(columns).Select(SqlName.Quote))}) VALUES";
        long count = 0;
        var inBatch = 0;
        foreach (var row in rows)
        {
            if (w.Count >= o.MaxChars)
            {
                if (inBatch > 0) w.Write(";\n");
                return new ExportSummary(count, Truncated: true);
            }
            if (inBatch == InsertBatch) { w.Write(";\n"); inBatch = 0; }
            w.Write(inBatch == 0 ? head + "\n  (" : ",\n  (");
            for (var c = 0; c < columns.Count; c++)
            {
                if (c > 0) w.Write(", ");
                w.Write(SqlLiteral(row[c], columns[c]));
            }
            w.Write(")");
            inBatch++;
            count++;
        }
        if (inBatch > 0) w.Write(";\n");
        return new ExportSummary(count, false);
    }

    /// <summary>
    /// <paramref name="value"/> as a T-SQL literal: <c>NULL</c>, a number as is, text as <c>N'…'</c> with quotes
    /// doubled, dates as ISO 8601 strings (the one form every language setting reads), binary as <c>0x…</c>.
    /// </summary>
    public static string SqlLiteral(object? value, ColumnInfo column)
    {
        switch (value)
        {
            case null or DBNull:
                return "NULL";
            case bool b:
                return b ? "1" : "0";
            case byte[] bytes:
                return "0x" + Convert.ToHexString(bytes);
            case byte or sbyte or short or ushort or int or uint or long or ulong or decimal or double or float or System.Data.SqlTypes.SqlDecimal:
                return CellFormatter.Format(value, column, Whole);
            case DateTime or DateTimeOffset or DateOnly or TimeOnly or TimeSpan:
                return "'" + Iso(value, column) + "'";
            default:
                return "N'" + Text(value, column).Replace("'", "''", StringComparison.Ordinal) + "'";
        }
    }

    // ── Values ───────────────────────────────────────────────────────────────

    private static bool IsNull(object?[] row, int c) => c >= row.Length || row[c] is null or DBNull;

    /// <summary>
    /// A cell as text, as the grid shows it but whole: no cut at a length, line breaks and tabs kept (the
    /// grid turns them into spaces), binary complete.
    /// </summary>
    public static string Text(object? value, ColumnInfo column) => value switch
    {
        null or DBNull => "",
        string s => s,
        _ => CellFormatter.Format(value, column, Whole),
    };

    // The grid's date text turned into ISO 8601: a T between date and time, no space before an offset.
    private static string Iso(object value, ColumnInfo column)
    {
        var text = CellFormatter.Format(value, column, Whole);
        if (value is DateTimeOffset)
        {
            var space = text.LastIndexOf(' ');
            if (space > 0) text = text.Remove(space, 1);
        }
        if (value is DateTime or DateTimeOffset && text.Length > 10 && text[10] == ' ') text = string.Concat(text.AsSpan(0, 10), "T", text.AsSpan(11));
        return text;
    }

    // Counts what passes through, so a limit can be applied between rows without a string builder of its own.
    private sealed class CountingWriter(TextWriter inner)
    {
        public long Count { get; private set; }

        public void Write(char c) { inner.Write(c); Count++; }

        public void Write(string s) { inner.Write(s); Count += s.Length; }
    }
}
