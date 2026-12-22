using System.Text.Json;
using System.Text.Json.Serialization;

namespace Kiln.Settings;

/// <summary>
/// What the user has chosen to keep between runs. A plain value with no passwords or paths worth
/// protecting; the file is read once at launch and rewritten by a command when a setting changes.
/// </summary>
internal sealed record KilnSettings
{
    /// <summary>Whether the editor takes Vim keys.</summary>
    public bool Vim { get; init; }

    /// <summary>
    /// Whether Vim's yanks and deletes also go to the system clipboard (Neovim's
    /// <c>clipboard=unnamedplus</c>). On when the file does not say, since copying out of an editor
    /// into the rest of the desktop is what people expect first.
    /// </summary>
    public bool VimClipboard { get; init; } = true;
}

/// <summary>Reads and writes <see cref="KilnSettings"/> as <c>settings.json</c>, next to the saved connections.</summary>
internal sealed class SettingsStore
{
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    };

    /// <summary>A store over <paramref name="path"/>.</summary>
    public SettingsStore(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        Path = path;
    }

    /// <summary>The file this store reads and writes.</summary>
    public string Path { get; }

    /// <summary><c>~/.config/kiln/settings.json</c>, beside <c>connections.json</c>.</summary>
    public static string DefaultPath { get; } = System.IO.Path.Combine(
        System.IO.Path.GetDirectoryName(Data.Connections.ProfileStore.DefaultPath)!, "settings.json");

    /// <summary>
    /// The settings in the file. A missing file gives the defaults; so does one that cannot be read or
    /// parsed, with <paramref name="problem"/> saying why, because a preference file is not worth
    /// refusing to start over.
    /// </summary>
    public KilnSettings Load(out string? problem)
    {
        problem = null;
        if (!File.Exists(Path)) return new KilnSettings();
        try
        {
            using var stream = File.OpenRead(Path);
            return JsonSerializer.Deserialize<KilnSettings>(stream, Json) ?? new KilnSettings();
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            problem = $"Ignoring {System.IO.Path.GetFileName(Path)}: {e.Message}";
            return new KilnSettings();
        }
    }

    /// <summary>Replaces the file's contents with <paramref name="settings"/>, atomically.</summary>
    public void Save(KilnSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var full = System.IO.Path.GetFullPath(Path);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(full)!);

        // A sibling then a rename, so a crash never leaves half a file.
        var temp = full + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(settings, Json));
        File.Move(temp, full, overwrite: true);
    }
}
