namespace Kiln.Data.Execution;

/// <summary>One column of a result set.</summary>
/// <param name="Ordinal">0-based position.</param>
/// <param name="Name">Column name; empty for an unnamed expression, see <see cref="DisplayName"/>.</param>
/// <param name="TypeName">SQL Server type name, lower case (<c>nvarchar</c>, <c>datetime2</c>, <c>xml</c>, <c>udt</c>).</param>
/// <param name="Size">Declared size in characters or bytes; 2147483647 for <c>(max)</c> types.</param>
/// <param name="Precision">Numeric precision, when the type has one.</param>
/// <param name="Scale">Numeric scale, or fractional-second digits for time types, when the type has one.</param>
/// <param name="AllowsNull">Whether the column can be NULL.</param>
public sealed record ColumnInfo(int Ordinal, string Name, string TypeName, int Size, int? Precision, int? Scale, bool AllowsNull)
{
    /// <summary>The header to show; SSMS says "(No column name)" for an unnamed column.</summary>
    public string DisplayName => Name.Length == 0 ? "(No column name)" : Name;
}
