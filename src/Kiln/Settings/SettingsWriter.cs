namespace Kiln.Settings;

/// <summary>A setting Kiln itself changed.</summary>
/// <param name="Number">Counts the changes, so that of two to one setting the later is known.</param>
/// <param name="Path">The setting, as property names from the root.</param>
/// <param name="Raw">Its new value as JSON.</param>
internal sealed record SettingChange(int Number, IReadOnlyList<string> Path, string Raw)
{
    /// <summary>The setting as one word: <c>explorer.width</c>.</summary>
    public string Name => string.Join('.', Path);
}

/// <summary>
/// Everything Kiln writes to the settings file goes through here, one write at a time. The commands that do it run side by
/// side and may arrive in any order; the changes' numbers decide, so an older write never undoes a newer one. A handle the
/// model holds, as it does a session: the lock and the numbers belong to the file on disk, not to the window's state.
/// </summary>
internal sealed class SettingsWriter
{
    private readonly Lock _lock = new();
    private readonly Dictionary<string, SettingChange> _latest = [];

    // The changes the text last saved from the editor already had in it, by number.
    private int _saved;

    /// <summary>
    /// Makes <paramref name="change"/> in the file as it is now, so an edit made outside Kiln is kept. Returns the file's text
    /// afterwards; null, with <paramref name="fault"/> saying why, when the file cannot be read, and then it is left alone.
    /// </summary>
    public string? Write(string path, SettingChange change, out JsonFault? fault)
    {
        lock (_lock)
        {
            fault = null;
            var (text, encoding) = File.Exists(path) ? SettingsDisk.Read(path) : (SettingsText.Default, SettingsDisk.Utf8);
            if (change.Number <= _saved || (_latest.TryGetValue(change.Name, out var newer) && newer.Number > change.Number)) return text;
            if (SettingsText.Set(text, change.Path, change.Raw, out fault) is not { } next) return null;
            if (next != text || !File.Exists(path)) SettingsDisk.Replace(path, next, encoding);
            _latest[change.Name] = change;
            return next;
        }
    }

    /// <summary>
    /// Writes the text of the editor to <paramref name="path"/>. The text has the changes up to <paramref name="upTo"/> in it;
    /// later ones that got to the file first are made in it again. Returns what was written.
    /// </summary>
    public string Save(string path, string text, int upTo)
    {
        lock (_lock)
        {
            foreach (var change in _latest.Values.Where(c => c.Number > upTo)) text = SettingsText.Set(text, change.Path, change.Raw, out _) ?? text;
            // In place and not by a rename, as every file saved from the editor.
            File.WriteAllBytes(path, SettingsDisk.Bytes(text, EncodingOf(path)));
            _saved = Math.Max(_saved, upTo);
            return text;
        }
    }

    /// <summary>Makes the file with the defaults in it when there is none, and says whether it did.</summary>
    public bool Create(string path)
    {
        lock (_lock)
        {
            if (File.Exists(path)) return false;
            SettingsDisk.Replace(path, SettingsText.Default, SettingsDisk.Utf8);
            return true;
        }
    }

    private static System.Text.Encoding EncodingOf(string path)
    {
        // A file whose bytes are not text is being replaced by text.
        try { return File.Exists(path) ? SettingsDisk.Read(path).Encoding : SettingsDisk.Utf8; }
        catch (IOException) { return SettingsDisk.Utf8; }
    }
}
