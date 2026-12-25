using ConsoleForge.Core;

namespace Kiln;

// Messages of settings.json: opening it, applying it, and Kiln's own changes to it.

/// <summary>Open <c>settings.json</c> in a buffer, or go to the one that has it.</summary>
internal sealed record OpenSettingsMsg : IMsg;

/// <summary>The settings file was read to be opened. <paramref name="Created"/>: there was none, so it was made first.</summary>
internal sealed record SettingsOpenedMsg(string Path, string Text, bool Created) : IMsg;

/// <summary>The settings file could not be read, or made.</summary>
internal sealed record SettingsOpenFailedMsg(string Error) : IMsg;

/// <summary>The settings file was saved from the editor and is to be applied.</summary>
/// <param name="Text">What was written.</param>
/// <param name="UpTo">The last of Kiln's own changes that text has in it; later ones still count.</param>
internal sealed record SettingsEditedMsg(string Text, int UpTo) : IMsg;

/// <summary>Kiln's own change number <paramref name="Number"/> is in the settings file, which now reads <paramref name="Text"/>.</summary>
internal sealed record SettingsSavedMsg(int Number, string Text) : IMsg;

/// <summary>Kiln's own change of a setting is not in the file.</summary>
internal sealed record SettingsSaveFailedMsg(string Error) : IMsg;
