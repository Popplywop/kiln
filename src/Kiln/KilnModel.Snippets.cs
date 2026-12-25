using ConsoleForge.Core;

using Kiln.Completion;
using Kiln.Data.Completion;
using Kiln.Editor;
using Kiln.Data.Snippets;
using Kiln.Keys;
using Kiln.Snippets;

namespace Kiln;

// Snippets: a short name that Tab turns into a piece of T-SQL with places to fill in. The snippets are the built-in ones
// (BuiltInSnippets) with the user's from settings.json over them. A name is offered by completion where a statement can
// start (the engine puts them in the list), and Tab on a name typed in full there expands it without opening the list. The
// expanded text is one Insert, so one undo takes it back; what is being filled in is a SnippetSession in the editor, kept
// in step with every edit by KilnModel.SnippetTracked (after each message) and ended when the cursor leaves the snippet.
internal sealed partial record KilnModel
{
    /// <summary>The snippets in effect: the built-in ones, with the user's laid over them.</summary>
    internal IReadOnlyList<Snippet> SnippetList => SnippetLibrary.Merge(
        BuiltInSnippets.All,
        StoredSettings.Snippets.Select(s => new Snippet(s.Key, s.Value?.Body ?? "", s.Value?.Description)));

    private CompletionOptions CompletionOptionsNow() => new()
    {
        KeywordCase = StoredSettings.Format.KeywordCase,
        Remote = ServerKey is { } server ? new RemoteView(server, Schemas, Remotes) : null,
        Snippets = SnippetList,
    };

    private Step? UpdateSnippets(IMsg msg)
    {
        switch (msg)
        {
            case OpenSnippetsMsg:
                return OpenSnippets();
            case InsertSnippetMsg insert:
                return InsertSnippet(insert.Name);
        }
        return null;
    }

    private Step OpenSnippets()
    {
        if (Focus != Pane.Editor) return Say("Snippets go in the editor.");
        if (NotAScript() is { } refused) return refused;
        var entries = SnippetList.Select(s => new CommandPaletteEntry(s.Name, s.Description ?? "", Cmd.Msg(new InsertSnippetMsg(s.Name)))).ToList();
        if (entries.Count == 0) return Say("No snippets.");
        return this with { Overlay = new PickerOverlay("Insert snippet", CommandPaletteState.From(entries, Math.Min(entries.Count, 12))) };
    }

    // From the picker, `:snippet name` and the palette: at the cursor, over the selection if there is one. Vim goes to
    // Insert mode, where the stops are tabbed through.
    private Step InsertSnippet(string name)
    {
        if (NotAScript() is { } refused) return refused;
        if (SnippetLibrary.Find(SnippetList, name) is not { } snippet) return Say($"No snippet named {name}.", error: true);
        var model = this;
        if (model.Editor.Vim is { } vim && vim.Mode != VimMode.Insert)
            model = model with { Editor = model.Editor with { Vim = vim with { Mode = VimMode.Insert } } };
        var text = model.Editor.Text;
        var from = text.HasSelection ? text.SelectionStart : (text.CursorRow, text.CursorCol);
        return model.ExpandSnippet(snippet, text, from.Item1, from.Item2);
    }

    // ── Tab ──────────────────────────────────────────────────────────────────

    // Tab, in the editor, with a snippet in play: expands a name typed in full, else goes to the next stop; Shift+Tab to the
    // one before. Null when Tab is not for snippets, which leaves it to the completion list and then the editor.
    private Step? SnippetKey(KeyMsg key)
    {
        if (key is not { Key: ConsoleKey.Tab, Ctrl: false, Alt: false } || Screen != Screen.Main || Focus != Pane.Editor || Overlay is not null || Find is not null || Editor.Language != EditorLanguage.Sql) return null;
        if (Editor.Vim is { Mode: not VimMode.Insert }) return null;

        if (!key.Shift && !Editor.Text.HasSelection && SnippetTyped() is { } typed)
        {
            var text = Editor.Text with { CursorRow = typed.Row, CursorCol = typed.EndCol, SelectionAnchor = (typed.Row, typed.StartCol) };
            return ExpandSnippet(typed.Snippet, text, typed.Row, typed.StartCol);
        }

        if (Editor.Snippet is not { } session || !session.Contains(Editor.CursorOffset)) return null;
        // With the list open Tab takes what it shows, as it does everywhere else.
        if (!key.Shift && ActiveCompletion is not null) return null;
        return session.Moved(key.Shift ? -1 : 1) is { } moved ? GoToStop(moved) : this with { Editor = Editor with { Snippet = null } };
    }

