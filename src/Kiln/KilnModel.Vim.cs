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
            case "e" or "edit":
                return EditFile(ex);
            case "set":
                return Set(ex.Args);
        }
        return Say($"Not an editor command: {ex.Name}", error: true);
    }

    private Step SaveAs(string path) =>
        (this, Commands.Save(PathPrompt.Resolve(path, BaseDirectory, HomeDirectory), Editor.FileText, Editor.Version));

    // The same two ways out as the "Save changes?" prompt's S: straight to disk when the buffer has a
    // file, asking for a path first when it has none, then the action.
    private Step SaveThen(PendingAction then)
    {
        if (Editor.Path is null) return this with { Overlay = new SaveAsOverlay(new TextInputState(), then) };
        return (this with { AfterSave = then }, Commands.Save(Editor.Path, Editor.FileText, Editor.Version));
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
        var overlay = new OpenFileOverlay(new TextInputState(arg), BaseDirectory, Reading: full, Discard: ex.Force);
        return (this with { Overlay = overlay }, Commands.ReadFile(full));
    }

    private Step Set(string args) => args.Trim() switch
    {
        "vim" => SetVim(true),
        "novim" => SetVim(false),
        "vim!" or "invvim" => SetVim(Editor.Vim is null),
        var other => Say($"Unknown option: {other}", error: true),
    };

    /// <summary>Vim keys on or off, remembered for the next launch.</summary>
    internal Step SetVim(bool on)
    {
        var next = this with { Editor = Editor.WithVim(on) };
        return (next.Say(on ? "Vim mode on" : "Vim mode off"), Commands.SaveSettings(SettingsPath, new KilnSettings { Vim = on }));
    }
}
