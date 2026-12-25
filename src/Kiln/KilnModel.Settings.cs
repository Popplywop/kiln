using System.Collections.Immutable;

using ConsoleForge.Core;

using Kiln.Editor;
using Kiln.Keys;
using Kiln.Session;
using Kiln.Settings;

namespace Kiln;

// settings.json. It changes in two ways: the user edits and saves it, here or as any other file, and it is applied; or the
// user flips a setting in Kiln, which is in force at once and then changed in the file's text by a command. The file can be
// open in a buffer meanwhile, so Kiln's change is made in that text too: what the user saves next must not take it back.
internal sealed partial record KilnModel
{
    /// <summary>What writes the settings file: a handle to the disk that keeps the writes in order.</summary>
    public SettingsWriter SettingsWriter { get; init; } = new();

    /// <summary>Kiln's own changes since the launch, the last one of each setting, by name.</summary>
    public ImmutableDictionary<string, SettingChange> SettingChanges { get; init; } = ImmutableDictionary<string, SettingChange>.Empty;

    /// <summary>The number of the last of <see cref="SettingChanges"/>.</summary>
    public int LastSettingChange { get; init; }

    /// <summary>The last of them known to be in the file, or replaced there by what the user saved.</summary>
    public int SettingsInFile { get; init; }

    /// <summary>The newest state of the file that was heard of (<see cref="SettingsWrite.Order"/>).</summary>
    public int SettingsFileOrder { get; init; }

    /// <summary>The newest state of the file, saved by the user, that is in force.</summary>
    public int SettingsApplied { get; init; }

    /// <summary>Whether the terminal was told at launch to report the mouse, which cannot be changed until the next.</summary>
    public bool MouseReported { get; init; } = true;

    private Step? UpdateSettings(IMsg msg)
    {
        switch (msg)
        {
            case OpenSettingsMsg:
                return OpenSettings();
            case SettingsOpenedMsg opened:
                return OnSettingsOpened(opened);
            case SettingsOpenFailedMsg failed:
                return Say("Could not open the settings: " + failed.Error, error: true);
            case SettingsEditedMsg edited:
                return OnSettingsEdited(edited);
            case SettingsSavedMsg saved:
                return OnSettingsSaved(saved);
            case SettingsSaveFailedMsg failed:
                // A buffer without changes was given one that is not in the file after all.
                return OnSettingsBuffers(e => e.WithoutSave()).Model.Say("Setting not saved: " + failed.Error, error: true);
        }
        return null;
    }

    // Before there is a main screen nobody has seen the notice (a settings file that does not work, say): it waits for it.
    private bool NoticeCanGo => Screen == Screen.Main || Connect.ReturnTo is not null;

    // ── The buffer that holds the file ───────────────────────────────────────

    /// <summary>Whether <paramref name="editor"/> holds the settings file, under its own name or another that leads to it.</summary>
    internal bool HoldsSettings(EditorState editor) =>
        editor.Path is { } path && (editor.IsSettingsFile || SettingsDisk.SamePath(Path.GetFullPath(path, WorkingDirectory), SettingsPath));

    /// <summary>The model with <paramref name="change"/> made to every buffer that holds the settings file, and new colours asked for where that changed the text.</summary>
    private (KilnModel Model, ICmd? Cmd) OnSettingsBuffers(Func<EditorState, EditorState> change)
    {
        var commands = new List<ICmd?>();
        EditorState Changed(EditorState editor, int id)
        {
            if (!HoldsSettings(editor)) return editor;
            var next = change(editor);
            if (next.Version != editor.Version) commands.Add(Highlighting.Schedule(next.Version, id));
            return next;
        }

        var model = this with
        {
            Editor = Changed(Editor, ActiveId),
            Buffers = Buffers.Select((b, i) => i == ActiveIndex ? b : b with { Editor = Changed(b.Editor, b.Id) }).ToImmutableList(),
        };
        return (commands.Count == 0 ? model : model.Refound(), Cmd.Batch([.. commands]));
    }

    /// <summary>
    /// Leaves one buffer with the settings, when the file was opened twice under different names (a link to it): the one saved
    /// last, or the first. One with unsaved changes or something running is never closed, so then both stay.
    /// </summary>
    private Step OneSettingsBuffer(int? keep)
    {
        var holding = AllBuffers.Where(b => HoldsSettings(b.Editor)).ToList();
        if (holding.Count < 2) return this;
        var kept = holding.Find(b => b.Id == keep) ?? holding.Find(b => b.Editor.IsDirty) ?? holding[0];
        var closable = holding.Where(b => b.Id != kept.Id && !b.Editor.IsDirty && b.Run is null && b.PendingRun is null && b.OpenTransactions == 0).Select(b => b.Id).ToList();
        if (closable.Count == 0) return Say("settings.json is open twice, with unsaved changes: save one and close the other.", error: true);
        var model = closable.Contains(ActiveId) ? SwitchTo(AllBuffers.FindIndex(b => b.Id == kept.Id)) : this;
        var commands = new List<ICmd?>();
        foreach (var id in closable)
        {
            var (next, cmd) = model.CloseBuffer(id);
            model = (KilnModel)next;
            commands.Add(cmd);
        }
        return (model.Say("settings.json was open already."), Cmd.Batch([.. commands]));
    }

