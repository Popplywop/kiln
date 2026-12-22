namespace Kiln.Data.Catalog;

/// <summary>
/// Quoting of SQL Server identifiers for text that is shown or scripted. Catalog queries never build
/// SQL out of names (they take parameters and switch database with <c>ChangeDatabase</c>); this is for
/// the T-SQL a user will read and run, such as <c>SELECT TOP 1000 * FROM [Sales].[Order]</c>.
/// </summary>
public static class SqlName
{
    /// <summary>
    /// <paramref name="name"/> in square brackets with every <c>]</c> doubled, the same as T-SQL's
    /// <c>QUOTENAME</c>. Always brackets, even a plain name: the result is valid whatever the name is,
    /// including a reserved word, a space, or <c>a]b; DROP</c>.
    /// </summary>
    public static string Quote(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return "[" + name.Replace("]", "]]", StringComparison.Ordinal) + "]";
    }

    /// <summary>The parts quoted and joined with dots, e.g. <c>[Sales].[Order]</c>; null or empty parts are left out.</summary>
    public static string Qualified(params string?[] parts) =>
        string.Join('.', parts.Where(p => !string.IsNullOrEmpty(p)).Select(p => Quote(p!)));
}
