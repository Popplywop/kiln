namespace Kiln.Files;

/// <summary>
/// The rules of the open-file prompt as pure functions over the typed text: where relative paths
/// resolve, which directory to list, which entries match and what Tab completes to. Nothing here
/// touches the disk; listings arrive as <see cref="DirEntry"/> lists read by a command.
/// </summary>
internal static class PathPrompt
{
    private static bool IsSeparator(char c) => c == '/' || c == Path.DirectorySeparatorChar || c == Path.AltDirectorySeparatorChar;

    /// <summary>The typed text up to and including its last separator; empty when it has none.</summary>
    public static string DirPart(string typed)
    {
        for (var i = typed.Length - 1; i >= 0; i--)
        {
            if (IsSeparator(typed[i])) return typed[..(i + 1)];
        }
        // "~" alone names the home directory, which is a directory to list, not a name to complete.
        return typed == "~" ? "~/" : "";
    }

    /// <summary>The typed text after its last separator: the name being completed.</summary>
    public static string NamePart(string typed) => typed == "~" ? "" : typed[DirPart(typed).Length..];

    /// <summary>
    /// The directory relative paths resolve against: the one holding the current file, else the
    /// working directory.
    /// </summary>
    public static string BaseDirectory(string? currentFile, string workingDirectory)
    {
        if (currentFile is not null && Path.GetDirectoryName(Path.GetFullPath(currentFile, workingDirectory)) is { Length: > 0 } dir)
            return dir;
        return workingDirectory;
    }

    /// <summary>
    /// The absolute path <paramref name="typed"/> names. A leading <c>~</c> is the home directory; a
    /// relative path is taken from <paramref name="baseDirectory"/>.
    /// </summary>
    public static string Resolve(string typed, string baseDirectory, string home)
    {
        var text = typed.Trim();
        if (text == "~") text = home;
        else if (text.Length > 1 && text[0] == '~' && IsSeparator(text[1])) text = Path.Combine(home, text[2..]);
        return Path.GetFullPath(text, baseDirectory);
    }

    /// <summary>The directory whose listing the matches come from: the typed directory part, resolved.</summary>
    public static string ListedDirectory(string typed, string baseDirectory, string home)
    {
        var dir = DirPart(typed.TrimStart());
        return dir.Length == 0 ? baseDirectory : Path.TrimEndingDirectorySeparator(Resolve(dir, baseDirectory, home));
    }

    /// <summary>
    /// The entries whose names start with the typed name, ignoring case. Dot files stay out of the
    /// way until the name itself starts with a dot.
    /// </summary>
    public static IReadOnlyList<DirEntry> Matches(IReadOnlyList<DirEntry> entries, string typed)
    {
        var name = NamePart(typed.TrimStart());
        var showHidden = name.StartsWith('.');
        return [.. entries.Where(e => e.Name.StartsWith(name, StringComparison.OrdinalIgnoreCase) && (showHidden || !e.Name.StartsWith('.')))];
    }

    /// <summary>The typed text with <paramref name="entry"/> as its name; a directory gets a trailing separator so typing can go on inside it.</summary>
    public static string With(string typed, DirEntry entry) =>
        DirPart(typed.TrimStart()) + entry.Name + (entry.IsDirectory ? "/" : "");

    /// <summary>
    /// What Tab makes of <paramref name="typed"/>: the single match in full, or the longest prefix the
    /// matches share when that is longer than what is typed. Null when Tab has nothing to add, so the
    /// caller can fall back to the highlighted entry.
    /// </summary>
    public static string? Complete(string typed, IReadOnlyList<DirEntry> matches)
    {
        if (matches.Count == 0) return null;
        if (matches.Count == 1) return With(typed, matches[0]);

        var common = matches[0].Name;
        foreach (var m in matches)
        {
            var n = 0;
            while (n < common.Length && n < m.Name.Length && char.ToUpperInvariant(common[n]) == char.ToUpperInvariant(m.Name[n])) n++;
            common = common[..n];
        }
        var name = NamePart(typed.TrimStart());
        return common.Length > name.Length ? DirPart(typed.TrimStart()) + common : null;
    }
}
