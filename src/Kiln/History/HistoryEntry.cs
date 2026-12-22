using System.Text.Json.Serialization;

namespace Kiln.History;

/// <summary>How a run ended.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<HistoryStatus>))]
internal enum HistoryStatus
{
    /// <summary>It finished without an error.</summary>
    Success,

    /// <summary>The server reported an error, or the run could not start.</summary>
    Error,

    /// <summary>The user cancelled it.</summary>
    Cancelled,
}

/// <summary>
/// One run, as the history file keeps it. Holds server and database names only: a connection string, and
/// with it a password, never gets this far.
/// </summary>
/// <param name="Time">When the run started.</param>
/// <param name="Server">The server, as the connection named it.</param>
/// <param name="Database">The database the run started in.</param>
/// <param name="Text">The script or selection that ran.</param>
/// <param name="DurationMs">Wall time in milliseconds.</param>
/// <param name="Rows">Rows returned across all result sets.</param>
/// <param name="Status">How it ended.</param>
internal sealed record HistoryEntry(
    DateTimeOffset Time, string Server, string Database, string Text, long DurationMs, long Rows, HistoryStatus Status)
{
    /// <summary>Longest script kept whole; a longer one is cut, since the file is for finding what was run, not an archive.</summary>
    public const int MaxTextLength = 64 * 1024;

    /// <summary>The first line with something on it, trimmed, for the list.</summary>
    public string FirstLine
    {
        get
        {
            foreach (var line in Text.Split('\n'))
                if (line.Trim() is { Length: > 0 } trimmed) return trimmed;
            return "";
        }
    }

    /// <summary>The entry with its text cut to <see cref="MaxTextLength"/>.</summary>
    public HistoryEntry Capped() =>
        Text.Length <= MaxTextLength ? this : this with { Text = Text[..MaxTextLength] + "\n-- … cut by Kiln history" };
}
