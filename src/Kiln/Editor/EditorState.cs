using System.Collections.Immutable;

using ConsoleForge.Core;
using ConsoleForge.Styling;
using ConsoleForge.Widgets;

using Kiln.Data.Scripting;

namespace Kiln.Editor;

/// <summary>
/// The script buffer: text and cursor (<see cref="TextAreaState"/>), scrolling, the file it belongs
/// to, whether it has unsaved changes, and the highlighting and parse errors computed for it.
/// </summary>
internal sealed record EditorState
{
    /// <summary>Spaces a Tab key inserts.</summary>
    public const int TabWidth = 4;

    /// <summary>Text, cursor and selection.</summary>
    public TextAreaState Text { get; init; } = new();

    /// <summary>First visible line.</summary>
    public int ScrollRow { get; init; }

    /// <summary>Lines visible at once, from layout.</summary>
    public int Viewport { get; init; } = 20;

    /// <summary>File the buffer was loaded from or saved to; null for a new buffer.</summary>
    public string? Path { get; init; }

    /// <summary>Line ending the file uses, kept so saving does not rewrite every line.</summary>
    public string Newline { get; init; } = "\n";

    /// <summary>
    /// Counts text changes. Dirty is <c>Version != SavedVersion</c> rather than a comparison of the
    /// text, so it costs nothing per keystroke; typing a character and deleting it again is still
    /// "modified", as in most editors.
    /// </summary>
    public int Version { get; init; }

    /// <summary>The <see cref="Version"/> last written to disk or loaded.</summary>
    public int SavedVersion { get; init; }

    /// <summary>Styled lines from the last highlight, or null before the first.</summary>
    public IReadOnlyList<StyledText>? Highlight { get; init; }

    /// <summary>The buffer version <see cref="Highlight"/> was computed for.</summary>
    public int HighlightVersion { get; init; } = -1;

    /// <summary>Parse errors from the last analysis.</summary>
    public IReadOnlyList<ScriptError> Errors { get; init; } = [];

    /// <summary>1-based lines with a parse error, for the gutter.</summary>
    public ImmutableHashSet<int> ErrorLines { get; init; } = [];

    /// <summary>1-based, inclusive lines of the text that is running, shown in the gutter; null when idle.</summary>
    public (int From, int To)? RunLines { get; init; }

    /// <summary>True when the buffer differs from what is on disk.</summary>
    public bool IsDirty => Version != SavedVersion;

    /// <summary>The name shown for the buffer.</summary>
    public string DisplayName => Path is null ? "[No Name]" : System.IO.Path.GetFileName(Path);

    /// <summary>A buffer holding <paramref name="text"/>, as just read from <paramref name="path"/>.</summary>
    public static EditorState Open(string? path, string text)
    {
        // The reducer splits on \n, \r\n and \r; remembering which the file used keeps a Windows file Windows.
        var newline = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        return new EditorState
        {
            Path = path,
            Newline = newline,
            Text = new TextAreaState(text.ReplaceLineEndings("\n").Split('\n')),
        };
    }

    /// <summary>The whole script, lines joined with <c>\n</c>; offsets from <see cref="OffsetOf"/> index into it.</summary>
    public string FullText => Text.Text();

    /// <summary>The text to write to disk.</summary>
    public string FileText => Text.Text(Newline);

    /// <summary>The 0-based offset into <see cref="FullText"/> of a row and column.</summary>
    public int OffsetOf(int row, int col)
    {
        var offset = 0;
        var lines = Text.Lines;
        for (var i = 0; i < row && i < lines.Count; i++) offset += lines[i].Length + 1;
        return offset + col;
    }

    /// <summary>The 0-based offset of the cursor.</summary>
    public int CursorOffset => OffsetOf(Text.CursorRow, Text.CursorCol);

    /// <summary>Whether <paramref name="next"/> is a different text, not merely a moved cursor.</summary>
    // The reducer rebuilds the line list even for a cursor move within a line, so identity alone says
    // "changed" too often; the fallback compares lines, which is one pointer check each when only the
    // list was rebuilt.
    private static bool TextChanged(TextAreaState before, TextAreaState after)
    {
        IReadOnlyList<string> a = before.Lines, b = after.Lines;
        if (ReferenceEquals(a, b)) return false;
        if (a.Count != b.Count) return true;
        for (var i = 0; i < a.Count; i++)
        {
            if (!ReferenceEquals(a[i], b[i]) && !string.Equals(a[i], b[i], StringComparison.Ordinal)) return true;
        }
        return false;
    }

