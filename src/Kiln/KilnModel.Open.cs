using ConsoleForge.Core;

using Kiln.Files;

namespace Kiln;

internal sealed partial record KilnModel
{
    /// <summary>The directory relative paths start from: the current file's, else where Kiln was started.</summary>
    internal string BaseDirectory => PathPrompt.BaseDirectory(Editor.Path, WorkingDirectory);

    private Step OpenPrompt()
    {
        var overlay = new OpenFileOverlay(new TextInputState(), BaseDirectory) { Requested = BaseDirectory };
        return (this with { Overlay = overlay.Refitted(resetPick: true) }, Commands.ListDirectory(BaseDirectory));
    }

    /// <summary>Asks where to save the buffer, then does <paramref name="then"/> once it is written.</summary>
    private Step SavePrompt(PendingAction? then = null)
    {
        var overlay = new SaveAsOverlay(new TextInputState(), then, BaseDirectory) { Requested = BaseDirectory };
        return (this with { Overlay = overlay.Refitted(resetPick: true) }, Commands.ListDirectory(BaseDirectory));
    }

    private Step UpdateOpenPrompt(OpenFileOverlay o, IMsg msg)
    {
        // While the file is being read the prompt only listens for Esc, which abandons the read.
        if (o.Reading is not null)
            return msg is KeyMsg { Key: ConsoleKey.Escape } ? this with { Overlay = null } : this;

        switch (msg)
        {
            case KeyMsg { Key: ConsoleKey.Escape }:
                return this with { Overlay = null };
            case KeyMsg { Key: ConsoleKey.Enter }:
                return OpenTyped(o);
            default:
                return UpdatePath(o, msg);
        }
    }

    private Step UpdateSavePrompt(SaveAsOverlay o, IMsg msg)
    {
        if (o.Exists is { } existing)
        {
            return msg switch
            {
                KeyMsg { Character: 'y' or 'Y', Ctrl: false, Alt: false } => WriteTo(existing, o.Then, ExistingFile.Replace),
                KeyMsg { Key: ConsoleKey.Escape } or KeyMsg { Character: 'n' or 'N', Ctrl: false, Alt: false } => this with { Overlay = o with { Exists = null } },
                _ => this,
            };
        }

        switch (msg)
        {
            case KeyMsg { Key: ConsoleKey.Escape }:
                return this with { Overlay = null };
            case KeyMsg { Key: ConsoleKey.Enter }:
                if (Chosen(o, out var text) is { } entered) return entered;
                return text is null ? this : WriteTo(PathPrompt.Resolve(text, o.BaseDirectory, HomeDirectory), o.Then, ExistingFile.Ask);
            default:
                return UpdatePath(o, msg);
        }
    }

    private Step WriteTo(string path, PendingAction? then, ExistingFile existing) =>
        (this with { Overlay = null, AfterSave = then }, Commands.Save(path, Editor.FileText, Editor.Version, ActiveId, existing));

    // The file was there already. `:w` says so and leaves it at that, as Vim does; otherwise the prompt comes back with the question, and with what was to happen after the save.
    private Step OnSaveExists(SaveExistsMsg exists)
    {
        if (!exists.Ask) return Say($"{Path.GetFileName(exists.Path)} exists (add ! to replace it)", error: true);
        var directory = Path.GetDirectoryName(exists.Path) ?? BaseDirectory;
        var overlay = new SaveAsOverlay(new TextInputState(exists.Path), AfterSave, BaseDirectory, exists.Path) { Requested = directory };
        return (this with { Overlay = overlay.Refitted(resetPick: true), AfterSave = null }, Commands.ListDirectory(directory));
    }

    // ── The path in either prompt ────────────────────────────────────────────

    private Step UpdatePath(PathPromptOverlay o, IMsg msg)
    {
        switch (msg)
        {
            case KeyMsg { Key: ConsoleKey.Tab }:
                return Typed(o, Completed(o), keepPick: false);
            case KeyMsg { Key: ConsoleKey.UpArrow or ConsoleKey.DownArrow or ConsoleKey.PageUp or ConsoleKey.PageDown } k:
                return this with { Overlay = o with { Selection = (o.Selection ?? new ListState(o.Matches.Count, -1, 0, PathPromptOverlay.Rows)).HandleKey(k) } };
            case KeyMsg k:
                return Typed(o, o.Path.HandleKey(k));
            case PasteMsg p:
                return Typed(o, o.Path.Insert(p.Text.ReplaceLineEndings("")));
        }
        return this;
    }

