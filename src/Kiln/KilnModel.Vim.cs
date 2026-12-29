using ConsoleForge.Core;

using Kiln.Assist;
using Kiln.Editor;
using Kiln.Files;
using Kiln.Keys;
using Kiln.Results;
using Kiln.Settings;

namespace Kiln;

internal sealed partial record KilnModel
{
    /// <summary>
    /// A key for the editor while Vim keys are on. Kiln's own keymap has already had its say (run, save,
    /// find, the palette), so what arrives here is Vim's: Esc included, which only reaches it when the
    /// keymap leaves it, see <see cref="Keys.KeyContext.VimBusy"/>.
    /// </summary>
    private Step VimKey(KeyMsg key)
    {
        if (key is { Ctrl: false, Alt: false } && Editor.Vim is { Mode: VimMode.Normal } vim)
        {
            // Vim's own go to definition and hover, and `gr` for references, which its key reader has no place for: K is unused by it, and `g` waits for a second key.
            if (key.Character == 'K' && vim.PendingKeys.Length == 0) return RunAssist(AssistAction.Hover);
            if (key.Character is 'd' or 'r' && vim.PendingKeys == "g")
            {
                // The pair goes to Vim first (which drops it as unknown), so the pending `g` is cleared.
                var (cleared, cmd) = Vimmed(Editor.HandleVimKey(key));
                var (defined, defineCmd) = ((KilnModel)cleared).RunAssist(key.Character == 'd' ? AssistAction.Define : AssistAction.References);
                return (defined, Cmd.Batch(cmd, defineCmd));
            }
        }
        return Vimmed(Editor.HandleVimKey(key));
    }

    private Step VimPaste(string text) => Vimmed(Editor.PasteVim(text));

    private Step Vimmed(EditorState.VimStep step)
    {
        var (model, cmd) = Edited(step.Editor, step.Changed, step.Cmd);
        if (step.Ex is not { } ex) return (model, cmd);
        var (after, exCmd) = ((KilnModel)model).RunEx(ex);
        return (after, Cmd.Batch(cmd, exCmd));
    }

