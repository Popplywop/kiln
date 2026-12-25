using System.Text;

namespace Kiln.Settings;

/// <summary>Reading and writing the settings file as it is: its encoding, its permissions, and where a symbolic link says it is.</summary>
internal static class SettingsDisk
{
    /// <summary>What a file Kiln makes is written in: UTF-8 with no byte order mark.</summary>
    public static readonly Encoding Utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private static readonly Encoding[] Marked =
    [
        new UTF8Encoding(encoderShouldEmitUTF8Identifier: true, throwOnInvalidBytes: true),
        new UnicodeEncoding(bigEndian: false, byteOrderMark: true, throwOnInvalidBytes: true),
        new UnicodeEncoding(bigEndian: true, byteOrderMark: true, throwOnInvalidBytes: true),
    ];

    /// <summary>The text of <paramref name="path"/> and the encoding that writes it back the same, byte order mark included.</summary>
    /// <exception cref="IOException">The file cannot be read, or is not text; writing back what was made of it would lose bytes.</exception>
    public static (string Text, Encoding Encoding) Read(string path) => Decoded(File.ReadAllBytes(path));

    /// <summary><paramref name="bytes"/> as <see cref="Read"/> gives a file's.</summary>
    public static (string Text, Encoding Encoding) Decoded(byte[] bytes)
    {
        var encoding = Marked.FirstOrDefault(e => bytes.AsSpan().StartsWith(e.Preamble)) ?? Utf8;
        try { return (encoding.GetString(bytes.AsSpan(encoding.Preamble.Length)), encoding); }
        catch (DecoderFallbackException) { throw new IOException("it is not UTF-8 text"); }
    }

    /// <summary>
    /// The bytes of <paramref name="path"/>, or null when there is no such file. Another program may be half way through writing
    /// it, and then it is empty or cut off: text that does not read is looked at again for a moment, unless it has been like that
    /// for a while.
    /// </summary>
    public static byte[]? ReadSettled(string path, Action<int>? sleep = null)
    {
        sleep ??= Thread.Sleep;
        for (var pause = 20; ; pause *= 2)
        {
            byte[] bytes;
            try { bytes = File.ReadAllBytes(path); }
            catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { return null; }
            if (pause > 160 || Reads(bytes) || DateTime.UtcNow - File.GetLastWriteTimeUtc(path) > TimeSpan.FromSeconds(2)) return bytes;
            sleep(pause);
        }
    }

    /// <summary>Makes the folder <paramref name="path"/> is in, when it is not there.</summary>
    public static void MakeFolderOf(string path) => Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!); // a file's full path has a folder

    private static bool Reads(byte[] bytes)
    {
        try { return SettingsText.Reads(Decoded(bytes).Text); }
        catch (IOException) { return false; }
    }

    /// <summary>What a file held when it was read; no bytes when there was none.</summary>
    internal readonly record struct Was(byte[]? Bytes);

    /// <summary>
    /// Writes <paramref name="path"/> through a sibling and a rename, so that nobody ever sees half a file and a crash never leaves
    /// one. A link stays a link: the file it names is replaced.
    /// </summary>
    /// <param name="path">The file, or a link to it.</param>
    /// <param name="text">What it is to hold.</param>
    /// <param name="encoding">How it is written.</param>
    /// <param name="was">With a value, the file is replaced only if it still is what it was.</param>
    /// <param name="orInPlace">Write into the file when it cannot be replaced: its folder cannot be written, or it is mounted on its own.</param>
    /// <returns>Whether it was written.</returns>
    /// <exception cref="UnauthorizedAccessException">The file is read-only, or its folder is.</exception>
    public static bool Replace(string path, string text, Encoding encoding, Was? was = null, bool orInPlace = false)
    {
        var target = Real(path);
        var exists = File.Exists(target);
        // A rename does not ask whether the file may be written.
        if (exists && File.GetAttributes(target).HasFlag(FileAttributes.ReadOnly)) throw new UnauthorizedAccessException(Path.GetFileName(target) + " is read-only.");
        var bytes = Bytes(text, encoding);

        // A name of its own: another window may be doing the same.
        var temp = $"{target}.{Guid.NewGuid():N}.tmp";
        // Only what has to do with the folder may lead to writing in place: a full disk would cut off the file itself.
        static bool IsRefusal(Exception e) => e is IOException or UnauthorizedAccessException;
        try
        {
            FileStream stream;
            try { stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None); }
            catch (Exception e) when (orInPlace && exists && IsRefusal(e)) { File.WriteAllBytes(target, bytes); return true; }
            using (stream) stream.Write(bytes);
            if (!OperatingSystem.IsWindows() && exists) File.SetUnixFileMode(temp, File.GetUnixFileMode(target));

            // The last look at what is about to go, for programs that do not know Kiln's lock.
            if (was is { } before && !Holds(target, before.Bytes)) return false;
            try { File.Move(temp, target, overwrite: true); }
            catch (Exception e) when (orInPlace && exists && IsRefusal(e)) { File.WriteAllBytes(target, bytes); }
            return true;
        }
        finally
        {
            // Gone already when it took the file's place.
            try { File.Delete(temp); }
            catch (Exception e) when (IsRefusal(e)) { }
        }
    }

    private static bool Holds(string target, byte[]? bytes)
    {
        if (bytes is null) return !File.Exists(target);
        try { return File.ReadAllBytes(target).AsSpan().SequenceEqual(bytes); }
        catch (FileNotFoundException) { return false; }
    }

    /// <summary><paramref name="text"/> in <paramref name="encoding"/>, its byte order mark first when it has one.</summary>
    public static byte[] Bytes(string text, Encoding encoding) => [.. encoding.Preamble, .. encoding.GetBytes(text)];

    /// <summary>Whether two paths lead to the same file, through links or not. False when it cannot be found out.</summary>
    public static bool Same(string? a, string? b)
    {
        if (a is null || b is null) return false;
        try { return SamePath(a, b) || string.Equals(Real(a), Real(b), Comparison); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return false; }
    }

    /// <summary>Whether two paths are the same as written, without looking at the disk.</summary>
    public static bool SamePath(string a, string b) => string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), Comparison);

    private static StringComparison Comparison => OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    /// <summary>Where <paramref name="path"/> leads once every link on the way is followed, its directories' included.</summary>
    public static string Real(string path) => Real(Path.GetFullPath(path), 0);

    private static string Real(string full, int links)
    {
        if (Path.GetDirectoryName(full) is not { Length: > 0 } parent) return full;
        var directory = Real(parent, links);
        var here = Path.Combine(directory, Path.GetFileName(full));
        if (new FileInfo(here).LinkTarget is not { } target) return here;
        return links < 40 ? Real(Path.GetFullPath(target, directory), links + 1) : throw new IOException("Too many symbolic links: " + full);
    }
}