    private Step OpenSettings()
    {
        var at = AllBuffers.FindIndex(b => HoldsSettings(b.Editor));
        if (at < 0) return (this, Commands.OpenSettings(SettingsPath, SettingsWriter, MissingSettings(StoredSettings)));
        var model = SwitchTo(at);
        return (model with { Focus = Pane.Editor, Maximized = model.Maximized == Pane.Results ? null : model.Maximized }).Relayout();
    }

    private Step OnSettingsOpened(SettingsOpenedMsg opened)
    {
        // Opened some other way while it was being read.
        if (AllBuffers.Exists(b => HoldsSettings(b.Editor))) return OpenSettings();
        var notice = opened.Created ? opened.Text == SettingsText.Default ? "Made settings.json with the defaults" : "Made settings.json with the settings in use" : "Opened settings.json";
        var (m, cmd) = Capture().IsUntouched ? Replaced(opened.Path, opened.Text, notice) : NewBuffer(opened.Path, opened.Text, notice);
        var model = (KilnModel)m;
        // Whoever opens a file that does not work is there to mend it.
        return SettingsText.Read(opened.Text).Fault is { } fault
            ? ((model with { Editor = model.Editor.GoToLine(fault.Line) }).Say($"settings.json, line {fault.Line}: {fault.Message}.", error: true), cmd)
            : (model, cmd);
    }

    // ── Kiln changes a setting ───────────────────────────────────────────────

    /// <summary>
    /// <paramref name="settings"/> in force, and the one of them at <paramref name="path"/>, which is what changed, in the file
    /// and in the buffer that has it open. The rest of the file is the user's and stays as it is.
    /// </summary>
    private (KilnModel Model, ICmd Cmd) WithSetting(KilnSettings settings, params string[] path)
    {
        var change = new SettingChange(LastSettingChange + 1, path, SettingsText.Raw(settings, path));
        var next = this with { StoredSettings = settings, LastSettingChange = change.Number, SettingChanges = SettingChanges.SetItem(change.Name, change) };
        // Each write brings what the ones before it have not been heard to have written, so their order on the thread pool does not matter.
        var save = Commands.SaveSettings(SettingsPath, SettingsWriter, next.UnsavedSettings, MissingSettings(settings));
        var (model, colours) = next.OnSettingsBuffers(e => e.WithChange(change));
        return (model, Cmd.Batch(save, colours) ?? save);
    }

    /// <summary>Kiln's own changes that are not known to be in the file, in the order they were made.</summary>
    private IReadOnlyList<SettingChange> UnsavedSettings => [.. SettingChanges.Values.Where(c => c.Number > SettingsInFile).OrderBy(c => c.Number)];

    // A buffer that has just taken in the file: it lacks what the file lacks.
    private EditorState WithUnsavedSettings(EditorState editor) =>
        HoldsSettings(editor) && UnsavedSettings is { Count: > 0 } unsaved ? editor with { Ungiven = [.. unsaved.Select(c => (c, editor.FullText))] } : editor;

    // What a file that has gone starts from: what the open buffer last knew to be in it, else the settings in force.
    private Func<string> MissingSettings(KilnSettings settings)
    {
        var holder = AllBuffers.Find(b => HoldsSettings(b.Editor))?.Editor;
        return () => holder?.SavedLines is { } lines && string.Join(holder.Newline, lines) is var text && !string.IsNullOrWhiteSpace(text) ? text : SettingsText.Write(settings);
    }

    private Step OnSettingsSaved(SettingsSavedMsg saved)
    {
        var file = saved.File;
        var next = this with { SettingsInFile = Math.Max(SettingsInFile, file.UpTo), SettingsFileOrder = Math.Max(SettingsFileOrder, file.Order) };
        // Only the newest text is what the buffers should be like, and only once it has every change in it that they have.
        return next.OnSettingsBuffers(e => e.MatchedTo(file.Text, adopt: file.Order >= SettingsFileOrder && file.UpTo >= LastSettingChange));
    }

    // ── The user saves the file ──────────────────────────────────────────────