    /// <summary>
    /// Carries out the line the user ran with Enter on Vim's <c>:</c> line. Vim handles the ones about the
    /// text (<c>:42</c>); the rest are about Kiln's files, connection and settings.
    /// </summary>
    private Step RunEx(VimExCommand ex)
    {
        switch (ex.Kind)
        {
            case VimExKind.Write:
                return ex.Args.Length > 0 ? SaveAs(ex.Args, ex.Force) : Save();
            // With several buffers open `:q` closes the one in front, as it closes a window in Vim; `:qa` leaves.
            // `!` asks no questions, about an open transaction either: closing the session rolls it back.
            case VimExKind.Quit when Buffers.Count > 1:
                return ex.Force ? Perform(new CloseBufferAction(ActiveId), force: true) : CloseRequested();
            case VimExKind.Quit:
                return ex.Force ? Perform(new QuitAction(), force: true) : Route(new QuitRequestedMsg());
            case VimExKind.WriteQuit when Buffers.Count > 1:
                return Editor.IsDirty ? SaveThen(new CloseBufferAction(ActiveId)) : CloseRequested();
            case VimExKind.WriteQuit:
                return Editor.IsDirty ? SaveThen(new QuitAction()) : Perform(new QuitAction());
        }

        switch (ex.Name)
        {
            case "run":
                return RunScript();
            // Vim has no formatter of ours; `:Format` is how a user command would be spelled there.
            case "fmt" or "format" or "Format":
                return Format(selection: false);
            case "e" or "edit":
                return EditFile(ex);
            case "enew" or "ene" or "tabnew" or "tabe" or "tabedit":
                return NewBuffer(notice: "New buffer");
            case "bn" or "bnext":
                return MoveBuffer(1);
            case "bp" or "bprevious" or "bN" or "bNext":
                return MoveBuffer(-1);
            case "bf" or "bfirst" or "br" or "brewind":
                return SwitchTo(0);
            case "bl" or "blast":
                return SwitchTo(Buffers.Count - 1);
            case "b" or "buffer":
                return GoToBuffer(ex.Args);
            case "bd" or "bdelete" or "bw" or "bwipeout" or "bun" or "bunload":
                return DeleteBuffer(ex);
            case "ls" or "buffers" or "files":
                return Route(new BuffersMsg());
            case "wa" or "wall":
                return SaveAll(null);
            case "qa" or "qall" or "quita" or "quitall":
                return ex.Force ? Perform(new QuitAction(), force: true) : QuitRequested();
            case "wqa" or "wqall" or "xa" or "xall":
                return SaveAll(new QuitAction());
            case "settings":
                return OpenSettings();
            case "set":
                return Set(ex.Args);
            case "use":
                return UseCommand(ex.Args);
            // The quickfix list, which here is the errors of the last run: next, previous, and the current or nth one.
            case "cn" or "cnext" or "cne":
                return StepError(1);
            case "cp" or "cprev" or "cprevious" or "cN" or "cNext" or "cNe":
                return StepError(-1);
            case "cc":
                return int.TryParse(ex.Args.Trim(), out var errorNumber) ? GoToError(errorNumber)
                    : Results.ErrorCursor is { } current ? GoToLogLine(current) : StepError(1);
            case "copen" or "cope" or "cw" or "cwindow":
                return (this with { Results = Results.WithTab(ResultsTab.Messages), Focus = Pane.Results, Maximized = Maximized == Pane.Editor ? null : Maximized }).Relayout();
            case "connect" or "conn":
                return ConnectCommand(ex.Args);
            // The results grid's own commands, for a keyboard that has Vim in its fingers; the grid keys are s, / and Enter.
            case "filter" or "filt":
                return Route(new FilterGridMsg(ex.Args.Length > 0 ? ex.Args : null));
            case "nofilter" or "nofilt":
                return Route(new ClearFilterMsg());
            case "sort":
                return Route(new SortGridMsg());
            case "nosort":
                return Route(new ClearSortMsg());
            case "cell" or "view":
                return Route(new ViewCellMsg());
            case "commit":
                return EndTransactionsNow(commit: true);
            case "rollback" or "rollb":
                return EndTransactionsNow(commit: false);
            case "env" or "environment":
                return EnvCommand(ex.Args);
            // `:snippet sel` puts the snippet in at the cursor; without a name the list opens.
            case "snippet" or "snip":
                return ex.Args.Trim().Length == 0 ? OpenSnippets() : InsertSnippet(ex.Args.Trim());
            case "activity" or "act":
                return Route(new ActivityMsg());
            case "stats" or "statistics":
                return Route(new ToggleStatisticsMsg());
            case "def" or "definition":
                return AssistNamed(ex.Args, AssistAction.Define);
            case "keys":
                return ListKeys();
            case "peek":
                return AssistNamed(ex.Args, AssistAction.Peek);
            case "refs" or "references":
                return AssistNamed(ex.Args, AssistAction.References);
        }
        if (DebugEx(ex) is { } debug) return debug;
        return Say($"Not an editor command: {ex.Name}", error: true);
    }

    // As in Vim, `:w other.sql` does not write over a file that is there; `:w!` does, and the buffer's own file is just saved.
    private Step SaveAs(string path, bool force)
    {
        if (ShowingModule) return Say(ModuleNotSaved, error: true);
        var full = PathPrompt.Resolve(path, BaseDirectory, HomeDirectory);
        var existing = force || IndexOfPath(full) == ActiveIndex ? ExistingFile.Replace : ExistingFile.Refuse;
        return SaveTo(full, existing);
    }

    // The same two ways out as the "Save changes?" prompt's S: straight to disk when the buffer has a
    // file, asking for a path first when it has none, then the action.
    private Step SaveThen(PendingAction then)
    {
        if (Editor.Path is null) return SavePrompt(then);
        return (this with { AfterSave = then }).SaveTo(Editor.Path);
    }

    // Goes through the open prompt's own flow, so a missing or binary file, the size limit and the
    // "unsaved changes" question behave as they do for Ctrl+O. The prompt is on screen while it reads.
    private Step EditFile(VimExCommand ex)
    {
        var arg = ex.Args.Trim();
        if (arg.Length == 0)
        {
            if (Editor.Path is null) return Say("No file name.", error: true);
            arg = Editor.Path;
        }
        var full = PathPrompt.Resolve(arg, BaseDirectory, HomeDirectory);
        var overlay = new OpenFileOverlay(new TextInputState(arg), BaseDirectory, Reading: full, Discard: ex.Force, InPlace: true);
        return (this with { Overlay = overlay }, Commands.ReadFile(full));
    }

