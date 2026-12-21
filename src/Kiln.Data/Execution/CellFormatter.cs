using System.Data.SqlTypes;
using System.Globalization;
using System.Text;

namespace Kiln.Data.Execution;

/// <summary>Limits for <see cref="CellFormatter"/>.</summary>
/// <param name="MaxTextLength">Longest text shown, in characters, before the truncation marker.</param>
/// <param name="MaxBinaryBytes">Most bytes shown of a binary value.</param>
public sealed record CellFormatOptions(int MaxTextLength = 4096, int MaxBinaryBytes = 256);

/// <summary>Turns a raw cell value into the text SSMS would show in its grid.</summary>
public static class CellFormatter
{
    /// <summary>What SQL NULL looks like.</summary>
    public const string Null = "NULL";

    /// <summary>Formats a cell of <paramref name="column"/>.</summary>
    public static string Format(object? value, ColumnInfo column, CellFormatOptions? options = null) =>
        Format(value, column.TypeName, column.Scale, options);

    /// <summary>
    /// Formats <paramref name="value"/> for a column of SQL type <paramref name="typeName"/>.
    /// <list type="bullet">
    /// <item>NULL (null or DBNull): <c>NULL</c>. bit: <c>1</c>/<c>0</c>. Integers and floats: invariant culture; floats shortest round-trip form.</item>
    /// <item>decimal/numeric keep their scale (<c>1.50</c>), also past 28 digits; money and smallmoney show 4 decimals.</item>
    /// <item>binary, varbinary, timestamp: <c>0x</c> and upper-case hex, cut at <see cref="CellFormatOptions.MaxBinaryBytes"/> with a marker.</item>
    /// <item>date <c>yyyy-MM-dd</c>; smalldatetime <c>yyyy-MM-dd HH:mm:ss</c>; datetime <c>yyyy-MM-dd HH:mm:ss.fff</c>;
    /// datetime2, time and datetimeoffset show <paramref name="scale"/> fractional digits (default 7), datetimeoffset adds <c> +hh:mm</c>.</item>
    /// <item>uniqueidentifier: upper-case with hyphens.</item>
    /// <item>Text, xml and json: line breaks and tabs become spaces so a cell stays one line; past
    /// <see cref="CellFormatOptions.MaxTextLength"/> characters it is cut and ends with <c>… [N chars]</c>.</item>
    /// </list>
    /// </summary>
    public static string Format(object? value, string typeName, int? scale = null, CellFormatOptions? options = null)
    {
        options ??= new CellFormatOptions();
        if (value is null or DBNull) return Null;
        var type = typeName.ToLowerInvariant();
        var digits = Math.Clamp(scale ?? 7, 0, 7);

        switch (value)
        {
            case SqlDecimal sd:
                return sd.IsNull ? Null : sd.ToString();
            case bool b:
                return b ? "1" : "0";
            case byte[] bytes:
                return Hex(bytes, options.MaxBinaryBytes);
            case string s:
                return Text(s, options.MaxTextLength);
            case Guid g:
                return g.ToString("D").ToUpperInvariant();
            case DateTime dt:
                return type switch
                {
                    "date" => dt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    "smalldatetime" => dt.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
                    "datetime2" => dt.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + Fraction(dt.TimeOfDay.Ticks, digits),
                    _ => dt.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture),
                };
            case DateOnly d:
                return d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            case TimeOnly t:
                return t.ToString("HH:mm:ss", CultureInfo.InvariantCulture) + Fraction(t.Ticks % TimeSpan.TicksPerSecond, digits, withinSecond: true);
            case TimeSpan ts:
                return ts.ToString("hh\\:mm\\:ss", CultureInfo.InvariantCulture) + Fraction(ts.Ticks % TimeSpan.TicksPerSecond, digits, withinSecond: true);
            case DateTimeOffset dto:
            {
                var offset = dto.Offset;
                var sign = offset < TimeSpan.Zero ? '-' : '+';
                var abs = offset.Duration();
                return dto.DateTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)
                    + Fraction(dto.TimeOfDay.Ticks, digits)
                    + $" {sign}{abs.Hours:00}:{abs.Minutes:00}";
            }
            case decimal m:
                return type is "money" or "smallmoney"
                    ? m.ToString("F4", CultureInfo.InvariantCulture)
                    : m.ToString(CultureInfo.InvariantCulture);
            case double dbl:
                return dbl.ToString("R", CultureInfo.InvariantCulture);
            case float f:
                return f.ToString("R", CultureInfo.InvariantCulture);
            case IFormattable formattable:
                return formattable.ToString(null, CultureInfo.InvariantCulture);
            default:
                return Text(value.ToString() ?? "", options.MaxTextLength);
        }
    }

    // Fractional seconds of a tick count that may include whole hours (a date-time's time of day).
    private static string Fraction(long ticks, int digits, bool withinSecond = false)
    {
        if (digits == 0) return "";
        var frac = withinSecond ? ticks : ticks % TimeSpan.TicksPerSecond;
        return "." + frac.ToString("0000000", CultureInfo.InvariantCulture)[..digits];
    }

    private static string Hex(byte[] bytes, int max)
    {
        var shown = Math.Min(bytes.Length, Math.Max(max, 0));
        var sb = new StringBuilder(2 + (shown * 2) + 24);
        sb.Append("0x").Append(Convert.ToHexString(bytes, 0, shown));
        if (shown < bytes.Length) sb.Append("… [").Append(bytes.Length.ToString(CultureInfo.InvariantCulture)).Append(" bytes]");
        return sb.ToString();
    }

    private static string Text(string s, int max)
    {
        var truncated = s.Length > max;
        var shown = truncated ? s[..Math.Max(max, 0)] : s;
        if (shown.AsSpan().IndexOfAny('\r', '\n', '\t') >= 0)
        {
            var sb = new StringBuilder(shown.Length);
            for (var i = 0; i < shown.Length; i++)
            {
                var c = shown[i];
                if (c == '\r' && i + 1 < shown.Length && shown[i + 1] == '\n') i++; // CRLF is one break
                sb.Append(c is '\r' or '\n' or '\t' ? ' ' : c);
            }
            shown = sb.ToString();
        }
        return truncated ? shown + "… [" + s.Length.ToString(CultureInfo.InvariantCulture) + " chars]" : shown;
    }
}
