namespace Kiln.Editor;

/// <summary>What the text of a buffer is, which decides its colours and whether anything about T-SQL applies.</summary>
internal enum EditorLanguage
{
    /// <summary>T-SQL: every buffer that is not known to be something else.</summary>
    Sql,

    /// <summary>JSON, by the file's extension, or because the file is Kiln's own settings.</summary>
    Json,
}

/// <summary>Telling languages apart.</summary>
internal static class EditorLanguages
{
    /// <summary>The language of a file by its name; null is a buffer with no file.</summary>
    public static EditorLanguage Of(string? path) =>
        Path.GetExtension(path)?.ToLowerInvariant() is ".json" or ".jsonc" ? EditorLanguage.Json : EditorLanguage.Sql;
}
