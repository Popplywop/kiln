using ConsoleForge.Core;
using ConsoleForge.Styling;

using Kiln;
using Kiln.Cli;
using Kiln.Connection;
using Kiln.Data.Connections;
using Kiln.Editor;
using Kiln.Keys;
using Kiln.Session;
using Kiln.Settings;

var parsed = ArgumentParser.Parse(args, Environment.GetEnvironmentVariable);
if (parsed.Exit is { } text) { Console.WriteLine(text); return 0; }
if (parsed.Error is { } error) { Console.Error.WriteLine(error); return 2; }
var options = parsed.Options!; // Set whenever neither Error nor Exit is.

// Before anything of the user's is read: a file this version cannot read must not keep it from being updated.
if (options.Update) return await SelfUpdate.RunAsync(options.UpdateVersion, Console.Out, Console.Error);

// Startup I/O happens here, before the loop: the model starts from plain values.
IReadOnlyList<ConnectionProfile> profiles;
try { profiles = ProfileStore.Default().Load(); }
catch (InvalidDataException e) { Console.Error.WriteLine(e.Message); return 1; }

// A settings file that cannot be read is reported in the status bar and otherwise ignored.
var settings = new SettingsStore(SettingsStore.DefaultPath).Load(out var settingsProblem, out var settingsUnread);

if (options.ListKeys)
{
    if (settingsProblem is not null) Console.Error.WriteLine(settingsProblem);
    Console.Out.Write(KeyList.Text(settings with { Vim = options.Vim ?? settings.Vim }, SettingsStore.DefaultPath));
    return 0;
}

ConnectionTarget? target;
try { target = options.ResolveTarget(profiles); }
catch (LaunchException e) { Console.Error.WriteLine(e.Message); return 2; }

if (options.Check) return await SelfCheck.RunAsync(target?.ConnectionString, Console.Out);

if (OperatingSystem.IsWindows())
{
    SelfUpdate.HoldLibrary();
    SelfUpdate.RemoveReplaced(Environment.ProcessPath);
}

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

Func<EditorState, EditorState> windowSettings = e => e.WithVimClipboard(settings.VimClipboard).WithVim(options.Vim ?? settings.Vim);
editor = windowSettings(editor);
// First: a setting that is not in force is what explains everything else that looks different.
notice = settingsProblem ?? notice;

// The last session's buffers come back unless told not to; a file named on the command line is put in front of them.
var sessionFiles = new SessionStore(SessionStore.DefaultDirectory);
RestoredSession? restored = null;
// Settings that cannot be read do not say that there is to be no session. There being one says that it was kept, and leaving it on disk
// would lose it as soon as the file is mended and the session is kept again.
if ((settings.RestoreSession || settingsUnread) && !options.NoRestore)
{
    restored = SessionRestorer.Restore(sessionFiles, out var sessionProblem);
    notice ??= sessionProblem;
    if (restored is not null && options.File is { } launched) restored = restored.WithFile(launched, editor);
    restored = restored?.WithEditors(windowSettings);
}

var connect = target is null ? ConnectState.Choose(profiles) : ConnectState.For(target, profiles);
var start = KilnModel.Start(connect, editor, notice) with { StoredSettings = settings, SessionFiles = sessionFiles, MouseReported = settings.Mouse, NoticeIsError = settingsProblem is not null };
if (restored is not null) start = start.WithRestored(restored) with { Notice = notice ?? restored.Notice };

// Adaptive follows the terminal's own colours; bracketed paste keeps a pasted script from being typed key by key;
// the mouse is the settings' to turn off, since reporting it takes plain drag-to-select away from the terminal.
await App.Run(start, theme: Kiln.Views.Theming.Theme, enableMouse: settings.Mouse, enableBracketedPaste: true);
return 0;
