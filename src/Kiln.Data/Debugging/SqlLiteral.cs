using System.Data.SqlTypes;
using System.Globalization;
using System.Text;

namespace Kiln.Data.Debugging;

/// <summary>A <c>sql_variant</c>'s value with the base type it had on the server (<c>varchar(20)</c>, <c>decimal(10,2)</c>), so it goes back as that type.</summary>
/// <param name="Value">The value as SqlClient read it.</param>
/// <param name="BaseType">The base type, with its length, precision or scale, as T-SQL writes it.</param>
public sealed record SqlVariant(object Value, string BaseType)
{
    /// <inheritdoc/>
    public override string ToString() => Convert.ToString(Value, CultureInfo.InvariantCulture) ?? "";
}

/// <summary>
/// A value Kiln read back from the server, written as T-SQL that gives it again, for the next statement's
/// <c>DECLARE</c>. Not parameters: a parameterized command runs through <c>sp_executesql</c>, a scope of its own,
/// and a temp table the statement creates would be dropped when it returned. Every form here is independent of
/// the session's language and date format.
/// </summary>
public static class SqlLiteral
{
    /// <summary>T-SQL for <paramref name="value"/>; the declaration's type converts it.</summary>
    public static string Of(object? value) => value switch
    {
        null or DBNull => "NULL",
        SqlVariant v => $"CAST({Of(v.Value)} AS {v.BaseType})",
        string s => "N'" + s.Replace("'", "''", StringComparison.Ordinal) + "'",
        bool b => b ? "1" : "0",
        byte or short or int or long or sbyte or ushort or uint or ulong => Convert.ToString(value, CultureInfo.InvariantCulture)!,
        decimal d => Decimal(d.ToString(CultureInfo.InvariantCulture)),
        SqlDecimal d => d.IsNull ? "NULL" : Decimal(d.ToString()),
        // R keeps every bit; the E makes it a float literal rather than a decimal one.
        double f => Float(f.ToString("R", CultureInfo.InvariantCulture)),
        float f => Float(((double)f).ToString("R", CultureInfo.InvariantCulture)),
        DateTime t => $"CONVERT(datetime2(7), '{t.ToString("yyyy-MM-ddTHH:mm:ss.fffffff", CultureInfo.InvariantCulture)}', 126)",
        DateTimeOffset t => $"CAST('{t.ToString("yyyy-MM-ddTHH:mm:ss.fffffffzzz", CultureInfo.InvariantCulture)}' AS datetimeoffset(7))",
        DateOnly d => $"CAST('{d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}' AS date)",
        TimeSpan t => $"CAST('{t.ToString(@"hh\:mm\:ss\.fffffff", CultureInfo.InvariantCulture)}' AS time(7))",
        TimeOnly t => $"CAST('{t.ToString("HH:mm:ss.fffffff", CultureInfo.InvariantCulture)}' AS time(7))",
        Guid g => $"CONVERT(uniqueidentifier, '{g:D}')",
        byte[] bytes => Binary(bytes),
        SqlBinary b => b.IsNull ? "NULL" : Binary(b.Value),
        _ => "N'" + (Convert.ToString(value, CultureInfo.InvariantCulture) ?? "").Replace("'", "''", StringComparison.Ordinal) + "'",
    };

    private static string Decimal(string text) => text.StartsWith('-') ? "(" + text + ")" : text;

    private static string Float(string text)
    {
        var literal = text.Contains('E', StringComparison.OrdinalIgnoreCase) ? text : text + "E0";
        return literal.StartsWith('-') ? "(" + literal + ")" : literal;
    }

    private static string Binary(byte[] bytes)
    {
        if (bytes.Length == 0) return "0x";
        var sb = new StringBuilder("0x", 2 + bytes.Length * 2);
        foreach (var b in bytes) sb.Append(b.ToString("X2", CultureInfo.InvariantCulture));
        return sb.ToString();
    }
}
