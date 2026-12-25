using ConsoleForge.Core;

namespace Kiln;

// Messages of settings.json: opening it, applying it, and Kiln's own changes to it.

/// <summary>Open <c>settings.json</c> in a buffer, or go to the one that has it.</summary>
internal sealed record OpenSettingsMsg : IMsg;

/// <summary>A buffer turned out to hold <c>settings.json</c>: if another does too, one of them goes.</summary>
/// <param name="Keep">The buffer to keep, which was just saved; null keeps the one that had it first, or has unsaved changes.</param>
internal sealed record OneSettingsBufferMsg(int? Keep = null) : IMsg;

/// <summary>The settings file was read to be opened. <paramref name="Created"/>: there was none, so it was made first.</summary>
internal sealed record SettingsOpenedMsg(string Path, string Text, bool Created) : IMsg;

/// <summary>The settings file could not be read, or made.</summary>
internal sealed record SettingsOpenFailedMsg(string Error) : IMsg;

/// <summary>The settings file was saved from the editor and is to be applied.</summary>
/// <param name="File">The file as it was written.</param>
/// <param name="Kept">The settings Kiln changed while the text could not be read, which were put in it on the way.</param>
internal sealed record SettingsEditedMsg(Settings.SettingsWrite File, IReadOnlyList<string> Kept) : IMsg;

/// <summary>Kiln's own changes are in the settings file.</summary>
internal sealed record SettingsSavedMsg(Settings.SettingsWrite File) : IMsg;

/// <summary>Kiln's own change of a setting is not in the file.</summary>
internal sealed record SettingsSaveFailedMsg(string Error) : IMsg;
