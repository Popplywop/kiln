using System.Text;

namespace Kiln.Files;

/// <summary>Reads a script from disk for the editor, refusing what would only make the editor sluggish or garbled.</summary>
internal static class FileLoader
{
    /// <summary>
    /// Largest file the editor opens. The buffer is a list of lines and the whole text is tokenized and
    /// parsed on every pause in typing, which stays comfortable for a script of a few megabytes;
    /// a 10 MB limit leaves room for a large generated script while stopping a data dump or log
    /// from freezing the editor.
    /// </summary>
    public const long MaxBytes = 10L * 1024 * 1024;

    /// <summary>How much of the start of the file is checked for the NUL characters binary files are full of.</summary>
    private const int BinaryProbe = 8000;

    /// <summary>The text of <paramref name="path"/>, or the reason it cannot be opened.</summary>
    public static (string? Text, string? Error) Read(string path, long maxBytes = MaxBytes)
    {
        // Messages name the file, not its path: they are shown on one line, where a long path would push the news off the end.
        var name = Path.GetFileName(path);
        try
        {
            if (Directory.Exists(path)) return (null, name + " is a directory.");
            var info = new FileInfo(path);
            if (!info.Exists) return (null, "File not found: " + name);
            if (info.Length > maxBytes)
                return (null, $"{name} is {info.Length / (1024.0 * 1024.0):0.#} MB; Kiln opens files up to {maxBytes / (1024.0 * 1024.0):0.#} MB.");

            // A byte order mark picks UTF-8 or UTF-16 (SSMS writes either); without one, UTF-8, with
            // bad bytes shown as U+FFFD rather than refusing the file.
            using var reader = new StreamReader(path, new UTF8Encoding(false), detectEncodingFromByteOrderMarks: true);
            var text = reader.ReadToEnd();
            return text.AsSpan(0, Math.Min(text.Length, BinaryProbe)).Contains('\0')
                ? (null, name + " looks like a binary file.")
                : (text, null);
        }
        catch (UnauthorizedAccessException)
        {
            return (null, "Permission denied: " + name);
        }
        catch (Exception e) when (e is IOException or ArgumentException or NotSupportedException)
        {
            return (null, $"Cannot read {name}: {e.Message}");
        }
    }

    /// <summary>The entries of <paramref name="directory"/>, directories first, or the reason it cannot be listed.</summary>
    public static (IReadOnlyList<DirEntry> Entries, string? Error) List(string directory, int max = 5000)
    {
        try
        {
            var entries = new DirectoryInfo(directory).EnumerateFileSystemInfos()
                .Take(max)
                .Select(i => new DirEntry(i.Name, i.Attributes.HasFlag(FileAttributes.Directory)))
                .OrderByDescending(e => e.IsDirectory)
                .ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
            return (entries, null);
        }
        catch (DirectoryNotFoundException)
        {
            return ([], "No such directory: " + directory);
        }
        catch (UnauthorizedAccessException)
        {
            return ([], "Permission denied: " + directory);
        }
        catch (Exception e) when (e is IOException or ArgumentException or NotSupportedException)
        {
            return ([], e.Message);
        }
    }
}
