using System.Text.Json;
using System.Text.Json.Serialization;

using Kiln.Data.Scripting;
using Kiln.Keys;

namespace Kiln.Settings;

/// <summary>
/// What the user has chosen to keep between runs. A plain value with no passwords or paths worth
/// protecting; the file is read at launch and when it is saved in the editor (<see cref="SettingsText"/>), and a setting Kiln
/// changes itself is changed in its text by a command (<see cref="SettingsWriter"/>).
/// </summary>
/// <remarks>
/// The properties here and in the records below have <c>set</c> only for the generated JSON reader: it gives an
/// <c>init</c> property the file leaves out the type's default, not the one written here, which would turn off everything
/// that is on by default. Kiln itself changes settings with <c>with</c>, never by assigning.
/// </remarks>
internal sealed record KilnSettings
{
    /// <summary>Whether the editor takes Vim keys.</summary>
    public bool Vim { get; set; }

    /// <summary>
    /// Whether Vim's yanks and deletes also go to the system clipboard (Neovim's
    /// <c>clipboard=unnamedplus</c>). On when the file does not say, since copying out of an editor
    /// into the rest of the desktop is what people expect first.
    /// </summary>
    public bool VimClipboard { get; set; } = true;

    /// <summary>
    /// Whether the completion list opens by itself while typing (after a <c>.</c> and after two letters of a
    /// word). Ctrl+Space opens it either way. On when the file does not say.
    /// </summary>
    public bool Autocomplete { get; set; } = true;

    /// <summary>
    /// Whether every run is appended to the history file. On when the file does not say, as a shell's history
    /// is; <c>"history": false</c> stops Kiln writing scripts to disk.
    /// </summary>
    public bool History { get; set; } = true;

    /// <summary>
    /// Whether the terminal reports the mouse to Kiln (click to place the cursor or pick a cell, tab or buffer; wheel to
    /// scroll). On when the file does not say. While it is on, the terminal's own text selection needs Shift held
    /// (Option on macOS); <c>"mouse": false</c> gives that back.
    /// </summary>
    public bool Mouse { get; set; } = true;

    /// <summary>
    /// Whether the open buffers, their cursors and connections, and the text that is not saved to a file come back at the next
    /// launch (written to <c>session.json</c> and <c>autosave/</c> beside this file; never a password). On when the file does
    /// not say. <c>kiln --no-restore</c> skips reading it once.
    /// </summary>
    public bool RestoreSession { get; set; } = true;

    /// <summary>
    /// Whether the editor tints the cursor's line (Vim's <c>cursorline</c>), across the pane and its line number, while it has
    /// the keys. On when the file does not say, as most Vim users <c>set cursorline</c>; <c>"cursorLine": false</c> turns it off.
    /// </summary>
    public bool CursorLine { get; set; } = true;

    /// <summary>
    /// When to ask before running an <c>UPDATE</c> or <c>DELETE</c> with no <c>WHERE</c>, a <c>DROP</c>, a <c>TRUNCATE</c> or an
    /// <c>ALTER TABLE ... DROP</c>: <c>"prod"</c> (only on a connection tagged prod, the default), <c>"always"</c> or <c>"never"</c>.
    /// </summary>
    [JsonConverter(typeof(DangerGuardConverter))]
    public DangerGuard ConfirmDangerous { get; set; } = DangerGuard.Prod;

    /// <summary>
    /// Seconds a batch may run before it is stopped with "Query timed out"; 0 (the default, as in SSMS) for no limit. A saved
    /// connection's own value, and <c>:set timeout=N</c> for one buffer, come before this. Reads of the schema have their own.
    /// </summary>
    public int QueryTimeoutSeconds { get; set; }

    /// <summary>
    /// Most rows kept of each result set; 0 (the default, as in SSMS) for no limit. Rows past it are read and dropped, not
    /// shown, and the Messages tab says so. A saved connection's own value, and <c>:set maxrows=N</c> for one buffer, come before this.
    /// </summary>
    public int MaxRows { get; set; }

    /// <summary>
    /// The user's snippets by name, over the built-in ones (a name that is a built-in's replaces it; an empty body removes it).
    /// </summary>
    public IReadOnlyDictionary<string, SnippetSetting?> Snippets { get; set; } = new Dictionary<string, SnippetSetting?>();

    /// <summary>The object explorer's visibility and width.</summary>
    public ExplorerSettings Explorer { get; set; } = new();

    /// <summary>How "format document" and "format selection" lay out T-SQL.</summary>
    public FormatSettings Format { get; set; } = new();

    /// <summary>Keys by command name, over the default ones: <c>"run.script": ["f5", "ctrl+enter"]</c>. See <c>docs/keys.md</c>.</summary>
    public KeyOverrides Keys { get; set; } = KeyOverrides.None;
}

/// <summary>
/// One entry of the <c>snippets</c> object of <c>settings.json</c>:
/// <c>"inv": { "body": "SELECT * FROM ${1:table}", "description": "..." }</c>. The body may also be an array of lines.
/// </summary>
internal sealed record SnippetSetting
{
    /// <summary>The text, in the placeholder syntax of <see cref="Data.Snippets.SnippetParser"/>; a JSON array of strings is joined with newlines.</summary>
    [JsonConverter(typeof(SnippetBodyConverter))]
    public string Body { get; set; } = "";

    /// <summary>A line for the completion list; the name is shown when it is left out.</summary>
    public string? Description { get; set; }
}

