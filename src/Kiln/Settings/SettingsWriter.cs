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

/// <summary>The settings file after a write.</summary>
/// <param name="Text">What it holds.</param>
/// <param name="UpTo">The last of Kiln's own changes that is in it, with all before it, or that the user's text has since replaced.</param>
/// <param name="Order">Counts the writes: of two answers the one with the higher number tells how the file is.</param>
/// <param name="Version">For a text saved from the editor, the version of the buffer that is in the file.</param>
internal sealed record SettingsWrite(string Text, int UpTo, int Order, int Version = 0);

/// <summary>
/// Everything Kiln writes to the settings file goes through here, one write at a time, in this window and across windows
/// (<see cref="SettingsLock"/>). The commands that do it run side by side and may arrive in any order; the numbers they carry
/// decide, so an older write never undoes a newer one. A handle the model holds, as it does a session: the lock and the
/// numbers belong to the file on disk, not to the window's state.
/// </summary>
internal sealed class SettingsWriter
{
    // Another program that keeps writing the file is given way to this often.
    private const int Attempts = 5;

    /// <summary>How long to wait for another window that is writing.</summary>
    public TimeSpan Patience { get; init; } = SettingsLock.Patience;

    private readonly Lock _lock = new();
    private readonly Dictionary<string, SettingChange> _latest = [];
    private readonly Dictionary<int, int> _versions = [];

    // The changes the text last saved from the editor already had in it, by number.
    private int _saved;
    private int _order;

    private int UpTo => _latest.Values.Select(c => c.Number).Append(_saved).Max();

    /// <summary>
    /// Makes <paramref name="changes"/> in the file as it is now, so an edit made outside Kiln is kept. A command brings every
    /// change that is not known to be in the file, so whichever comes first leaves it as if they had come in order. Null, with
    /// <paramref name="fault"/> saying why, when the file cannot be read, and then it is left alone.
    /// </summary>
    /// <param name="path">The settings file.</param>
    /// <param name="changes">The changes, in the order they were made.</param>
    /// <param name="missing">The text to start from when the file is gone, or empty and staying so.</param>
    /// <param name="fault">Why nothing was written.</param>
    public SettingsWrite? Write(string path, IReadOnlyList<SettingChange> changes, Func<string> missing, out JsonFault? fault)
    {
        lock (_lock)
        {
            SettingsDisk.MakeFolderOf(path);
            using var held = SettingsLock.Hold(path, Patience);
            for (var attempt = 0; attempt < Attempts; attempt++)
            {
                var bytes = SettingsDisk.ReadSettled(path);
                var (text, encoding) = bytes is null ? ("", SettingsDisk.Utf8) : SettingsDisk.Decoded(bytes);
                fault = null;
                var due = changes.Where(c => c.Number > _saved && !(_latest.TryGetValue(c.Name, out var newer) && newer.Number >= c.Number)).ToList();
                var next = due.Count > 0 && string.IsNullOrWhiteSpace(text) ? missing() : text;
                foreach (var change in due)
                {
                    if (SettingsText.Set(next, change.Path, change.Raw, out fault) is not { } changed) return null;
                    next = changed;
                }
                if (next != text && !SettingsDisk.Replace(path, next, encoding, new(bytes))) continue;
                foreach (var change in due) _latest[change.Name] = change;
                return new SettingsWrite(next, UpTo, ++_order);
            }
            throw new IOException(Path.GetFileName(path) + " is being changed by another program.");
        }
    }

    /// <summary>
    /// Writes the text of the editor to the settings file. The text has the changes up to <paramref name="upTo"/> in it; later
    /// ones that got to the file first are made in it again. A text older than one already saved from the same buffer is not
    /// written.
    /// </summary>
    public SettingsWrite Save(string path, string text, int upTo, int bufferId = 0, int version = 0)
    {
        lock (_lock)
        {
            using var held = SettingsLock.Hold(path, Patience);
            if (_versions.TryGetValue(bufferId, out var newer) && newer > version)
                return new SettingsWrite(SettingsDisk.Read(path).Text, UpTo, ++_order, newer);

            foreach (var change in _latest.Values.Where(c => c.Number > upTo)) text = SettingsText.Set(text, change.Path, change.Raw, out _) ?? text;
            SettingsDisk.Replace(path, text, EncodingOf(path), orInPlace: true);
            _versions[bufferId] = version;
            // Changes that a text which does not read cannot have in it are still to come.
            if (SettingsText.Reads(text)) _saved = Math.Max(_saved, upTo);
            return new SettingsWrite(text, UpTo, ++_order, version);
        }
    }

    /// <summary>Makes the file with <paramref name="text"/> in it when there is none, and says whether it did.</summary>
    public bool Create(string path, string text)
    {
        lock (_lock)
        {
            if (File.Exists(path)) return false;
            SettingsDisk.MakeFolderOf(path);
            using var held = SettingsLock.Hold(path, Patience);
            return SettingsDisk.Replace(path, text, SettingsDisk.Utf8, new(null));
        }
    }

    private static System.Text.Encoding EncodingOf(string path)
    {
        // A file whose bytes are not text is being replaced by text.
        try { return File.Exists(path) ? SettingsDisk.Read(path).Encoding : SettingsDisk.Utf8; }
        catch (IOException) { return SettingsDisk.Utf8; }
    }
}