    private Step OnSettingsEdited(SettingsEditedMsg edited)
    {
        // The answer to an older save, overtaken by a newer one that is applied already.
        if (edited.File.Order < SettingsApplied) return this;
        // A setting flipped in Kiln after the text was taken is newer than what the text says of it.
        var text = SettingChanges.Values.Where(c => c.Number > edited.File.UpTo).OrderBy(c => c.Number).Aggregate(edited.File.Text, (t, c) => SettingsText.Set(t, c.Path, c.Raw, out _) ?? t);
        var reading = SettingsText.Read(text);
        var (marked, _) = OnSettingsBuffers(e => e.Holds(text) ? e.MatchedTo(text, adopt: false).WithErrors(reading.Errors) : e);
        marked = marked with { SettingsApplied = edited.File.Order };
        if (reading.Fault is not null)
            return marked.Say($"Saved, not applied: {reading.Summary}", error: true);

        marked = marked with { SettingsInFile = Math.Max(SettingsInFile, edited.File.UpTo) };
        var (model, cmd) = marked.WithSettingsApplied(reading.Settings);
        var later = reading.Settings.Mouse != StoredSettings.Mouse && reading.Settings.Mouse != MouseReported;
        var notice = (reading.Summary is { } summary ? $"Saved and applied, except {summary}" : "Saved and applied settings.json.")
            + (edited.Kept.Count > 0 ? $" Kept as changed in Kiln: {string.Join(", ", edited.Kept)}." : "")
            + (later ? " \"mouse\" changes the next time Kiln starts." : "");
        return (model.Say(notice, error: reading.Problems.Any(p => !p.IsWarning)), cmd);
    }

    /// <summary>
    /// The model with <paramref name="settings"/> in force. Most are read where they matter, when they matter, so having them
    /// is enough; these are the ones kept elsewhere. Only what differs from before is touched: Vim turned on by
    /// <c>--vim</c> stays on when the file is saved for something else.
    /// </summary>
    internal (KilnModel Model, ICmd? Cmd) WithSettingsApplied(KilnSettings settings)
    {
        var old = StoredSettings;
        var model = this with { StoredSettings = settings };
        if (settings.VimClipboard != old.VimClipboard) model = model.WithEveryEditor(e => e.WithVimClipboard(settings.VimClipboard));
        if (settings.Vim != old.Vim) model = model.WithEveryEditor(e => e.WithVim(settings.Vim));
        if (!settings.Autocomplete) model = model with { Completion = null };
        var session = settings.RestoreSession == old.RestoreSession ? null : model.SessionKept(settings.RestoreSession);
        if (session is not null) model = model with { SessionSavePending = false };
        var (started, load) = model.Relayout().StartedExplorer();
        return (started, Cmd.Batch(session, load));
    }

    // Off forgets what is kept, so turning it on again later does not bring back a session from long ago.
    private ICmd SessionKept(bool on) => on ? SessionCommands.Save(SessionFiles, SessionNow()) : SessionCommands.Clear(SessionFiles);

    /// <summary>The model with <paramref name="change"/> made to every editor there is: the buffers', and those a debug session has put aside.</summary>
    private KilnModel WithEveryEditor(Func<EditorState, EditorState> change)
    {
        Debugging.DebuggerState Debugged(Debugging.DebuggerState d) => d.Session is not { } s ? d : d with
        {
            Session = s with
            {
                ScriptEditor = s.ScriptEditor is { } script ? change(script) : null,
                ModuleEditors = s.ModuleEditors.ToImmutableDictionary(m => m.Key, m => change(m.Value)),
            },
        };
        return this with
        {
            Editor = change(Editor),
            Debugger = Debugged(Debugger),
            Buffers = Buffers.Select(b => b with { Editor = change(b.Editor), Debugger = Debugged(b.Debugger) }).ToImmutableList(),
        };
    }

    // ── A buffer that is not SQL ─────────────────────────────────────────────

    /// <summary>The answer to a command that needs a script, when the buffer is JSON; null when it is a script.</summary>
    private Step? NotAScript() => Editor.Language == EditorLanguage.Json ? Say($"{Editor.DisplayName} is JSON, not a script.") : (Step?)null;

    // A buffer saved under a name that makes it another language: what was found out about it as the old one goes.
    private Step LanguageChanged() => (this with
    {
        Editor = (Editor with { Snippet = null, Highlight = null, HighlightVersion = -1 }).WithErrors([]),
        Completion = null,
        Signature = null,
        Hover = null,
        Debugger = Debugging || Editor.Language == EditorLanguage.Sql ? Debugger : Debugger with { Breakpoints = [] },
    }, Cmd.Msg(new HighlightDueMsg(Editor.Version, ActiveId)));
}