/// <summary>Reads a snippet body written as one string or as an array of lines.</summary>
internal sealed class SnippetBodyConverter : JsonConverter<string>
{
    public override string Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.String) return reader.GetString() ?? "";
        if (reader.TokenType == JsonTokenType.Null) return "";
        if (reader.TokenType != JsonTokenType.StartArray) throw new JsonException("a text or a list of lines");
        var lines = new List<string>();
        while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
        {
            if (reader.TokenType != JsonTokenType.String) throw new JsonException("a text or a list of lines");
            lines.Add(reader.GetString() ?? "");
        }
        return string.Join('\n', lines);
    }

    public override void Write(Utf8JsonWriter writer, string value, JsonSerializerOptions options) => writer.WriteStringValue(value);
}

/// <summary>The <c>explorer</c> object of <c>settings.json</c>: whether the object explorer shows, and how wide.</summary>
internal sealed record ExplorerSettings
{
    /// <summary>The narrowest the explorer goes, in columns, border included.</summary>
    public const int MinWidth = 18;

    /// <summary>Its width when the file does not say.</summary>
    public const int DefaultWidth = 40;

    /// <summary>
    /// <c>true</c> or <c>false</c> once the user has chosen with Ctrl+B or F2; null (the file says nothing) means
    /// automatic: shown in windows of <see cref="Kiln.KilnModel.AutoShowWidth"/> columns or more.
    /// </summary>
    public bool? Visible { get; set; }

    /// <summary>Width in columns including the border; brought into range when the window is drawn.</summary>
    public int Width { get; set; } = DefaultWidth;
}

/// <summary>
/// The <c>format</c> object of <c>settings.json</c>: the few choices Kiln offers over the T-SQL
/// formatter. Every field may be left out, and a value out of range is brought into range rather
/// than refused, since a preference is not worth losing the rest of the file over.
/// </summary>
internal sealed record FormatSettings
{
    /// <summary><c>"upper"</c> (default), <c>"lower"</c> or <c>"pascal"</c>.</summary>
    [JsonConverter(typeof(KeywordCaseConverter))]
    public KeywordCase KeywordCase { get; set; } = KeywordCase.Upper;

    /// <summary>Spaces per indent level, 1 to 8; 4 when left out.</summary>
    public int Indent { get; set; } = 4;

    /// <summary>Line the bodies of clauses up in one column; off when left out.</summary>
    public bool AlignClauseBodies { get; set; }

    /// <summary>Put each AND/OR predicate of a WHERE or HAVING on its own line; on when left out.</summary>
    public bool PredicatePerLine { get; set; } = true;

    /// <summary>The options the formatter takes.</summary>
    public FormatOptions ToOptions() => new()
    {
        KeywordCase = KeywordCase,
        IndentSize = Indent,
        AlignClauseBodies = AlignClauseBodies,
        PredicatePerLine = PredicatePerLine,
    };
}

/// <summary>Reads and writes <see cref="KeywordCase"/> as a camelCase word.</summary>
internal sealed class KeywordCaseConverter : WordConverter<KeywordCase>;

/// <summary>
/// <c>settings.json</c> as a whole: read at launch, and written out in full where nobody's text is at stake. A change of one
/// setting goes through <see cref="SettingsWriter"/>, which keeps the rest of the file as it is.
/// </summary>
internal sealed class SettingsStore
{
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
    /// The settings in the file. A missing file gives the defaults, and so does one that cannot be read, because a preference
    /// file is not worth refusing to start over. <paramref name="problem"/> says what is wrong with it: the whole file, or the
    /// first setting that was not taken as written.
    /// </summary>
    public KilnSettings Load(out string? problem) => Load(out problem, out _);

    /// <inheritdoc cref="Load(out string?)"/>
    /// <remarks>
    /// When the file cannot be read (<paramref name="unread"/>), the settings that write scripts to disk are off, not at their
    /// defaults, unless the text certainly has them on: whoever turned them off must not find them on over a missing comma.
    /// </remarks>
    public KilnSettings Load(out string? problem, out bool unread)
    {
        problem = null;
        unread = false;
        var name = System.IO.Path.GetFileName(Path);
        try
        {
            if (SettingsDisk.ReadSettled(Path) is not { } bytes) return new KilnSettings();
            var text = SettingsDisk.Decoded(bytes).Text;
            var reading = SettingsText.Read(text);
            unread = reading.Fault is not null;
            if (!unread)
            {
                if (reading.Summary is { } summary) problem = $"{name}, {summary}";
                return reading.Settings;
            }
            var settings = Careful(SettingsText.Certain(text, "history"), SettingsText.Certain(text, "restoreSession"));
            problem = $"{name}, line {reading.Errors[0].Line}: {Until(settings)} {reading.Errors[0].Message}";
            return settings;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            unread = true;
            var settings = Careful(null, null);
            problem = $"Ignoring {name}: {Until(settings)} {e.Message}";
            return settings;
        }
    }

    private static KilnSettings Careful(bool? history, bool? restoreSession) => new() { History = history ?? false, RestoreSession = restoreSession ?? false };

    // First what it means, since the status bar may not have room for the rest.
    private static string Until(KilnSettings settings) => settings switch
    {
        { History: false, RestoreSession: false } => "history and session are off, the rest at its default, until it is fixed.",
        { History: false } => "history is off, the rest at its default, until it is fixed.",
        { RestoreSession: false } => "the session is not kept, the rest at its default, until it is fixed.",
        _ => "the defaults are used until it is fixed.",
    };

    /// <summary>Replaces the file's contents with <paramref name="settings"/>, atomically.</summary>
    public void Save(KilnSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        SettingsDisk.MakeFolderOf(Path);
        SettingsDisk.Replace(Path, SettingsText.Write(settings), SettingsDisk.Utf8);
    }
}