    // What Enter takes: the picked entry, else the typed text. A picked directory is entered instead, which is the step
    // returned; `text` is null when there is no file named yet.
    private Step? Chosen(PathPromptOverlay o, out string? text)
    {
        text = null;
        if (o.Picked && o.Highlighted is { } picked)
        {
            var path = PathPrompt.With(o.Path.Value, picked);
            if (picked.IsDirectory) return Typed(o, new TextInputState(path));
            text = path;
            return null;
        }
        var typed = o.Path.Value.Trim();
        // A trailing separator (or "~") names a directory: show what is in it rather than failing on it.
        if (typed.Length > 0 && typed != "~" && !typed.EndsWith('/') && !typed.EndsWith(Path.DirectorySeparatorChar)) text = typed;
        return null;
    }

    // What Tab does: complete the typed name as far as the matches agree, else take the highlighted one.
    private static TextInputState Completed(PathPromptOverlay o)
    {
        var typed = o.Path.Value;
        var text = PathPrompt.Complete(typed, o.Matches)
            ?? (o.Highlighted is { } h ? PathPrompt.With(typed, h) : typed);
        return text == typed ? o.Path : new TextInputState(text);
    }

    /// <summary>The prompt after its path changed: matches refitted, and the listing re-requested when the directory part moved.</summary>
    private Step Typed(PathPromptOverlay o, TextInputState path, bool keepPick = true)
    {
        if (ReferenceEquals(path, o.Path)) return this;
        var next = (o with { Path = path, Error = null }).Refitted(resetPick: !keepPick || path.Value != o.Path.Value);
        return WithListing(next);
    }

    // Asks for the listing the typed directory needs, unless it is the one already shown or asked for.
    private Step WithListing(PathPromptOverlay o)
    {
        var wanted = PathPrompt.ListedDirectory(o.Path.Value, o.BaseDirectory, HomeDirectory);
        if (wanted == o.ListedDirectory || wanted == o.Requested) return this with { Overlay = o };
        return (this with { Overlay = o with { Requested = wanted } }, Commands.ListDirectory(wanted));
    }

    private Step OnDirectoryListed(DirectoryListedMsg listed)
    {
        if (Overlay is not PathPromptOverlay o || listed.Directory != o.Requested) return this;
        var next = (o with
        {
            Requested = null,
            ListedDirectory = listed.Directory,
            Entries = listed.Entries,
            // A missing directory is normal while a path is half typed; it just matches nothing.
            ListError = listed.Error,
        }).Refitted(resetPick: false);
        // The user may have typed on into another directory while this listing was read.
        return WithListing(next);
    }

    private Step OpenTyped(OpenFileOverlay o)
    {
        if (Chosen(o, out var text) is { } entered) return entered;
        if (text is null) return this;
        var full = PathPrompt.Resolve(text, o.BaseDirectory, HomeDirectory);
        return (this with { Overlay = o with { Reading = full, Error = null } }, Commands.ReadFile(full));
    }

    private Step OnFileRead(FileReadMsg read)
    {
        if (Overlay is not OpenFileOverlay { Reading: { } reading } o || reading != read.Path) return this;
        var name = Path.GetFileName(read.Path);

        // A file that is open already is switched to, not opened twice. `:e` of the file in front is the
        // exception: it reloads it, as Vim's does.
        var existing = IndexOfPath(read.Path);
        if (existing >= 0 && !(o.InPlace && existing == ActiveIndex))
        {
            var shown = (this with { Overlay = null }).SwitchTo(existing);
            return shown.Say(existing == ActiveIndex ? name + " is already open" : "Switched to " + name);
        }

        // `:e` puts the file in the buffer in front, as in Vim, and so does opening one into a buffer that
        // has never been used: a fresh start would otherwise leave an empty tab behind.
        if (o.InPlace || Capture().IsUntouched)
        {
            var open = new OpenFileAction(read.Path, read.Text);
            // Reading before asking means a path that does not exist never interrupts with a question.
            return Editor.IsDirty && !o.Discard
                ? this with { Overlay = new ConfirmUnsavedOverlay(open) }
                : Perform(open);
        }

        return (this with { Overlay = null }).NewBuffer(read.Path, read.Text, "Opened " + name);
    }

    private Step OnFileReadFailed(FileReadFailedMsg failed)
    {
        if (Overlay is not OpenFileOverlay { Reading: { } reading } o || reading != failed.Path) return this;
        return (this with { Overlay = o with { Reading = null, Error = failed.Error } }).Say(failed.Error, error: true);
    }
}
