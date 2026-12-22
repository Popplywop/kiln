using System.Globalization;

namespace Kiln.Data.Catalog;

/// <summary>Writes a column's type the way a <c>CREATE TABLE</c> would: <c>nvarchar(50)</c>, <c>decimal(18,2)</c>.</summary>
public static class SqlTypeFormatter
{
    /// <summary>
    /// The type with its length, precision or scale, from the numbers the catalog reports.
    /// </summary>
    /// <param name="typeName">The name in <c>sys.types</c>.</param>
    /// <param name="maxLength">Bytes, <c>-1</c> for <c>max</c> (<c>sys.columns.max_length</c>).</param>
    /// <param name="precision">Digits (<c>sys.columns.precision</c>).</param>
    /// <param name="scale">Digits after the point, or fractional-second digits.</param>
    /// <param name="userDefinedSchema">The schema of an alias or CLR type, or null for a built-in one; such a type is named, never sized.</param>
    public static string Format(string typeName, short maxLength, byte precision, byte scale, string? userDefinedSchema = null)
    {
        ArgumentNullException.ThrowIfNull(typeName);
        if (userDefinedSchema is not null) return SqlName.Qualified(userDefinedSchema, typeName);

        var inv = CultureInfo.InvariantCulture;
        switch (typeName.ToLowerInvariant())
        {
            case "char" or "varchar" or "binary" or "varbinary":
                return $"{typeName}({(maxLength == -1 ? "max" : maxLength.ToString(inv))})";
            // Unicode types report bytes, two per character.
            case "nchar" or "nvarchar":
                return $"{typeName}({(maxLength == -1 ? "max" : (maxLength / 2).ToString(inv))})";
            case "decimal" or "numeric":
                return $"{typeName}({precision.ToString(inv)},{scale.ToString(inv)})";
            case "datetime2" or "datetimeoffset" or "time":
                return $"{typeName}({scale.ToString(inv)})";
            case "float" when precision != 53:
                return $"float({precision.ToString(inv)})";
            default:
                return typeName;
        }
    }
}
