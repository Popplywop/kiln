using ConsoleForge.Core;
using ConsoleForge.Styling;

using Kiln.Data.Scripting;

namespace Kiln.Editor;

/// <summary>The commands that colour the buffer and find its parse errors, off the update loop.</summary>
internal static class Highlighting
{
    /// <summary>How long the buffer must be left alone before it is re-tokenized.</summary>
    public static readonly TimeSpan Delay = TimeSpan.FromMilliseconds(250);

    /// <summary>
    /// The styled lines for <paramref name="text"/>, as <c>TextArea.StyledLines</c> wants them: the
    /// whole script is tokenized at once, so a comment or string across lines is seen whole.
    /// </summary>
    public static IReadOnlyList<StyledText> Compute(string text) =>
        StyledText.Lines(text, SyntaxPalette.Spans(SqlHighlighter.Tokenize(text)));

    /// <summary>The styled lines for <paramref name="text"/> in <paramref name="language"/>.</summary>
    public static IReadOnlyList<StyledText> Compute(string text, EditorLanguage language) =>
        language == EditorLanguage.Json ? StyledText.Lines(text, SyntaxPalette.Spans(JsonHighlighter.Tokenize(text))) : Compute(text);

    /// <summary>
    /// A debounced request to re-highlight. Keyed, so every keystroke supersedes the last and one
    /// message arrives after typing pauses. Keyed per buffer: typing in one must not swallow the
    /// pending colouring of another.
    /// </summary>
    public static ICmd Schedule(int version, int bufferId = 0) =>
        Cmd.Debounce("kiln/highlight/" + bufferId, Delay, _ => new HighlightDueMsg(version, bufferId));

    /// <summary>
    /// Tokenizes and parses the text of <paramref name="editor"/> on the thread pool; two replies, so colours do not wait for the
    /// parser. <paramref name="isSettings"/>: it is known to hold the settings file, <paramref name="settingsPath"/>. When it is not,
    /// that is looked into too, since only the disk knows where a link leads.
    /// </summary>
    public static ICmd? Run(EditorState editor, int bufferId, string settingsPath, bool isSettings)
    {
        var (text, version, language, path) = (editor.FullText, editor.Version, editor.Language, editor.Path);
        return Cmd.Batch(
            Cmd.Run(ct => Task.Run(() => (IMsg)new HighlightedMsg(version, Compute(text, language), bufferId, language), ct)),
            Cmd.Run(ct => Task.Run(() => !isSettings && path is not null && Settings.SettingsDisk.Same(path, settingsPath)
                ? (IMsg)new SettingsLinkMsg(path, bufferId)
                : new DiagnosticsMsg(version, Errors(text, language, isSettings), bufferId, language), ct)));
    }

    private static IReadOnlyList<ScriptError> Errors(string text, EditorLanguage language, bool isSettings)
    {
        if (isSettings) return Settings.SettingsText.Read(text).Errors;
        if (language == EditorLanguage.Sql) return ScriptAnalyzer.GetErrors(text);
        return !string.IsNullOrWhiteSpace(text) && Settings.JsonText.Parse(text).Fault is { } fault ? [new ScriptError(fault.Line, fault.Column, 0, fault.Message)] : [];
    }
}
