using System.Data.SqlTypes;
using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;

using Kiln.Data.Execution;

namespace Kiln.Results;

/// <summary>What a cell's value is, as far as the cell viewer lays it out.</summary>
internal enum CellKind
{
    /// <summary>SQL NULL.</summary>
    Null,

    /// <summary>Plain text, or any value shown as its formatted text (numbers, dates).</summary>
    Text,

    /// <summary>XML that parsed, shown indented.</summary>
    Xml,

    /// <summary>JSON that parsed, shown indented.</summary>
    Json,

    /// <summary>Bytes, shown as a hex dump.</summary>
    Binary,
}

/// <summary>
/// One cell's value laid out for the cell viewer: the text to show (pretty-printed XML or JSON when it
/// parses, a hex dump for bytes), the text to copy, and a one-line description of the value. Pure, so the
/// viewer's formatting is tested without a terminal.
/// </summary>
/// <param name="Kind">What the value is.</param>
/// <param name="Text">What the viewer shows and <c>y</c> copies.</param>
/// <param name="Raw">The value as the server sent it, as text (hex for bytes); <c>Y</c> copies it.</param>
/// <param name="Description">Type, length and note, for the line above the text.</param>
/// <param name="Formatted">The text was changed from the raw value (indented).</param>
internal sealed record CellContent(CellKind Kind, string Text, string Raw, string Description, bool Formatted)
{
    /// <summary>
    /// Longest value (in characters) that is parsed to be indented. Past it the value is shown as it is: parsing
    /// builds a tree several times the size of the text, which a terminal tool should not do for a value
    /// nobody is going to read through.
    /// </summary>
    public const int MaxPrettyChars = 2_000_000;

    /// <summary>Most bytes of a binary value laid out as a dump; the rest is counted in the description.</summary>
    public const int MaxDumpBytes = 256 * 1024;

    /// <summary>Bytes per line of the hex dump.</summary>
    public const int DumpWidth = 16;

    /// <summary>The cell's content for <paramref name="column"/>.</summary>
    public static CellContent Of(object? value, ColumnInfo column)
    {
        var label = TypeLabel(column);
        switch (value)
        {
            case null or DBNull:
                return new CellContent(CellKind.Null, CellFormatter.Null, CellFormatter.Null, label + " · NULL", false);
            case byte[] bytes:
                return Binary(bytes, label);
            case string s:
                return Str(s, column, label);
            default:
            {
                var text = CellFormatter.Format(value, column, new CellFormatOptions(int.MaxValue, 0));
                return new CellContent(CellKind.Text, text, text, label, false);
            }
        }
    }

    /// <summary>The column's type as SQL spells it: <c>nvarchar(max)</c>, <c>decimal(18,2)</c>, <c>datetime2(3)</c>.</summary>
    public static string TypeLabel(ColumnInfo c)
    {
        var name = c.TypeName;
        switch (name)
        {
            case "char" or "varchar" or "nchar" or "nvarchar" or "binary" or "varbinary":
                return c.Size is int.MaxValue or < 0 ? name + "(max)" : $"{name}({c.Size.ToString(CultureInfo.InvariantCulture)})";
            case "decimal" or "numeric":
                return c.Precision is { } p ? $"{name}({p},{c.Scale ?? 0})" : name;
            case "datetime2" or "time" or "datetimeoffset":
                return c.Scale is { } s ? $"{name}({s})" : name;
            default:
                return name;
        }
    }

    private static CellContent Str(string s, ColumnInfo column, string label)
    {
        var chars = $"{label} · {s.Length.ToString("N0", CultureInfo.InvariantCulture)} chars";
        var trimmed = s.AsSpan().TrimStart();
        var xml = column.TypeName == "xml" || trimmed.StartsWith("<", StringComparison.Ordinal);
        var json = !xml && (trimmed.StartsWith("{", StringComparison.Ordinal) || trimmed.StartsWith("[", StringComparison.Ordinal));
        if (!xml && !json) return new CellContent(CellKind.Text, s, s, chars, false);

        if (s.Length > MaxPrettyChars)
            return new CellContent(CellKind.Text, s, s, chars + " · too large to indent, shown as is", false);

        var pretty = xml ? PrettyXml(s) : PrettyJson(s);
        if (pretty is null)
        {
            // A column typed xml that does not parse is worth a word; text that merely starts with "<" or "{" is just text.
            return new CellContent(CellKind.Text, s, s, column.TypeName == "xml" ? chars + " · not well-formed XML, shown as is" : chars, false);
        }
        return new CellContent(xml ? CellKind.Xml : CellKind.Json, pretty, s, chars + (xml ? " · XML, indented" : " · JSON, indented"), true);
    }

    /// <summary><paramref name="xml"/> indented, or null when it is not well-formed.</summary>
    public static string? PrettyXml(string xml)
    {
        try
        {
            // No DTDs and no resolver: a value from a server is data, and must not make Kiln read a file or a URL.
            var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null };
            using var reader = XmlReader.Create(new StringReader(xml), settings);
            var doc = XDocument.Load(reader);
            var body = doc.ToString();
            return doc.Declaration is { } d ? d + "\n" + body : body;
        }
        catch (XmlException)
        {
            return null;
        }
    }

    private static readonly JsonWriterOptions Indented = new() { Indented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary><paramref name="json"/> indented, or null when it is not valid JSON.</summary>
    public static string? PrettyJson(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            using var text = new MemoryStream();
            using (var writer = new Utf8JsonWriter(text, Indented)) doc.RootElement.WriteTo(writer);
            return Encoding.UTF8.GetString(text.GetBuffer(), 0, (int)text.Length);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static CellContent Binary(byte[] bytes, string label)
    {
        var description = $"{label} · {bytes.Length.ToString("N0", CultureInfo.InvariantCulture)} bytes";
        var raw = "0x" + Convert.ToHexString(bytes);
        if (bytes.Length > MaxDumpBytes) description += $" · first {MaxDumpBytes.ToString("N0", CultureInfo.InvariantCulture)} shown";
        return new CellContent(CellKind.Binary, HexDump(bytes, MaxDumpBytes), raw, description, false);
    }

    /// <summary>Bytes as lines of offset, hex and printable characters, the first <paramref name="max"/> of them.</summary>
    public static string HexDump(byte[] bytes, int max)
    {
        var count = Math.Min(bytes.Length, max);
        var sb = new StringBuilder(count / DumpWidth * 78 + 78);
        for (var at = 0; at < count; at += DumpWidth)
        {
            if (at > 0) sb.Append('\n');
            sb.Append(at.ToString("X8", CultureInfo.InvariantCulture)).Append("  ");
            var n = Math.Min(DumpWidth, count - at);
            for (var i = 0; i < DumpWidth; i++)
            {
                if (i < n) sb.Append(bytes[at + i].ToString("X2", CultureInfo.InvariantCulture)); else sb.Append("  ");
                sb.Append(i == 7 ? "  " : " ");
            }
            sb.Append(' ');
            for (var i = 0; i < n; i++) sb.Append(bytes[at + i] is >= 0x20 and < 0x7f ? (char)bytes[at + i] : '.');
        }
        return sb.ToString();
    }
}
