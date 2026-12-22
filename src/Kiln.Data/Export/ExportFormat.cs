namespace Kiln.Data.Export;

/// <summary>A way to write a result set out.</summary>
public enum ExportFormat
{
    /// <summary>Comma separated, RFC 4180: quoted where a field needs it, CRLF between records.</summary>
    Csv,

    /// <summary>Tab separated, quoted the same way, so it pastes into a spreadsheet.</summary>
    Tsv,

    /// <summary>An array of objects, one per row, with numbers, booleans and nulls as JSON has them.</summary>
    Json,

    /// <summary><c>INSERT</c> statements, up to 1000 rows each (a table value constructor's limit).</summary>
    SqlInsert,
}

/// <summary>What <see cref="ResultExporter.Write"/> can be asked to vary.</summary>
/// <param name="TableName">The table <see cref="ExportFormat.SqlInsert"/> inserts into, written as given (the caller quotes it).</param>
/// <param name="Headers">Whether CSV and TSV start with the column names.</param>
/// <param name="MaxChars">Stop after the row that takes the output past this many characters; <see cref="long.MaxValue"/> for no limit.</param>
public sealed record ExportOptions(string TableName = "[dbo].[Results]", bool Headers = true, long MaxChars = long.MaxValue);

/// <summary>What <see cref="ResultExporter.Write"/> wrote.</summary>
/// <param name="Rows">Rows written.</param>
/// <param name="Truncated">Whether it stopped at <see cref="ExportOptions.MaxChars"/> with rows left over.</param>
public sealed record ExportSummary(long Rows, bool Truncated);
