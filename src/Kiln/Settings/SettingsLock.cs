namespace Kiln.Settings;

/// <summary>
/// Keeps two windows of Kiln from changing the settings file at once: each reads, changes and writes it while it holds
/// <c>settings.json.lock</c> open for itself alone. The system lets go of that when the process ends, however it ends, so a
/// crash leaves nothing behind but the empty file. That file is never removed: whoever was waiting for it would be left
/// holding one that nobody else sees.
/// </summary>
internal static class SettingsLock
{
    /// <summary>How long to wait for the other window. A change takes milliseconds; one that is stopped half way must not stop this one for good.</summary>
    public static readonly TimeSpan Patience = TimeSpan.FromSeconds(2);

    private static readonly TimeSpan Pause = TimeSpan.FromMilliseconds(10);

    /// <summary>
    /// Holds the lock of <paramref name="path"/> until disposed. Null, and then the caller goes on without, when there cannot be one
    /// (a folder that cannot be written, a file system without locks) or <paramref name="patience"/> ran out: the write itself
    /// still replaces the file as a whole, and only a change made at the same moment could be missed.
    /// </summary>
    public static IDisposable? Hold(string path, TimeSpan patience)
    {
        var name = path + ".lock";
        var waited = System.Diagnostics.Stopwatch.StartNew();
        while (true)
        {
            try { return new FileStream(name, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, bufferSize: 1); }
            // Taken, if it is there; if it is not, it could not be made and waiting will not help.
            catch (IOException) when (File.Exists(name) && waited.Elapsed < patience) { Thread.Sleep(Pause); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException) { return null; }
        }
    }
}
