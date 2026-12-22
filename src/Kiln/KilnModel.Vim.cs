using ConsoleForge.Core;

using Kiln.Editor;
using Kiln.Files;
using Kiln.Settings;

namespace Kiln;

internal sealed partial record KilnModel
{
    /// <summary>
    /// A key for the editor while Vim keys are on. Kiln's own keymap has already had its say (run, save,
    /// find, the palette), so what arrives here is Vim's: Esc included, which only reaches it when the
    /// keymap leaves it, see <see cref="Keys.KeyContext.VimBusy"/>.
    /// </summary>
    private Step VimKey(KeyMsg key) => Vimmed(Editor.HandleVimKey(key));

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
            // Forcing a write has no meaning here: Kiln never refuses to overwrite.
            case VimExKind.Write:
                return ex.Args.Length > 0 ? SaveAs(ex.Args) : Save();
            case VimExKind.Quit:
                return ex.Force ? Perform(new QuitAction()) : Route(new QuitRequestedMsg());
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
            case "set":
                return Set(ex.Args);
        }
        return Say($"Not an editor command: {ex.Name}", error: true);
    }

    private Step SaveAs(string path) =>
        (this, Commands.Save(PathPrompt.Resolve(path, BaseDirectory, HomeDirectory), Editor.FileText, Editor.Version, ActiveId));

    // The same two ways out as the "Save changes?" prompt's S: straight to disk when the buffer has a
    // file, asking for a path first when it has none, then the action.
    private Step SaveThen(PendingAction then)
    {
        if (Editor.Path is null) return this with { Overlay = new SaveAsOverlay(new TextInputState(), then) };
        return (this with { AfterSave = then }, Commands.Save(Editor.Path, Editor.FileText, Editor.Version, ActiveId));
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

    private Step Set(string args)
    {
        var option = args.Trim();
        switch (option)
        {
            case "vim": return SetVim(true);
            case "novim": return SetVim(false);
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
        Remember(this with { Editor = Editor.WithVim(on), Buffers = WithEditors(e => e.WithVim(on)) }, StoredSettings with { Vim = on }, on ? "Vim mode on" : "Vim mode off");

    /// <summary>Vim's yanks and deletes mirrored to the system clipboard or not, remembered for the next launch.</summary>
    internal Step SetVimClipboard(bool on) =>
        Remember(this with { Editor = Editor.WithVimClipboard(on), Buffers = WithEditors(e => e.WithVimClipboard(on)) }, StoredSettings with { VimClipboard = on }, on ? "Vim clipboard on" : "Vim clipboard off");

    private static Step Remember(KilnModel next, KilnSettings settings, string notice) =>
        ((next with { StoredSettings = settings }).Say(notice), Commands.SaveSettings(next.SettingsPath, settings));
}
