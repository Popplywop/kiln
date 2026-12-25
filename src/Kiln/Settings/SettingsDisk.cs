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
    public static (string Text, Encoding Encoding) Read(string path)
    {
        var bytes = File.ReadAllBytes(path);
        var encoding = Marked.FirstOrDefault(e => bytes.AsSpan().StartsWith(e.Preamble)) ?? Utf8;
        try { return (encoding.GetString(bytes.AsSpan(encoding.Preamble.Length)), encoding); }
        catch (DecoderFallbackException) { throw new IOException("it is not UTF-8 text"); }
    }

    /// <summary>Writes <paramref name="path"/> through a sibling and a rename, so that a crash never leaves half a file. A link stays a link: the file it names is replaced.</summary>
    public static void Replace(string path, string text, Encoding encoding)
    {
        var target = Real(path);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!); // a file's full path has a directory
        var temp = target + ".tmp";
        File.WriteAllBytes(temp, Bytes(text, encoding));
        if (!OperatingSystem.IsWindows() && File.Exists(target)) File.SetUnixFileMode(temp, File.GetUnixFileMode(target));
        File.Move(temp, target, overwrite: true);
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
