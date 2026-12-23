using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace Kiln.History;

/// <summary>
/// Reads and appends the query history: one JSON object per line, so an append never rewrites what is
/// there and a line damaged by a crash or a hand edit costs only itself. The file keeps the newest
/// <see cref="MaxEntries"/> runs; going over rewrites it without the oldest (atomically, as the settings file is).
/// </summary>
internal sealed partial class HistoryStore
{
    /// <summary>How many runs the file keeps.</summary>
    public const int DefaultMaxEntries = 2000;

    // Generated, not reflection: an ahead-of-time compiled Kiln has none.
    private static readonly JsonTypeInfo<HistoryEntry> Json = new HistoryJson(new JsonSerializerOptions
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
        // Not escaped to \uXXXX: a script with accents or CJK stays readable in the file.
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    }).HistoryEntry;

    [JsonSerializable(typeof(HistoryEntry))]
    private sealed partial class HistoryJson : JsonSerializerContext;

    /// <summary>A store over <paramref name="path"/> keeping <paramref name="maxEntries"/> runs.</summary>
    public HistoryStore(string path, int maxEntries = DefaultMaxEntries)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        Path = path;
        MaxEntries = Math.Max(1, maxEntries);
    }

    /// <summary>The file.</summary>
    public string Path { get; }

    /// <summary>How many runs it keeps.</summary>
    public int MaxEntries { get; }

    /// <summary><c>history.jsonl</c> beside <c>settings.json</c>.</summary>
    public static string DefaultPath { get; } = System.IO.Path.Combine(
        System.IO.Path.GetDirectoryName(Settings.SettingsStore.DefaultPath)!, "history.jsonl");

    /// <summary>
    /// The runs in the file, newest first. A missing file is no history; a line that is not a valid entry is
    /// skipped. <paramref name="skipped"/> counts those lines.
    /// </summary>
    public IReadOnlyList<HistoryEntry> Load(out int skipped)
    {
        skipped = 0;
        var entries = new List<HistoryEntry>();
        if (!File.Exists(Path)) return entries;

        // FileShare.ReadWrite: another Kiln may be appending as this one reads.
        using var stream = new FileStream(Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream);
        while (reader.ReadLine() is { } line)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            if (Parse(line) is { } entry) entries.Add(entry);
            else skipped++;
        }
        entries.Reverse();
        return entries;
    }

    /// <summary>Adds <paramref name="entry"/> to the end of the file, creating it (readable by its owner only) and trimming it when it has grown past the limit.</summary>
    public void Append(HistoryEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var full = System.IO.Path.GetFullPath(Path);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(full)!);

        var line = JsonSerializer.Serialize(entry.Capped(), Json);
        // A lone \n would otherwise glue this line to a last line a crash left unfinished.
        var needsBreak = EndsMidLine(full);
        var existed = File.Exists(full);
        using (var stream = new FileStream(full, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete))
        using (var writer = new StreamWriter(stream, new System.Text.UTF8Encoding(false)))
        {
            if (!existed) OwnerOnly(full);
            if (needsBreak) writer.Write('\n');
            writer.Write(line);
            writer.Write('\n');
        }
        Trim(full);
    }

    /// <summary>Empties the history.</summary>
    public void Clear()
    {
        if (File.Exists(Path)) File.Delete(Path);
    }

    private static bool EndsMidLine(string full)
    {
        if (!File.Exists(full)) return false;
        using var stream = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (stream.Length == 0) return false;
        stream.Seek(-1, SeekOrigin.End);
        return stream.ReadByte() != '\n';
    }

    // Keeps the newest MaxEntries lines. Corrupt lines are dropped by the rewrite, since nothing can read them.
    private void Trim(string full)
    {
        var lines = new List<string>();
        var damaged = false;
        using (var stream = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        using (var reader = new StreamReader(stream))
        {
            while (reader.ReadLine() is { } line)
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                if (Parse(line) is null) { damaged = true; continue; }
                lines.Add(line);
            }
        }
        if (lines.Count <= MaxEntries && !damaged) return;

        var temp = full + ".tmp";
        File.WriteAllLines(temp, lines.Skip(Math.Max(0, lines.Count - MaxEntries)), new System.Text.UTF8Encoding(false));
        OwnerOnly(temp);
        File.Move(temp, full, overwrite: true);
    }

    private static HistoryEntry? Parse(string line)
    {
        try
        {
            var entry = JsonSerializer.Deserialize(line, Json);
            // A line of valid JSON that is not an entry (null, or without a script) is no use to anyone.
            return entry is { Text: not null, Server: not null, Database: not null } ? entry : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    // Scripts hold what people type into them; the file is nobody else's business.
    private static void OwnerOnly(string path)
    {
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
    }
}
