using Kiln.Buffers;
using Kiln.Connection;
using Kiln.Editor;
using Kiln.Files;

namespace Kiln.Session;

/// <summary>The buffers of the last session, as they are to be when Kiln opens.</summary>
/// <param name="Buffers">The buffers in tab order.</param>
/// <param name="ActiveIndex">The one in front.</param>
/// <param name="NextBufferId">An id no restored buffer has.</param>
/// <param name="Notice">What to tell the user (files that are gone, how many buffers came back), or null.</param>
internal sealed record RestoredSession(IReadOnlyList<ScriptBuffer> Buffers, int ActiveIndex, int NextBufferId, string? Notice)
{
    /// <summary>The session with <paramref name="change"/> applied to every editor (Vim keys and the clipboard setting, which are the window's).</summary>
    public RestoredSession WithEditors(Func<EditorState, EditorState> change) =>
        this with { Buffers = [.. Buffers.Select(b => b with { Editor = change(b.Editor) })] };

    /// <summary>
    /// The session with <paramref name="path"/>'s buffer in front: the one that already holds the file, or <paramref name="editor"/> added at
    /// the end. A session that is one empty buffer nobody used gives way to it, as opening a file does.
    /// </summary>
    public RestoredSession WithFile(string path, EditorState editor)
    {
        var full = Path.GetFullPath(path);
        for (var i = 0; i < Buffers.Count; i++)
        {
            if (Buffers[i].Editor.Path is { } p && Settings.SettingsDisk.SamePath(p, full))
                return this with { ActiveIndex = i };
        }
        var buffer = new ScriptBuffer { Id = NextBufferId, Editor = editor };
        if (Buffers is [{ IsUntouched: true }]) return this with { Buffers = [buffer], ActiveIndex = 0, NextBufferId = NextBufferId + 1 };
        return this with { Buffers = [.. Buffers, buffer], ActiveIndex = Buffers.Count, NextBufferId = NextBufferId + 1 };
    }
}

/// <summary>
/// Turns the session on disk back into buffers. Reads the files the buffers were loaded from and the autosave
/// text: file buffers come back from their file, with the unsaved changes put back on top when there are any, and
/// buffers that never had a file come back from their autosave. No connection is opened: each buffer keeps where it was
/// as <see cref="ScriptBuffer.Deferred"/>.
/// </summary>
internal static class SessionRestorer
{
    /// <summary>
    /// The saved session, or null when there is none worth restoring (no file, an unreadable one, nothing left of it).
    /// <paramref name="problem"/> says why a file was ignored.
    /// </summary>
    public static RestoredSession? Restore(SessionStore store, out string? problem)
    {
        var file = store.Load(out problem);
        if (file is null || file.Buffers.Count == 0) return null;

        var buffers = new List<ScriptBuffer>();
        var seen = new HashSet<int>();
        var activeAt = -1;
        int missing = 0, unsaved = 0;
        var nextId = Math.Max(1, file.Buffers.Select(b => b.Id).DefaultIfEmpty(0).Max() + 1);

        for (var i = 0; i < file.Buffers.Count; i++)
        {
            var entry = file.Buffers[i];
            var id = entry.Id > 0 && seen.Add(entry.Id) ? entry.Id : nextId++;
            if (Build(store, entry, id) is not { } buffer) { missing++; continue; }
            if (buffer.Editor.IsDirty) unsaved++;
            if (i == file.Active) activeAt = buffers.Count;
            buffers.Add(buffer);
        }

        // Autosave text of buffers that did not come back (a file that has gone and nothing to put on it) is of no use.
        store.Prune(buffers.Select(b => b.Id));
        if (buffers.Count == 0)
        {
            problem ??= missing > 0 ? $"Last session's {(missing == 1 ? "file" : missing + " files")} no longer exist." : null;
            return null;
        }

        WithQueryNumbers(buffers);
        if (activeAt < 0) activeAt = Math.Min(Math.Max(0, file.Active), buffers.Count - 1);
        var notice = $"Restored {buffers.Count} buffer{(buffers.Count == 1 ? "" : "s")}"
            + (unsaved > 0 ? $", {unsaved} with unsaved changes" : "")
            + (missing > 0 ? $"; {missing} file{(missing == 1 ? "" : "s")} no longer exist" : "");
        return new RestoredSession(buffers, activeAt, Math.Max(nextId, buffers.Max(b => b.Id) + 1), buffers.Count == 1 && unsaved == 0 && missing == 0 ? null : notice);
    }

    // Each buffer without a file keeps its number. One that has none (an older Kiln's session, a definition whose title is not kept)
    // or that another has too (a hand edit) gets the next above them all, in tab order.
    private static void WithQueryNumbers(List<ScriptBuffer> buffers)
    {
        var next = buffers.Where(b => b.Editor.IsNumbered).Select(b => b.Editor.QueryNumber).DefaultIfEmpty(0).Max();
        next = Math.Max(0, next) + 1;
        var taken = new HashSet<int>();
        for (var i = 0; i < buffers.Count; i++)
        {
            var editor = buffers[i].Editor;
            if (!editor.IsNumbered || (editor.QueryNumber > 0 && taken.Add(editor.QueryNumber))) continue;
            buffers[i] = buffers[i] with { Editor = editor with { QueryNumber = next++ } };
        }
    }

    private static ScriptBuffer? Build(SessionStore store, SessionBuffer entry, int id)
    {
        string? fileText = null;
        if (entry.Path is not null) fileText = FileLoader.Read(entry.Path).Text;
        var saved = entry.Autosave ? store.ReadAutosave(entry.Id) : null;

        // A file that has gone and nothing kept of it: nothing to show.
        if (entry.Path is not null && fileText is null && saved is null) return null;

        var editor = Opened(entry.Path, fileText, saved);
        var text = editor.Text with
        {
            CursorRow = Math.Clamp(entry.CursorRow, 0, editor.Text.Lines.Count - 1),
            CursorCol = 0,
        };
        text = text with { CursorCol = Math.Clamp(entry.CursorCol, 0, text.Lines[text.CursorRow].Length) };
        editor = (editor with { Text = text, ScrollRow = Math.Max(0, entry.ScrollRow), QueryNumber = entry.QueryNumber }).Reveal();

        return new ScriptBuffer { Id = id, Editor = editor, Deferred = TargetOf(entry) };
    }

    // The text the buffer has now, and what is on disk, so that it is dirty exactly when they differ.
    private static EditorState Opened(string? path, string? fileText, string? autosaved)
    {
        if (autosaved is null) return EditorState.Open(path, fileText ?? "");

        var editor = EditorState.Open(path, autosaved);
        if (fileText is not null && SameText(fileText, autosaved)) return EditorState.Open(path, fileText);

        // Unsaved changes: the saved lines are the file's (the empty script when it is gone), so undoing back to them is clean.
        var onDisk = EditorState.Open(path, fileText ?? "");
        return editor with { Version = editor.Version + 1, SavedLines = onDisk.SavedLines, AtSavedText = false };
    }

    private static bool SameText(string a, string b) => string.Equals(EditorState.WithNewlines(a), EditorState.WithNewlines(b), StringComparison.Ordinal);

    private static ConnectionTarget? TargetOf(SessionBuffer entry)
    {
        if (entry.Connection is not { } profile) return null;
        try
        {
            return ConnectionTarget.FromProfile(string.IsNullOrEmpty(entry.Database) ? profile : profile with { Database = entry.Database });
        }
        catch (ArgumentException)
        {
            // A profile a hand edit has made into an invalid connection string: the buffer comes back unconnected.
            return null;
        }
    }
}