    // `:b 2`, `:b name` (part of the file name will do, if it is unique), `:b#` for the one before.
    private Step GoToBuffer(string arg)
    {
        arg = arg.Trim();
        if (arg.Length == 0) return Say($"Buffer {ActiveIndex + 1} of {Buffers.Count}: {Editor.DisplayName}");
        if (arg == "#")
        {
            var back = AlternateId is { } id ? IndexOfBuffer(id) : -1;
            return back < 0 ? Say("No alternate buffer.", error: true) : SwitchTo(back);
        }
        if (int.TryParse(arg, out var number))
            return number >= 1 && number <= Buffers.Count ? SwitchTo(number - 1) : Say($"No buffer {number}.", error: true);

        var tabs = Tabs;
        var exact = tabs.Where(t => string.Equals(t.Name, arg, StringComparison.OrdinalIgnoreCase)).ToList();
        var matches = exact.Count > 0 ? exact : [.. tabs.Where(t => t.Name.Contains(arg, StringComparison.OrdinalIgnoreCase))];
        return matches.Count switch
        {
            0 => Say($"No buffer matches {arg}.", error: true),
            1 => SwitchTo(matches[0].Number - 1),
            _ => Say($"More than one buffer matches {arg}.", error: true),
        };
    }

    // `:bd` closes the buffer in front (or `:bd 2` another), asking about changes and a running query unless forced with `!`.
    private Step DeleteBuffer(VimExCommand ex)
    {
        var index = ActiveIndex;
        if (ex.Args.Length > 0)
        {
            if (!int.TryParse(ex.Args, out var number) || number < 1 || number > Buffers.Count) return Say($"No buffer {ex.Args}.", error: true);
            index = number - 1;
        }
        if (index == ActiveIndex) return ex.Force ? Perform(new CloseBufferAction(ActiveId), force: true) : CloseRequested();

        // A buffer behind cannot be asked about from here; say what stops it and leave it be.
        var other = AllBuffers[index];
        if (!ex.Force && (other.Editor.IsDirty || other.IsBusy || other.OpenTransactions > 0))
            return Say($"Buffer {index + 1} has {(other.IsBusy ? "a query running" : other.Editor.IsDirty ? "unsaved changes" : "a transaction open")} (add ! to close it anyway).", error: true);
        return CloseBuffer(other.Id);
    }

    private Step Set(string args)
    {
        var option = args.Trim();
        if (SetSafety(option) is { } safety) return safety;
        if (SetLimitOption(option) is { } limit) return limit;
        if (SetHighlightOption(option) is { } highlight) return highlight;
        switch (option)
        {
            case "vim": return SetVim(true);
            case "novim": return SetVim(false);
            case "restore": return StoredSettings.RestoreSession ? Say("Session restore on") : ToggleRestoreSession();
            case "norestore": return StoredSettings.RestoreSession ? ToggleRestoreSession() : Say("Session restore off");
            case "restore!" or "invrestore": return ToggleRestoreSession();
            case "vim!" or "invvim": return SetVim(Editor.Vim is null);
            case "noclipboard": return SetVimClipboard(false);
            // Vim's value is a list; Kiln has one register to mirror, so the two ways of naming
            // the system clipboard mean on and an empty list means off.
            case "clipboard=unnamedplus" or "clipboard=unnamed": return SetVimClipboard(true);
            case "clipboard=": return SetVimClipboard(false);
        }
        return option.StartsWith("clipboard=", StringComparison.Ordinal)
            ? Say($"Unknown clipboard value: {option["clipboard=".Length..]} (unnamedplus, or empty for none)", error: true)
            : Say($"Unknown option: {option}", error: true);
    }

    /// <summary>Vim keys on or off, remembered for the next launch.</summary>
    internal Step SetVim(bool on) =>
        Remember(WithEveryEditor(e => e.WithVim(on)), StoredSettings with { Vim = on }, on ? "Vim mode on" : "Vim mode off", "vim");

    /// <summary>Vim's yanks and deletes mirrored to the system clipboard or not, remembered for the next launch.</summary>
    internal Step SetVimClipboard(bool on) =>
        Remember(WithEveryEditor(e => e.WithVimClipboard(on)), StoredSettings with { VimClipboard = on }, on ? "Vim clipboard on" : "Vim clipboard off", "vimClipboard");

    private static Step Remember(KilnModel next, KilnSettings settings, string notice, string name)
    {
        var (model, save) = next.WithSetting(settings, name);
        return (model.Say(notice), save);
    }
}
