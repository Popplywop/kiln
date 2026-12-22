using ConsoleForge.Core;
using ConsoleForge.Styling;

using Kiln;
using Kiln.Cli;
using Kiln.Connection;
using Kiln.Data.Connections;
using Kiln.Editor;
using Kiln.Settings;

var parsed = ArgumentParser.Parse(args, Environment.GetEnvironmentVariable);
if (parsed.Exit is { } text) { Console.WriteLine(text); return 0; }
if (parsed.Error is { } error) { Console.Error.WriteLine(error); return 2; }
var options = parsed.Options!; // Set whenever neither Error nor Exit is.

// Startup I/O happens here, before the loop: the model starts from plain values.
IReadOnlyList<ConnectionProfile> profiles;
try { profiles = ProfileStore.Default().Load(); }
catch (InvalidDataException e) { Console.Error.WriteLine(e.Message); return 1; }

// A settings file that cannot be read is reported in the status bar and otherwise ignored.
var settings = new SettingsStore(SettingsStore.DefaultPath).Load(out var settingsProblem);

ConnectionTarget? target;
try { target = options.ResolveTarget(profiles); }
catch (LaunchException e) { Console.Error.WriteLine(e.Message); return 2; }

var editor = new EditorState();
string? notice = null;
if (options.File is { } file)
{
    try
    {
        editor = File.Exists(file)
            ? EditorState.Open(file, File.ReadAllText(file))
            : new EditorState { Path = file };
        if (!File.Exists(file)) notice = $"New file {Path.GetFileName(file)}";
    }
    catch (Exception e) when (e is IOException or UnauthorizedAccessException)
    {
        Console.Error.WriteLine($"Cannot read {file}: {e.Message}");
        return 1;
    }
}

editor = editor.WithVimClipboard(settings.VimClipboard).WithVim(options.Vim ?? settings.Vim);
notice ??= settingsProblem;

var connect = target is null ? ConnectState.Choose(profiles) : ConnectState.For(target, profiles);

// Adaptive follows the terminal's own colours; bracketed paste keeps a pasted script from being typed key by key;
// the mouse is the settings' to turn off, since reporting it takes plain drag-to-select away from the terminal.
await App.Run(KilnModel.Start(connect, editor, notice) with { StoredSettings = settings }, theme: Theme.Adaptive, enableMouse: settings.Mouse, enableBracketedPaste: true);
return 0;
