using System.Text.Json;
using System.Text.Json.Serialization;

namespace Kiln.Data.Connections;

/// <summary>
/// Reads and writes saved connection profiles as JSON. The file has no passwords because
/// <see cref="ConnectionProfile"/> has no password field. On Unix it is created owner-only (0600)
/// in a directory created owner-only (0700), since server names and logins are still worth keeping private.
/// </summary>
public sealed class ProfileStore
{
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>Creates a store over <paramref name="path"/>.</summary>
    public ProfileStore(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        Path = path;
    }

    /// <summary>The file this store reads and writes.</summary>
    public string Path { get; }

    /// <summary><c>~/.config/kiln/connections.json</c>.</summary>
    public static string DefaultPath { get; } = System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config", "kiln", "connections.json");

    /// <summary>A store at <see cref="DefaultPath"/>.</summary>
    public static ProfileStore Default() => new(DefaultPath);

    /// <summary>Loads the profiles; a missing file is an empty list.</summary>
    /// <exception cref="InvalidDataException">The file is not valid profile JSON.</exception>
    public IReadOnlyList<ConnectionProfile> Load()
    {
        if (!File.Exists(Path)) return [];
        try
        {
            using var stream = File.OpenRead(Path);
            var file = JsonSerializer.Deserialize<ProfileFile>(stream, Json);
            return file?.Profiles ?? [];
        }
        catch (JsonException e)
        {
            throw new InvalidDataException($"{Path} is not a valid connections file: {e.Message}", e);
        }
    }

    /// <summary>Replaces the file's contents with <paramref name="profiles"/>, atomically.</summary>
    public void Save(IEnumerable<ConnectionProfile> profiles)
    {
        ArgumentNullException.ThrowIfNull(profiles);
        var dir = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(Path))!;
        if (!OperatingSystem.IsWindows())
            Directory.CreateDirectory(dir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        else
            Directory.CreateDirectory(dir);

        // Write a sibling then rename, so a crash never leaves half a file. The temp file is created
        // 0600 up front: chmod after writing would leave a window where it is world-readable.
        var temp = Path + ".tmp";
        File.Delete(temp);
        var options = new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write, Share = FileShare.None };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        using (var stream = new FileStream(temp, options))
        {
            JsonSerializer.Serialize(stream, new ProfileFile(profiles.ToList()), Json);
        }
        File.Move(temp, Path, overwrite: true);
    }

    private sealed record ProfileFile(List<ConnectionProfile> Profiles);
}
