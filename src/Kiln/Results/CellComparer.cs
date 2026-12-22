using System.Data.SqlTypes;
using System.Globalization;

namespace Kiln.Results;

/// <summary>
/// The order the grid sorts cells in: what SQL Server's <c>ORDER BY</c> would do, apart from collation. NULL is
/// lowest (first ascending, last descending), numbers are compared as numbers whatever their CLR type, dates by
/// the instant, text ignoring case with ordinal rules (never the user's culture, so the order is the same on every
/// machine), bytes by value. Values of different kinds (a <c>sql_variant</c> column) sort by kind.
/// </summary>
internal static class CellComparer
{
    private enum Rank { Number, Boolean, Temporal, Text, Bytes, Guid, Other }

    /// <summary>Compares two cell values.</summary>
    public static int Compare(object? a, object? b)
    {
        var aNull = a is null or DBNull;
        var bNull = b is null or DBNull;
        if (aNull || bNull) return aNull && bNull ? 0 : aNull ? -1 : 1;

        // The common cases, before the general path's type tests.
        if (a is string sa && b is string sb) return string.Compare(sa, sb, StringComparison.OrdinalIgnoreCase);
        if (a is int ia && b is int ib) return ia.CompareTo(ib);
        if (a is decimal ma && b is decimal mb) return ma.CompareTo(mb);
        if (a is long la && b is long lb) return la.CompareTo(lb);
        if (a is DateTime ta && b is DateTime tb) return ta.CompareTo(tb);
        if (a is double xa && b is double xb) return xa.CompareTo(xb);

        var ra = RankOf(a!);
        var rb = RankOf(b!);
        if (ra != rb) return ra.CompareTo(rb);
        return ra switch
        {
            Rank.Number => CompareNumbers(a!, b!),
            Rank.Boolean => ((bool)a!).CompareTo((bool)b!),
            Rank.Temporal => Ticks(a!).CompareTo(Ticks(b!)),
            Rank.Text => string.Compare((string)a!, (string)b!, StringComparison.OrdinalIgnoreCase),
            Rank.Bytes => ((byte[])a!).AsSpan().SequenceCompareTo((byte[])b!),
            Rank.Guid => ((Guid)a!).CompareTo((Guid)b!),
            _ => string.Compare(Convert.ToString(a, CultureInfo.InvariantCulture), Convert.ToString(b, CultureInfo.InvariantCulture), StringComparison.OrdinalIgnoreCase),
        };
    }

    /// <summary>Whether <paramref name="value"/> is a number as far as sorting and filtering are concerned.</summary>
    public static bool IsNumber(object? value) => value is not null && RankOf(value) == Rank.Number;

    /// <summary>Compares a numeric cell with a decimal; the cell must be a number (see <see cref="IsNumber"/>).</summary>
    public static int CompareToDecimal(object number, decimal other) => CompareNumbers(number, other);

    private static Rank RankOf(object v) => v switch
    {
        sbyte or byte or short or ushort or int or uint or long or ulong or decimal or double or float or SqlDecimal => Rank.Number,
        bool => Rank.Boolean,
        DateTime or DateTimeOffset or DateOnly or TimeOnly or TimeSpan => Rank.Temporal,
        string => Rank.Text,
        byte[] => Rank.Bytes,
        Guid => Rank.Guid,
        _ => Rank.Other,
    };

    private static long Ticks(object v) => v switch
    {
        DateTime d => d.Ticks,
        DateTimeOffset o => o.UtcTicks,
        DateOnly d => d.DayNumber * TimeSpan.TicksPerDay,
        TimeOnly t => t.Ticks,
        _ => ((TimeSpan)v).Ticks,
    };

    private static int CompareNumbers(object a, object b)
    {
        // numeric(38,x) columns arrive as SqlDecimal (wider than a decimal); two of them compare exactly.
        if (a is SqlDecimal sa && b is SqlDecimal sb && !sa.IsNull && !sb.IsNull) return sa.CompareTo(sb);
        if (TryLong(a, out var la) && TryLong(b, out var lb)) return la.CompareTo(lb);
        if (!IsFloat(a) && !IsFloat(b) && TryDecimal(a, out var da) && TryDecimal(b, out var db)) return da.CompareTo(db);
        return ToDouble(a).CompareTo(ToDouble(b));
    }

    private static bool IsFloat(object v) => v is double or float;

    private static bool TryLong(object v, out long l)
    {
        switch (v)
        {
            case int i: l = i; return true;
            case long x: l = x; return true;
            case short s: l = s; return true;
            case byte b: l = b; return true;
            case sbyte sb: l = sb; return true;
            case ushort us: l = us; return true;
            case uint ui: l = ui; return true;
            case ulong ul when ul <= long.MaxValue: l = (long)ul; return true;
            default: l = 0; return false;
        }
    }

    private static bool TryDecimal(object v, out decimal d)
    {
        switch (v)
        {
            case decimal m: d = m; return true;
            case SqlDecimal sd when !sd.IsNull && sd.Precision <= 28: d = sd.Value; return true;
            case ulong ul: d = ul; return true;
            default:
                if (TryLong(v, out var l)) { d = l; return true; }
                d = 0;
                return false;
        }
    }

    private static double ToDouble(object v) => v switch
    {
        double d => d,
        float f => f,
        decimal m => (double)m,
        SqlDecimal sd => sd.ToDouble(),
        ulong ul => ul,
        _ => TryLong(v, out var l) ? l : 0,
    };
}
