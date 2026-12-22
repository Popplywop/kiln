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

    /// <summary>
    /// A debounced request to re-highlight. Keyed, so every keystroke supersedes the last and one
    /// message arrives after typing pauses. Keyed per buffer: typing in one must not swallow the
    /// pending colouring of another.
    /// </summary>
    public static ICmd Schedule(int version, int bufferId = 0) =>
        Cmd.Debounce("kiln/highlight/" + bufferId, Delay, _ => new HighlightDueMsg(version, bufferId));

    /// <summary>Tokenizes and parses <paramref name="text"/> on the thread pool; two replies, so colours do not wait for the parser.</summary>
    public static ICmd? Run(string text, int version, int bufferId = 0) => Cmd.Batch(
        Cmd.Run(ct => Task.Run(() => (IMsg)new HighlightedMsg(version, Compute(text), bufferId), ct)),
        Cmd.Run(ct => Task.Run(() => (IMsg)new DiagnosticsMsg(version, ScriptAnalyzer.GetErrors(text), bufferId), ct)));
}