    /// <summary>
    /// The buffer after <paramref name="edit"/>, scrolled to keep the cursor in view and with its
    /// version bumped when the text changed. <paramref name="changed"/> says whether it did.
    /// </summary>
    public EditorState With(TextAreaState next, out bool changed)
    {
        changed = TextChanged(Text, next);
        var state = this with
        {
            Text = next,
            Version = changed ? Version + 1 : Version,
            // An edit moves lines, so a stale gutter marker would point at the wrong one.
            RunLines = changed ? null : RunLines,
        };
        return state.Reveal();
    }

    /// <summary>The buffer with its scroll adjusted so the cursor line is visible.</summary>
    public EditorState Reveal() =>
        this with { ScrollRow = TextArea.ComputeScrollRow(Text.CursorRow, Math.Max(1, Viewport), ScrollRow) };

    /// <summary>The buffer laid out in a pane showing <paramref name="rows"/> lines.</summary>
    public EditorState WithViewport(int rows) => (this with { Viewport = Math.Max(1, rows) }).Reveal();

    /// <summary>Applies an editing key. Returns the buffer and whether the text changed.</summary>
    public EditorState HandleKey(KeyMsg key, out bool changed)
    {
        var page = Math.Max(1, Viewport - 1);
        TextAreaState next;
        switch (key)
        {
            case { Key: ConsoleKey.PageUp }:
                next = Moved(Text, Math.Max(0, Text.CursorRow - page), key.Shift);
                break;
            case { Key: ConsoleKey.PageDown }:
                next = Moved(Text, Math.Min(Text.Lines.Count - 1, Text.CursorRow + page), key.Shift);
                break;
            case { Key: ConsoleKey.Home, Ctrl: true }:
                next = Moved(Text, 0, key.Shift, col: 0);
                break;
            case { Key: ConsoleKey.End, Ctrl: true }:
                next = Moved(Text, Text.Lines.Count - 1, key.Shift, col: int.MaxValue);
                break;
            case { Key: ConsoleKey.Tab }:
                next = Text.Insert(new string(' ', TabWidth));
                break;
            case { Key: ConsoleKey.Enter, Ctrl: false, Alt: false }:
                next = NewLine();
                break;
            default:
                next = Text.HandleKey(key);
                break;
        }
        return With(next, out changed);
    }

    /// <summary>Inserts pasted text.</summary>
    public EditorState Insert(string text, out bool changed) => With(Text.Insert(text), out changed);

    /// <summary>The buffer with a selection replaced or deleted, as <paramref name="edit"/> says.</summary>
    public EditorState Apply(Func<TextAreaState, TextAreaState> edit, out bool changed) => With(edit(Text), out changed);

    // Enter keeps the indentation of the line it splits, as an editor does; the cheap part of auto-indent.
    private TextAreaState NewLine()
    {
        var before = Text.CurrentLine[..Text.CursorCol];
        var indent = new string([.. before.TakeWhile(c => c is ' ' or '\t')]);
        var split = Text.HandleKey(new KeyMsg(ConsoleKey.Enter, '\n'));
        return indent.Length == 0 || ReferenceEquals(split, Text) ? split : split.Insert(indent);
    }

    private static TextAreaState Moved(TextAreaState state, int row, bool select, int? col = null)
    {
        var anchor = select ? state.SelectionAnchor ?? (state.CursorRow, state.CursorCol) : ((int, int)?)null;
        var target = col ?? state.CursorCol;
        return new TextAreaState(state.Lines, row, target, state.MaxLines, anchor);
    }

    /// <summary>Records a highlight, unless a newer one is already in.</summary>
    public EditorState WithHighlight(int version, IReadOnlyList<StyledText> lines) =>
        version < HighlightVersion ? this : this with { Highlight = lines, HighlightVersion = version };

    /// <summary>Records parse errors.</summary>
    public EditorState WithErrors(IReadOnlyList<ScriptError> errors) => this with
    {
        Errors = errors,
        ErrorLines = [.. errors.Select(e => e.Line)],
    };

    /// <summary>The error on a 1-based line, if any.</summary>
    public ScriptError? ErrorOn(int line) => ErrorLines.Contains(line) ? Errors.FirstOrDefault(e => e.Line == line) : null;

    /// <summary>The cursor moved to the start of a 1-based line.</summary>
    public EditorState GoToLine(int line) =>
        With(new TextAreaState(Text.Lines, Math.Clamp(line - 1, 0, Text.Lines.Count - 1), 0, Text.MaxLines), out _);

    /// <summary>The buffer marked as written to disk at <paramref name="version"/>.</summary>
    public EditorState MarkSaved(string path, int version) => this with { Path = path, SavedVersion = version };
}