    // The snippet whose whole name is the word before the cursor, where completion would offer it (at the start of a
    // statement), so a column that happens to be called "del" is not turned into a DELETE.
    private (Snippet Snippet, int Row, int StartCol, int EndCol)? SnippetTyped()
    {
        var text = Editor.Text;
        var line = text.CurrentLine;
        var col = text.CursorCol;
        var start = col;
        while (start > 0 && (char.IsLetterOrDigit(line[start - 1]) || line[start - 1] == '_')) start--;
        if (start == col || (col < line.Length && (char.IsLetterOrDigit(line[col]) || line[col] == '_'))) return null;
        if (start > 0 && line[start - 1] is '@' or '#' or '$' or '.' or '[') return null;
        if (SnippetLibrary.Find(SnippetList, line[start..col]) is not { } snippet) return null;

        var result = SqlCompleter.Complete(Editor.FullText, Editor.CursorOffset, CurrentSchema, CompletionOptionsNow());
        return result.Items.Any(i => i.SnippetName is { } n && string.Equals(n, snippet.Name, StringComparison.Ordinal))
            ? (snippet, text.CursorRow, start, col)
            : null;
    }

    // ── Expanding ────────────────────────────────────────────────────────────

    private bool IsBuiltIn(Snippet snippet) => BuiltInSnippets.All.Any(b => ReferenceEquals(b, snippet));

    // Puts the snippet where <target> has its selection (or its cursor, with none), indented to the line it starts on, and
    // goes to its first stop. The insert is a single edit, so Ctrl+Z gives back the word that was typed.
    private Step ExpandSnippet(Snippet snippet, TextAreaState target, int row, int startCol)
    {
        var line = target.Lines[row];
        var indent = new string([.. line.Take(startCol).TakeWhile(c => c is ' ' or '\t')]);
        var expanded = SnippetExpander.Expand(snippet.Body, new SnippetExpansionOptions
        {
            LineIndent = indent,
            IndentUnit = new string(' ', Math.Clamp(StoredSettings.Format.Indent, 1, 8)),
            // The built-in ones are written in capitals and follow the setting; a user's own are the way they wrote them.
            KeywordCase = IsBuiltIn(snippet) ? StoredSettings.Format.KeywordCase : null,
        });

        var baseOffset = Editor.OffsetOf(row, startCol);
        var edited = (Editor with { Snippet = null }).With(target.Insert(expanded.Text), out var changed);
        var session = SnippetSession.Start(expanded, baseOffset, edited.FullText, edited.Version);
        var (model, cmd) = EditedWith(edited, changed);
        model = model with { Completion = null };
        if (session is not null) return (model.GoToStop(session), cmd);

        // Nothing to fill in: the cursor goes where $0 was.
        var (r, c) = model.PositionOf(baseOffset + expanded.Stops[^1].Ranges[0].Start);
        return (model with { Editor = model.Editor.With(model.Editor.Text with { CursorRow = r, CursorCol = c, SelectionAnchor = null }, out _) }, cmd);
    }

