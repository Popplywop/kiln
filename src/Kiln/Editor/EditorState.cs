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
    /// <summary>Columns between tab stops: Tab fills up to the next with spaces, Backspace takes spaces back to the previous.</summary>
    public const int TabWidth = 4;

    /// <summary>Text, cursor and selection.</summary>
    public TextAreaState Text { get; init; } = new();

    /// <summary>
    /// The Vim state (mode, registers, half-typed command) while Vim keys are on; null when off. It
    /// holds no text of its own that counts: <see cref="Text"/> stays the one copy, and
    /// <see cref="SyncedVim"/> lends it to the reducer for each key, so an edit made any other way
    /// (find and replace, opening a file, the cursor jumping to an error) cannot leave the two apart.
    /// </summary>
    public VimState? Vim { get; init; }

    /// <summary>
    /// First visible line. One value for both modes, so switching Vim on or off keeps the scroll. With Vim
    /// off, <see cref="Reveal"/> keeps the cursor in view; with it on, the Vim state decides: it is lent
    /// this value for each key (<see cref="SyncedVim"/>) and what it leaves is stored back, and nothing
    /// runs <c>TextArea.ComputeScrollRow</c> on top of it.
    /// </summary>
    public int ScrollRow { get; init; }

    /// <summary>
    /// Lines visible at once: the editor's region as layout reported it (<c>RegionChangedMsg</c>), which
    /// is what the find bar and the window size leave of the pane. Until the first frame, a guess.
    /// </summary>
    public int Viewport { get; init; } = 20;

    /// <summary>
    /// Whether Vim's yanks and deletes are also sent to the system clipboard. The setting lives in
    /// <c>settings.json</c>; this is its copy for the Vim state, lent to it with the text.
    /// </summary>
    public bool VimClipboard { get; init; } = true;

    /// <summary>
    /// The snippet being filled in (Tab goes to its next stop), or null. Dropped when the cursor leaves it or Vim
    /// leaves Insert mode; see <c>KilnModel.Snippets.cs</c>.
    /// </summary>
    public Snippets.SnippetSession? Snippet { get; init; }

    /// <summary>
    /// What <c>:set timeout</c> and <c>:set maxrows</c> changed for this buffer, over the connection's and the settings'. It is
    /// kept here because the buffer is what it belongs to and the editor is what follows the buffer.
    /// </summary>
    public Running.RunLimits? Limits { get; init; }

    /// <summary>File the buffer was loaded from or saved to; null for a new buffer.</summary>
    public string? Path { get; init; }

    /// <summary>Whether the file is <c>settings.json</c> reached by another name (a symbolic link), which its path alone does not show.</summary>
    public bool IsSettingsFile { get; init; }

    /// <summary>
    /// Settings Kiln changed that this buffer, which holds the settings file, was not given, because its text did not read or came from
    /// a file without them. Each with the text as it then was: what the user has since written about a setting counts, and what
    /// was there already does not (<see cref="WithUngiven"/>).
    /// </summary>
    public ImmutableList<(Settings.SettingChange Change, string Then)> Ungiven { get; init; } = [];

    /// <summary>What the text is. Whatever is about T-SQL asks this first.</summary>
    public EditorLanguage Language => IsSettingsFile ? EditorLanguage.Json : EditorLanguages.Of(Path);

    /// <summary>Line ending the file uses, kept so saving does not rewrite every line.</summary>
    public string Newline { get; init; } = "\n";

    /// <summary>
    /// Counts text changes, undo and redo included (highlighting and diagnostics are keyed on it).
    /// Dirty is <c>Version != SavedVersion</c> rather than a comparison of the text, so it costs
    /// nothing per keystroke; typing a character and deleting it again is still "modified", as in
    /// most editors. The one exception is undo and redo, which compare with <see cref="SavedLines"/>
    /// once, so undoing back to the saved text is clean.
    /// </summary>
    public int Version { get; init; }

    /// <summary>
    /// The first <see cref="Version"/> of this buffer. Opening another file continues the count
    /// instead of restarting it, so a highlight still in flight for the old text carries a version
    /// below this and is dropped rather than coloured onto the new one.
    /// </summary>
    public int BaseVersion { get; init; }

    /// <summary>The <see cref="Version"/> last written to disk or loaded.</summary>
    public int SavedVersion { get; init; }

    /// <summary>
    /// The lines last written to disk or loaded, to tell an undo or redo that lands back on them from
    /// one that does not. Null when unknown: the buffer was edited while the write was in flight, so
    /// what reached the disk is no longer in hand. A new buffer is a single empty line.
    /// </summary>
    public IReadOnlyList<string>? SavedLines { get; init; } = [""];

    /// <summary>True when the last undo or redo left the text equal to <see cref="SavedLines"/>.</summary>
    public bool AtSavedText { get; init; }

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

    /// <summary>
    /// 1-based lines the last run's errors point at, marked in the gutter until the next edit (which moves lines, so the
    /// marks would be wrong) or the next run.
    /// </summary>
    public ImmutableHashSet<int> RunErrorLines { get; init; } = [];

    /// <summary>True when the buffer differs from what is on disk.</summary>
    public bool IsDirty => Version != SavedVersion && !AtSavedText;

    /// <summary>A name for a buffer that has no file: the object whose definition it holds. Null for any other.</summary>
    public string? Title { get; init; }

    /// <summary>
    /// The number in the name of a buffer with no file and no title, like SSMS's query tabs. Given once, when the buffer is made
    /// (<see cref="KilnModel.NextQueryNumber"/>), so the name stays the same for as long as it is open. 0 for a buffer made with another name.
    /// </summary>
    public int QueryNumber { get; init; } = 1;

    /// <summary>Whether the buffer goes by its <see cref="QueryNumber"/>.</summary>
    public bool IsNumbered => Path is null && Title is null;

    /// <summary>The name shown for the buffer.</summary>
    public string DisplayName => Path is null ? Title ?? $"[Query {QueryNumber}]" : System.IO.Path.GetFileName(Path);

    /// <summary>A buffer holding <paramref name="text"/>, as just read from <paramref name="path"/>.</summary>
    public static EditorState Open(string? path, string text)
    {
        // The reducer splits on \n, \r\n and \r; remembering which the file used keeps a Windows file Windows.
        var newline = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var lines = new TextAreaState(WithNewlines(text).Split('\n'));
        return new EditorState
        {
            Path = path,
            Newline = newline,
            // A constructor, not `with { Lines = ... }`: either way the history starts empty, and
            // Ctrl+Z must not unwind into the file's own text.
            Text = lines,
            SavedLines = lines.Lines,
        };
    }

    /// <summary>
    /// <paramref name="text"/> with its line breaks as <c>\n</c>, the way the editor's text is. Only those that end a line in it: not a
    /// form feed, U+0085 or U+2028, which <see cref="string.ReplaceLineEndings()"/> also takes and which can be part of a string.
    /// </summary>
    internal static string WithNewlines(string text) => text.Replace("\r\n", "\n").Replace('\r', '\n');

    /// <summary>
    /// This buffer replaced by <paramref name="text"/> read from <paramref name="path"/> (null for a new,
    /// empty buffer): clean, with no undo history, highlighting or parse errors, at the top, and in the
    /// same pane size.
    /// </summary>
    public EditorState Replaced(string? path, string text)
    {
        var version = Version + 1;
        var fresh = Open(path, text) with { Version = version, SavedVersion = version, BaseVersion = version, Viewport = Viewport, VimClipboard = VimClipboard, Limits = Limits, QueryNumber = QueryNumber };
        // Vim stays on across files, in Normal mode at the top, keeping what was yanked and searched for.
        return Vim is { } vim ? fresh with { Vim = FreshVim(fresh.Text, vim, VimClipboard) } : fresh;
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
    private static bool TextChanged(TextAreaState before, TextAreaState after) => !SameLines(before.Lines, after.Lines);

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
            AtSavedText = !changed && AtSavedText,
            // An edit moves lines, so a stale gutter marker would point at the wrong one.
            RunLines = changed ? null : RunLines,
            RunErrorLines = changed ? [] : RunErrorLines,
        };
        return state.Reveal();
    }

    /// <summary>The buffer with its scroll adjusted so the cursor line is visible, by Vim's rules when Vim is on.</summary>
    public EditorState Reveal() => this with
    {
        ScrollRow = Vim is { } vim
            ? (vim with { Text = Text, ScrollRow = ScrollRow }).WithViewport(Math.Max(1, Viewport)).ScrollRow
            : TextArea.ComputeScrollRow(Text.CursorRow, Math.Max(1, Viewport), ScrollRow),
    };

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
                next = Text.InsertTab(TabWidth);
                break;
            case { Key: ConsoleKey.Backspace, Ctrl: false, Alt: false }:
                next = Text.Backspace(TabWidth);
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

    /// <summary>Takes back the newest edit. Returns the buffer and whether anything was undone.</summary>
    public EditorState Undo(out bool changed) => Replayed(Text.Undo(), out changed);

    /// <summary>Brings back the newest undone edit. Returns the buffer and whether anything was redone.</summary>
    public EditorState Redo(out bool changed) => Replayed(Text.Redo(), out changed);

    /// <summary>Whether there is an edit to undo.</summary>
    public bool CanUndo => Text.CanUndo;

    /// <summary>Whether there is an undone edit to redo.</summary>
    public bool CanRedo => Text.CanRedo;

    // Undo and redo are the only edits that can land on the saved text without it being a fresh
    // change, so they are the only place that pays to compare with it.
    private EditorState Replayed(TextAreaState next, out bool changed)
    {
        var state = With(next, out changed);
        return changed ? state with { AtSavedText = SavedLines is { } saved && SameLines(next.Lines, saved) } : state;
    }

    private static bool SameLines(IReadOnlyList<string> a, IReadOnlyList<string> b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a.Count != b.Count) return false;
        for (var i = 0; i < a.Count; i++)
        {
            if (!ReferenceEquals(a[i], b[i]) && !string.Equals(a[i], b[i], StringComparison.Ordinal)) return false;
        }
        return true;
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
        // One Insert, not Enter and then the indent, so Ctrl+Z takes back the whole new line.
        return indent.Length == 0 ? Text.HandleKey(new KeyMsg(ConsoleKey.Enter, '\n')) : Text.Insert("\n" + indent);
    }

    private static TextAreaState Moved(TextAreaState state, int row, bool select, int? col = null)
    {
        var anchor = select ? state.SelectionAnchor ?? (state.CursorRow, state.CursorCol) : ((int, int)?)null;
        var target = col ?? state.CursorCol;
        // `with`, not a new TextAreaState: the constructor would drop the undo history.
        return state with { CursorRow = row, CursorCol = target, SelectionAnchor = anchor };
    }

    /// <summary>Records a highlight, unless a newer one is already in.</summary>
    public EditorState WithHighlight(int version, IReadOnlyList<StyledText> lines) =>
        version < HighlightVersion || version < BaseVersion ? this : this with { Highlight = lines, HighlightVersion = version };

    /// <summary>Records parse errors.</summary>
    public EditorState WithErrors(IReadOnlyList<ScriptError> errors) => this with
    {
        Errors = errors,
        ErrorLines = [.. errors.Select(e => e.Line)],
    };

    /// <summary>The error on a 1-based line, if any.</summary>
    public ScriptError? ErrorOn(int line) => ErrorLines.Contains(line) ? Errors.FirstOrDefault(e => e.Line == line) : null;

    /// <summary>The cursor moved to a 0-based offset of <see cref="FullText"/>, nothing selected; the history is kept.</summary>
    public EditorState WithCursorAt(int offset)
    {
        var lines = Text.Lines;
        var row = 0;
        offset = Math.Clamp(offset, 0, Math.Max(0, FullText.Length));
        while (row < lines.Count - 1 && offset > lines[row].Length) { offset -= lines[row].Length + 1; row++; }
        return With(Text with { CursorRow = row, CursorCol = Math.Min(offset, lines[row].Length), SelectionAnchor = null }, out _);
    }

    /// <summary>The cursor moved to the start of a 1-based line.</summary>
    public EditorState GoToLine(int line) =>
        With(Text with { CursorRow = Math.Clamp(line - 1, 0, Text.Lines.Count - 1), CursorCol = 0, SelectionAnchor = null }, out _);

    /// <summary>
    /// The cursor moved to the first non-blank character of a 1-based line, which is scrolled into view. A line past
    /// the end (the script was shortened since the run) goes to the last line.
    /// </summary>
    public EditorState GoToLineText(int line)
    {
        var row = Math.Clamp(line - 1, 0, Text.Lines.Count - 1);
        var text = Text.Lines[row];
        var col = 0;
        while (col < text.Length && char.IsWhiteSpace(text[col])) col++;
        // A blank line has no first non-blank: its start.
        if (col == text.Length) col = 0;
        // Vim's Normal and Visual modes have no cursor past the last character.
        if (Vim is { Mode: VimMode.Normal or VimMode.Visual or VimMode.VisualLine }) col = Math.Min(col, Math.Max(0, text.Length - 1));
        return With(Text with { CursorRow = row, CursorCol = col, SelectionAnchor = null }, out _);
    }

    /// <summary>The buffer marked as written to disk at <paramref name="version"/>.</summary>
    public EditorState MarkSaved(string path, int version) => this with
    {
        Path = path,
        SavedVersion = version,
        // Only when nothing changed since the write began is the text in hand what is on disk.
        SavedLines = version == Version ? Text.Lines : null,
        AtSavedText = version == Version,
    };

    // ── Kiln's own edits of the settings file ────────────────────────────────

    /// <summary>
    /// The buffer with its text replaced by <paramref name="text"/>, which differs in one place: one undo step, and the cursor,
    /// the selection and the window stay on the text they were on.
    /// </summary>
    private EditorState WithTextReplaced(string text)
    {
        var old = FullText;
        text = WithNewlines(text);
        if (text == old) return this;
        var shorter = Math.Min(old.Length, text.Length);
        var before = old.AsSpan().CommonPrefixLength(text);
        var after = 0;
        while (after < shorter - before && old[^(after + 1)] == text[^(after + 1)]) after++;

        var next = KilnModel.Replaced(Text, text);
        (int Row, int Col) Moved(int row, int col)
        {
            var offset = OffsetOf(row, col);
            if (offset > before) offset = offset >= old.Length - after ? offset + text.Length - old.Length : Math.Min(offset, text.Length - after);
            var line = text.AsSpan(0, offset).Count('\n');
            return (line, offset - (text.AsSpan(0, offset).LastIndexOf('\n') + 1));
        }

        var (cursorRow, cursorCol) = Moved(Text.CursorRow, Text.CursorCol);
        next = next with { CursorRow = cursorRow, CursorCol = cursorCol };
        // After the cursor: an anchor where the cursor still is would be dropped as no selection.
        if (Text.SelectionAnchor is { } anchor) next = next with { SelectionAnchor = Moved(anchor.Row, anchor.Col) };
        var top = Moved(Math.Min(ScrollRow, Text.Lines.Count - 1), 0).Row;
        var state = With(next, out _) with { ScrollRow = top };
        // Vim's other end of a Visual selection is its own.
        if (state.Vim is { VisualAnchor: { } end } vim) state = state with { Vim = vim with { VisualAnchor = Moved(end.Row, end.Col) } };
        return state.Reveal();
    }

    /// <summary>
    /// The buffer with <paramref name="change"/>, which Kiln is also making in the file itself, and those it still had to get. A
    /// buffer without unsaved changes stays without; <see cref="SavedLines"/> stay the old ones until the file is written, for
    /// <see cref="WithoutSave"/>. Text that does not read, half typed, is left alone and gets it later.
    /// </summary>
    public EditorState WithChange(Settings.SettingChange change)
    {
        var others = Ungiven.RemoveAll(u => u.Change.Name == change.Name);
        var ready = (this with { Ungiven = others }).WithUngiven(out _);
        if (Settings.SettingsText.Set(ready.FullText, change.Path, change.Raw, out _) is not { } text) return this with { Ungiven = others.Add((change, FullText)) };
        var next = ready.WithTextReplaced(text);
        return IsDirty ? next : next with { SavedVersion = next.Version };
    }

    /// <summary>
    /// The buffer with the settings in it that it was not given, as far as the user has not written about them since. The same buffer
    /// when its text does not read. <paramref name="kept"/> are the settings this changed in the text.
    /// </summary>
    public EditorState WithUngiven(out IReadOnlyList<string> kept)
    {
        kept = [];
        if (Ungiven.IsEmpty || !Settings.SettingsText.Reads(FullText)) return this;
        var names = new List<string>();
        var state = this;
        foreach (var (change, then) in Ungiven)
        {
            if (!Settings.SettingsText.IsAsIn(FullText, then, change.Path) || Settings.SettingsText.Set(state.FullText, change.Path, change.Raw, out _) is not { } text || text == state.FullText) continue;
            state = state.WithTextReplaced(text);
            names.Add(change.Name);
        }
        kept = names;
        return state with { Ungiven = [] };
    }

    /// <summary>That change did not get into the file: a buffer said to have no unsaved changes has one.</summary>
    public EditorState WithoutSave() =>
        IsDirty || SavedLines is null || SameLines(Text.Lines, SavedLines) ? this : this with { SavedVersion = -1, AtSavedText = false };

    /// <summary>Whether the text is <paramref name="fileText"/>, line endings aside.</summary>
    public bool Holds(string fileText) => FullText == WithNewlines(fileText);

    /// <summary>
    /// The buffer now that its file is known to read <paramref name="fileText"/>. The same text is saved text. With
    /// <paramref name="adopt"/> a buffer without unsaved changes takes over what differs (someone else edited the file), and one
    /// with them learns what it would be going back to.
    /// </summary>
    public EditorState MatchedTo(string fileText, bool adopt)
    {
        if (adopt && !IsDirty && !Ungiven.IsEmpty) return (this with { Ungiven = [] }).MatchedTo(fileText, adopt);
        if (Holds(fileText)) return this with { SavedVersion = Version, SavedLines = Text.Lines, AtSavedText = true };
        if (!adopt) return this;
        if (IsDirty) return this with { SavedLines = Open(Path, fileText).SavedLines };
        var next = WithTextReplaced(fileText);
        return next with { Newline = Open(Path, fileText).Newline, SavedVersion = next.Version, SavedLines = next.Text.Lines, AtSavedText = true };
    }

    // ── Vim ──────────────────────────────────────────────────────────────────

    /// <summary>The buffer with Vim keys on or off. Turning them on starts in Normal mode.</summary>
    public EditorState WithVim(bool on) => on == (Vim is not null) ? this : this with { Vim = on ? FreshVim(Text, null, VimClipboard) : null };

    /// <summary>The buffer with Vim's yanks and deletes going to the system clipboard or not.</summary>
    public EditorState WithVimClipboard(bool on) => this with { VimClipboard = on, Vim = Vim is { } vim ? vim with { SyncClipboard = on } : null };

    private static VimState FreshVim(TextAreaState text, VimState? previous, bool clipboard) => new(text)
    {
        // A yank goes to the terminal's clipboard too, as Copy does for the plain editor.
        SyncClipboard = clipboard,
        // What the plain editor does for Enter and Tab, so the two modes indent alike.
        AutoIndent = true,
        ExpandTab = true,
        IndentUnit = new string(' ', TabWidth),
        Register = previous?.Register ?? VimRegister.Empty,
        YankRegister = previous?.YankRegister ?? VimRegister.Empty,
        LastSearch = previous?.LastSearch,
        SearchForward = previous?.SearchForward ?? true,
    };

    /// <summary>
    /// The Vim state over the buffer's current text, or null with Vim off. A selection left by the
    /// find bar is dropped in Normal mode (the cursor goes to its start, as a Vim search lands on the
    /// match), since Normal mode has none.
    /// </summary>
    public VimState? SyncedVim
    {
        get
        {
            if (Vim is not { } vim) return null;
            var text = Text;
            if (vim.Mode == VimMode.Normal && text.HasSelection)
            {
                var start = text.SelectionStart;
                text = text with { CursorRow = start.Row, CursorCol = start.Col, SelectionAnchor = null };
            }
            // The scroll and the pane's height are the buffer's, lent like the text.
            return vim with { Text = text, ScrollRow = ScrollRow, ViewportHeight = Math.Max(1, Viewport), SyncClipboard = VimClipboard };
        }
    }

    /// <summary>What a Vim key or paste did: the buffer, whether the text changed, and what the app has to do.</summary>
    /// <param name="Editor">The buffer afterwards.</param>
    /// <param name="Changed">Whether the text changed (not just the cursor or the mode).</param>
    /// <param name="Cmd">A clipboard command for text a yank or delete took, or null.</param>
    /// <param name="Ex">The ex command Enter ended, or null.</param>
    internal readonly record struct VimStep(EditorState Editor, bool Changed, ICmd? Cmd, VimExCommand? Ex);

    /// <summary>Applies a key through the Vim reducer. With Vim off, the key goes to <see cref="HandleKey"/>.</summary>
    public VimStep HandleVimKey(KeyMsg key)
    {
        if (SyncedVim is not { } vim)
        {
            var plain = HandleKey(key, out var plainChanged);
            return new VimStep(plain, plainChanged, null, null);
        }

        var undoRedo = vim.Mode == VimMode.Normal
            && (key is { Ctrl: false, Alt: false, Character: 'u' } || key is { Ctrl: true, Key: ConsoleKey.R });
        var result = vim.HandleKey(key);
        return Applied(result, undoRedo);
    }

    /// <summary>Feeds pasted text to the Vim reducer.</summary>
    public VimStep PasteVim(string text) =>
        SyncedVim is { } vim ? Applied(new VimResult(vim.Paste(text).WithViewport(vim.ViewportHeight)), false) : new VimStep(Insert(text, out var changed), changed, null, null);

    private VimStep Applied(VimResult result, bool undoRedo)
    {
        // The Vim state has moved the window itself (paging, zz, keeping the cursor in view); that is the scroll.
        var state = With(result.State.Text, out var changed) with { Vim = result.State, ScrollRow = result.State.ScrollRow };
        // Only an undo or redo can land back on the saved text, so only those pay for the comparison.
        if (changed && undoRedo)
            state = state with { AtSavedText = SavedLines is { } saved && SameLines(state.Text.Lines, saved) };
        return new VimStep(state, changed, result.Cmd, result.Ex);
    }
}
