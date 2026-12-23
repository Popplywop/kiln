using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

using Kiln.Data.Connections;

namespace Kiln.Session;

/// <summary>
/// Reads and writes the session: <c>session.json</c> beside <c>settings.json</c>, and the text of buffers that are
/// not on disk (or differ from it) as <c>autosave/&lt;id&gt;.sql</c>. Scripts are what people type into them, so the
/// directory is for its owner alone (0700) and so are the files (0600). Every write is a sibling file then a rename, so
/// a crash leaves the old session or the new one, never half of one; the autosave files are written before the file
/// that names them for the same reason.
/// </summary>
internal sealed partial class SessionStore
{
    // Generated, not reflection: an ahead-of-time compiled Kiln has none.
    private static readonly JsonTypeInfo<SessionFile> Json = new SessionJson(new JsonSerializerOptions
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
        Converters =
        {
            new JsonStringEnumConverter<AuthenticationKind>(),
            new JsonStringEnumConverter<EncryptMode>(),
            new JsonStringEnumConverter<ConnectionEnvironment>(),
        },
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    }).SessionFile;

    [JsonSerializable(typeof(SessionFile))]
    private sealed partial class SessionJson : JsonSerializerContext;

    // What is on disk for each autosaved buffer, by id: writing is skipped while the version stands and the file is there.
    private readonly Dictionary<int, int> _written = [];
    private readonly object _lock = new();

    /// <summary>A store keeping its files in <paramref name="directory"/>.</summary>
    public SessionStore(string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        Directory = directory;
    }

    /// <summary>The directory <c>session.json</c> and <c>autosave</c> are in.</summary>
    public string Directory { get; }

    /// <summary><c>~/.config/kiln</c>, where the settings and saved connections are.</summary>
    public static string DefaultDirectory { get; } = System.IO.Path.GetDirectoryName(Settings.SettingsStore.DefaultPath)!;

    /// <summary>The session file.</summary>
    public string SessionPath => System.IO.Path.Combine(Directory, "session.json");

    /// <summary>The directory holding unsaved text.</summary>
    public string AutosaveDirectory => System.IO.Path.Combine(Directory, "autosave");

    /// <summary>The autosave file of buffer <paramref name="id"/>.</summary>
    public string AutosavePath(int id) => System.IO.Path.Combine(AutosaveDirectory, id + ".sql");

    /// <summary>
    /// The saved session. A missing file is no session (null); one that cannot be read or understood is also null, with
    /// <paramref name="problem"/> saying why: a launch is not worth refusing over it.
    /// </summary>
    public SessionFile? Load(out string? problem)
    {
        problem = null;
        if (!File.Exists(SessionPath)) return null;
        try
        {
            using var stream = File.OpenRead(SessionPath);
            var file = JsonSerializer.Deserialize(stream, Json);
            if (file is null || file.Buffers is null) { problem = "Ignoring session.json: it is empty."; return null; }
            if (file.Version > SessionFile.CurrentVersion) { problem = "Ignoring session.json: it is from a newer Kiln."; return null; }
            return file;
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            problem = $"Ignoring session.json: {e.Message}";
            return null;
        }
    }

    /// <summary>The autosaved text of buffer <paramref name="id"/>, or null when there is none or it cannot be read.</summary>
    public string? ReadAutosave(int id)
    {
        try
        {
            var path = AutosavePath(id);
            return File.Exists(path) ? File.ReadAllText(path, new UTF8Encoding(false)) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// Writes the session: the autosave files of the buffers that need one, then <c>session.json</c>, then removes the autosave
    /// files nothing refers to any more (a closed buffer's, or one saved to its file since).
    /// </summary>
    public void Save(SessionSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        lock (_lock)
        {
            EnsureDirectory(Directory);
            EnsureDirectory(AutosaveDirectory);

            var keep = new HashSet<string>(StringComparer.Ordinal);
            foreach (var b in snapshot.Buffers)
            {
                if (b.AutosaveText is not { } text) continue;
                var path = AutosavePath(b.Entry.Id);
                keep.Add(System.IO.Path.GetFileName(path));
                if (_written.TryGetValue(b.Entry.Id, out var version) && version == b.Version && File.Exists(path)) continue;
                WriteAtomically(path, text());
                _written[b.Entry.Id] = b.Version;
            }

            var file = new SessionFile { Active = snapshot.Active, Buffers = [.. snapshot.Buffers.Select(b => b.Entry with { Autosave = b.AutosaveText is not null })] };
            WriteAtomically(SessionPath, JsonSerializer.Serialize(file, Json));

            RemoveAutosavesExcept(keep);
            foreach (var id in _written.Keys.Where(id => !keep.Contains(id + ".sql")).ToList()) _written.Remove(id);
        }
    }

    /// <summary>Forgets the session: removes <c>session.json</c> and every autosave file.</summary>
    public void Clear()
    {
        lock (_lock)
        {
            try
            {
                if (File.Exists(SessionPath)) File.Delete(SessionPath);
                RemoveAutosavesExcept([]);
                _written.Clear();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Nothing to forget that can be reached; the next write replaces it.
            }
        }
    }

    /// <summary>
    /// Removes the autosave files of buffers the session no longer holds. Called after a restore, so that text a restore
    /// dropped (a file that has gone) does not stay behind for ever.
    /// </summary>
    public void Prune(IEnumerable<int> keepIds)
    {
        lock (_lock) RemoveAutosavesExcept([.. keepIds.Select(id => id + ".sql")]);
    }

    private void RemoveAutosavesExcept(HashSet<string> keep)
    {
        if (!System.IO.Directory.Exists(AutosaveDirectory)) return;
        foreach (var path in System.IO.Directory.EnumerateFiles(AutosaveDirectory))
        {
            var name = System.IO.Path.GetFileName(path);
            if (keep.Contains(name)) continue;
            try { File.Delete(path); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* Still in use; the next write tries again. */ }
        }
    }

    private static void EnsureDirectory(string path)
    {
        if (System.IO.Directory.Exists(path)) return;
        if (OperatingSystem.IsWindows()) System.IO.Directory.CreateDirectory(path);
        else System.IO.Directory.CreateDirectory(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    // A sibling created with its final permissions, then renamed over the target.
    private static void WriteAtomically(string path, string text)
    {
        var temp = path + ".tmp";
        var options = new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write, Share = FileShare.None };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        using (var stream = new FileStream(temp, options))
        using (var writer = new StreamWriter(stream, new UTF8Encoding(false)))
        {
            writer.Write(text);
        }
        // A file left over from an older run keeps its mode through Create; make it ours.
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(temp, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        File.Move(temp, path, overwrite: true);
    }
}