    // Puts the cursor on a stop, its text selected so that typing replaces it. The last stop ends the session.
    private KilnModel GoToStop(SnippetSession session)
    {
        var range = session.Selection;
        var (endRow, endCol) = PositionOf(range.End);
        var (startRow, startCol) = PositionOf(range.Start);
        var text = Editor.Text with
        {
            CursorRow = endRow,
            CursorCol = endCol,
            SelectionAnchor = range.Length > 0 ? (startRow, startCol) : null,
        };
        var editor = Editor.With(text, out _);
        return this with
        {
            Completion = null,
            Editor = editor with { Snippet = session.OnFinal ? null : session with { EditFloor = range.Start, Cursor = range.Length > 0 ? range.End : range.Start } },
        };
    }

    private (int Row, int Col) PositionOf(int offset) => PositionIn(Editor.Text.Lines, offset);

    private static (int Row, int Col) PositionIn(IReadOnlyList<string> lines, int offset)
    {
        var row = 0;
        offset = Math.Max(0, offset);
        while (row < lines.Count - 1 && offset > lines[row].Length)
        {
            offset -= lines[row].Length + 1;
            row++;
        }
        return (row, Math.Min(offset, lines[row].Length));
    }

    // ── Keeping the stops in step ────────────────────────────────────────────

    // Before a key is handled: when the stop being typed into has mirrors, the key's edit and the mirror edits that follow
    // are to be one undo step, which starts here.
    private KilnModel WithSnippetUndoGroup() =>
        Editor.Snippet is { HasMirrors: true, Group: null } session && Editor.Text.BeginUndoGroup() is var begun
            ? this with { Editor = Editor with { Text = begun, Snippet = session with { Group = begun } } }
            : this;

    // After every message: what the edit did to the stops, what the mirrors then have to repeat, and whether the cursor is
    // still in the snippet. Cheap when there is no session, which is nearly always.
    private Step SnippetTracked(Step step)
    {
        var (m, cmd) = step;
        var model = (KilnModel)m;
        if (model.Editor.Snippet is not { } session) return step;
        var (next, more) = model.Reconciled(session);
        return (next, more is null ? cmd : Cmd.Batch(cmd, more));
    }

    private (KilnModel Model, ICmd? Cmd) Reconciled(SnippetSession session)
    {
        var ended = this with { Editor = Editor with { Snippet = null } };
        if (Screen != Screen.Main || Editor.Vim is { Mode: not VimMode.Insert }) return (ended, null);

        var editor = Editor;
        ICmd? cmd = null;
        if (editor.Version != session.Version)
        {
            if (session.Adjusted(editor.FullText, editor.Version, editor.CursorOffset) is not { } adjusted) return (ended, null);
            var edits = adjusted.MirrorEdits();
            if (edits.Count > 0)
            {
                var cursor = editor.CursorOffset;
                var state = editor.Text;
                // Back to front, so the offsets of the edits not yet made still hold.
                for (var i = edits.Count - 1; i >= 0; i--)
                {
                    var (from, to) = (PositionIn(state.Lines, edits[i].Start), PositionIn(state.Lines, edits[i].End));
                    // The cursor first: an anchor set while the cursor is still at the same place would be dropped as "no selection".
                    state = state with { CursorRow = to.Row, CursorCol = to.Col, SelectionAnchor = from };
                    state = edits[i].Text.Length == 0 ? state.DeleteSelection() : state.Insert(edits[i].Text);
                }
                var (row, col) = PositionIn(state.Lines, SnippetSession.Shifted(cursor, edits));
                state = (state with { CursorRow = row, CursorCol = col, SelectionAnchor = null }).EndUndoGroup(session.Group);
                editor = editor.With(state, out _);
                adjusted = adjusted.WithEdits(edits, editor.FullText, editor.Version);
                cmd = Highlighting.Schedule(editor.Version, ActiveId);
            }
            session = adjusted;
        }

        var offset = editor.CursorOffset;
        if (!session.Contains(offset)) return (ended, null);
        var floor = editor.Text.HasSelection ? Math.Min(offset, editor.OffsetOf(editor.Text.SelectionStart.Row, editor.Text.SelectionStart.Col)) : offset;
        return (this with { Editor = editor with { Snippet = session with { EditFloor = floor, Cursor = offset, Group = null } } }, cmd);
    }
}
